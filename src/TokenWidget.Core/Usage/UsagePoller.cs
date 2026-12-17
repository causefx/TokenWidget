using System.Text.Json;

namespace TokenWidget.Core.Usage;

/// What every screen shows: the last good usage, when it was fetched, and what went wrong since.
public sealed record UsageState(
    UsageResponse? Usage,
    DateTimeOffset? FetchedAt,
    UsageErrorKind? Error,
    string? ErrorMessage,
    DateTimeOffset? RetryAt,
    string? Plan,
    bool IsRefreshing)
{
    public static readonly UsageState Empty = new(null, null, null, null, null, null, false);

    public UsageSummary? Summary => Usage is null ? null : UsageSummary.From(Usage);

    /// The numbers are Claude Code's own copy, shown because the API failed (UsagePoller.FallBackToClaudeCode).
    public bool FromClaudeCode { get; init; }

    /// Older than two poll intervals: the numbers may have moved.
    public bool IsStale(DateTimeOffset now, TimeSpan interval) => FetchedAt is { } at && now - at > interval * 2 + TimeSpan.FromMinutes(1);

    /// One line for the user about the last error, with what to do about it.
    public string? ErrorAdvice => Error switch
    {
        UsageErrorKind.NoCredentials => "No Claude Code sign-in found. Run `claude` and sign in with /login on a Pro, Max, Team or Ultra plan.",
        UsageErrorKind.TokenExpired => "The Claude Code sign-in has expired. Open Claude Code once and it refreshes; TokenWidget picks it up.",
        UsageErrorKind.RateLimited => "Anthropic asked to slow down. TokenWidget waits before asking again.",
        UsageErrorKind.Network => "Can't reach api.anthropic.com. Check the connection.",
        UsageErrorKind.Http or UsageErrorKind.InvalidResponse => ErrorMessage,
        _ => null,
    };

    /// The advice for an account: plain `claude` signs in to the default folder only, so another account's
    /// sign-in is fixed by running Claude Code with CLAUDE_CONFIG_DIR set to its folder.
    public string? AdviceFor(ClaudeAccount? account) => account is { IsDefault: false } a ? Error switch
    {
        UsageErrorKind.NoCredentials => $"No sign-in for {a.Name} yet. Run Claude Code with CLAUDE_CONFIG_DIR={a.Folder} and sign in with /login.",
        UsageErrorKind.TokenExpired => $"The sign-in for {a.Name} has expired. Run Claude Code with CLAUDE_CONFIG_DIR={a.Folder} once and it refreshes; TokenWidget picks it up.",
        _ => ErrorAdvice,
    } : ErrorAdvice;

    /// A word on what is wrong with the sign-in, for a line that shows an account's last numbers: they
    /// stop moving until it is fixed. Null when the sign-in is fine.
    public string? SignInProblem => Error switch
    {
        UsageErrorKind.TokenExpired => "sign-in expired",
        UsageErrorKind.NoCredentials => "not signed in",
        _ => null,
    };
}

/// Fetches usage on a timer, keeps the last good answer, and backs off when told to.
/// The one place that calls the API, so the window, tray and widget never send their own requests.
public sealed class UsagePoller : IDisposable
{
    public delegate Task<(string Json, UsageResponse Usage)> Fetcher(string token, CancellationToken cancel);

    private readonly Func<ClaudeCredential?> _readCredential;
    private readonly Fetcher? _fetch;
    private readonly UsageStore _store;
    private readonly TimeProvider _time;
    private readonly SemaphoreSlim _poke = new(0);
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly CancellationTokenSource _stop = new();
    private int _consecutiveRateLimits;
    private DateTimeOffset _nextAttempt;
    /// No request before this: the end of a 429 pause, kept in the store across restarts.
    private DateTimeOffset _holdUntil;

    /// fetch null: offline mode (tests, snapshots), the poller only shows what the store holds.
    /// account: whose answers and pause in the store are this poller's (ClaudeAccount.Id, "" for the default one).
    public UsagePoller(Func<ClaudeCredential?> readCredential, Fetcher? fetch, UsageStore store, TimeProvider? time = null, string account = ClaudeAccount.DefaultId)
    {
        _readCredential = readCredential;
        _fetch = fetch;
        _store = store;
        _time = time ?? TimeProvider.System;
        Account = account;
        State = FromStore();
        if (_store.Hold(Account) is { } hold)
        {
            var now = _time.GetUtcNow();
            // A pause that ended longer ago than the longest wait is history: the ladder starts over.
            _consecutiveRateLimits = hold.Until < now - RateLimitBackoff.Ladder[^1] ? 0 : hold.Count;
            _holdUntil = hold.Until;
            if (hold.Until > now)
                State = State with { Error = UsageErrorKind.RateLimited, ErrorMessage = "Anthropic asked to slow down.", RetryAt = hold.Until };
        }
    }

    /// The account this poller asks for: one poller per sign-in token, so each keeps its own budget.
    public string Account { get; }

    public UsageState State { get; private set; }

    /// " [work]" in the log for an account other than the default one.
    private string Tag => Account.Length == 0 ? "" : $" [{Account}]";

    /// Raised on a worker thread: marshal to the UI thread before touching controls.
    public event Action<UsageState>? Changed;

    /// 5 minutes, like TokenEater. Never less than a minute.
    public TimeSpan Interval { get; set { field = value < TimeSpan.FromMinutes(1) ? TimeSpan.FromMinutes(1) : value; } } = TimeSpan.FromMinutes(5);

    public bool IsOffline => _fetch is null;

    /// When the next request may go: never before a pause or a server's retry-after ends.
    public DateTimeOffset NextAttempt => _nextAttempt;

    /// Where the poller says what Anthropic answered when it refused (raw headers, never the token).
    public Action<string>? Log { get; set; }

    /// Claude Code's own copy of the answer (ClaudeCodeUsageCache.Read), the fallback when the API fails.
    /// The API always comes first: the copy is never read while the API answers.
    public Func<UsageSample?>? ClaudeCodeCopy { get; init; }

    /// While the API is failing, how often Claude Code's copy is looked at until the retry: a file check, no request.
    public static readonly TimeSpan CopyCheck = TimeSpan.FromMinutes(1);

    private UsageState FromStore()
    {
        var plan = _readCredential()?.SubscriptionType;
        if (_store.Latest(Account) is not { } latest) return UsageState.Empty with { Plan = plan };
        try { return UsageState.Empty with { Usage = UsageParser.Parse(latest.Json), FetchedAt = latest.FetchedAt, Plan = plan }; }
        catch (JsonException) { return UsageState.Empty with { Plan = plan }; }
    }

    public void Start()
    {
        if (_fetch is null) return;
        // A restart asks no sooner than the running copy would have: not before a pause ends,
        // and not while the saved answer is younger than the interval.
        _nextAttempt = Later(State.FetchedAt is { } at ? at + Interval : DateTimeOffset.MinValue, _holdUntil);
        _ = Task.Run(() => LoopAsync(_stop.Token));
    }

    private static DateTimeOffset Later(DateTimeOffset a, DateTimeOffset b) => a > b ? a : b;

    /// Ask for a refresh now (the Refresh button, or the credentials file changed). Ignored while backing off.
    public void Poke() => _poke.Release();

    /// Reload what the store holds (offline mode), and tell the screens.
    public void Reload()
    {
        State = FromStore();
        Changed?.Invoke(State);
    }

    private async Task LoopAsync(CancellationToken stop)
    {
        // Started during a pause (a restart): Claude Code's copy may already be ahead.
        if (State.Error is not null)
        {
            try { await _gate.WaitAsync(stop).ConfigureAwait(false); }
            catch (OperationCanceledException) { return; }
            try { FallBackToClaudeCode(); }
            finally { _gate.Release(); }
        }
        while (!stop.IsCancellationRequested)
        {
            var wait = _nextAttempt - _time.GetUtcNow();
            if (wait > TimeSpan.Zero)
            {
                // While the API is failing, Claude Code's copy is looked at every minute until the retry.
                if (ClaudeCodeCopy is not null && State.Error is not null && wait > CopyCheck) wait = CopyCheck;
                bool poked;
                try { poked = await _poke.WaitAsync(wait, stop).ConfigureAwait(false); }
                catch (OperationCanceledException) { return; }
                if (State.Error is not null)
                {
                    try { await _gate.WaitAsync(stop).ConfigureAwait(false); }
                    catch (OperationCanceledException) { return; }
                    try { if (State.Error is not null) FallBackToClaudeCode(); }
                    finally { _gate.Release(); }
                }
                var now = _time.GetUtcNow();
                if (poked)
                {
                    // A poke during a rate-limit pause waits for the pause to end: earlier retries fail.
                    if (_holdUntil > now) continue;
                    // Pokes come in bursts (a file watcher fires several times per write; Refresh
                    // pressed twice). Never ask Anthropic twice within MinimumGap.
                    if (now - _lastAttempt < MinimumGap) continue;
                }
                else if (now < _nextAttempt) continue;
            }
            await RefreshAsync(stop).ConfigureAwait(false);
            Drain();
        }
    }

    /// The API failed: show Claude Code's copy when it is ahead of the numbers on screen. The error and
    /// the retry time stay as they are: the API is asked again at the retry time either way.
    /// The caller holds _gate.
    private void FallBackToClaudeCode()
    {
        if (ClaudeCodeCopy?.Invoke() is not { } copy) return;
        // A copy stamped in the future (a clock change) would hide every later answer.
        if (copy.FetchedAt > _time.GetUtcNow() + TimeSpan.FromMinutes(1)) return;
        UsageResponse usage;
        try { usage = UsageParser.Parse(copy.Json); }
        catch (JsonException) { return; }
        if (!IsAhead(usage, copy.FetchedAt, State.Usage, State.FetchedAt)) return;
        Log?.Invoke($"USAGE {State.Error}{Tag}: showing Claude Code's copy from {copy.FetchedAt:u}, next try {_nextAttempt:u}");
        Publish(State with { Usage = usage, FetchedAt = copy.FetchedAt, FromClaudeCode = true });
    }

    /// Whether a copy is worth showing over the numbers on screen: newer, and with a higher session or
    /// weekly number, or a later reset (a new window, which starts lower). The same numbers change nothing.
    public static bool IsAhead(UsageResponse copy, DateTimeOffset copyAt, UsageResponse? shown, DateTimeOffset? shownAt)
    {
        if (shownAt is { } at && copyAt <= at) return false;
        if (shown is null) return copy.FiveHour is not null || copy.SevenDay is not null;
        return Ahead(copy.FiveHour, shown.FiveHour) || Ahead(copy.SevenDay, shown.SevenDay);

        static bool Ahead(UsageBucket? c, UsageBucket? s) =>
            c is not null && (s is null || c.Utilization > s.Utilization || c.ResetsAt is { } cr && s.ResetsAt is { } sr && cr > sr);
    }

    /// The shortest time between two requests, however often Refresh is asked for.
    /// The usage endpoint allows only a few requests per sign-in token, and Claude Code (and other
    /// tools) spend from the same budget, so a few presses of Refresh must not empty it.
    public static readonly TimeSpan MinimumGap = TimeSpan.FromMinutes(2);

    private DateTimeOffset _lastAttempt = DateTimeOffset.MinValue;

    /// Pokes that arrived during a fetch are answered by that fetch.
    private void Drain()
    {
        while (_poke.Wait(0)) { }
    }

    /// One fetch. Public so the self-test and tests can drive it without the timer.
    public async Task RefreshAsync(CancellationToken cancel = default)
    {
        if (_fetch is null) return;
        await _gate.WaitAsync(cancel).ConfigureAwait(false);
        try
        {
            var now = _time.GetUtcNow();
            var credential = _readCredential();
            if (credential is null)
            {
                Fail(UsageErrorKind.NoCredentials, "No Claude Code sign-in found.", now + Interval);
                return;
            }
            // Claude Code says the token has expired: asking with it can only fail, and still counts.
            // The credentials watcher tries again as soon as Claude Code writes a new one.
            if (credential.IsExpired(now))
            {
                Fail(UsageErrorKind.TokenExpired, "The Claude Code sign-in has expired.", now + Interval);
                return;
            }
            Publish(State with { IsRefreshing = true, Plan = credential.SubscriptionType ?? State.Plan });
            // MinimumGap counts real requests only: a skipped expired token must not delay the new one.
            _lastAttempt = now;
            try
            {
                var (json, usage) = await _fetch(credential.Token, cancel).ConfigureAwait(false);
                now = _time.GetUtcNow();
                _store.Add(new UsageSample(now, json), Account);
                if (_consecutiveRateLimits != 0 || _holdUntil != default) _store.SetHold(null, Account);
                _consecutiveRateLimits = 0;
                _holdUntil = default;
                _nextAttempt = now + Interval;
                Publish(new UsageState(usage, now, null, null, null, credential.SubscriptionType, false));
            }
            catch (UsageException e) when (e.Kind == UsageErrorKind.RateLimited)
            {
                var (retryAt, count) = RateLimitBackoff.Next(_consecutiveRateLimits, e.RetryAfter, _time.GetUtcNow());
                _consecutiveRateLimits = count;
                _holdUntil = retryAt;
                _store.SetHold(new RateLimitHold(retryAt, count), Account);
                Log?.Invoke($"USAGE 429{Tag} {e.Detail}, next try {retryAt:u} (ladder step {count})");
                Fail(e.Kind, e.Message, retryAt);
            }
            catch (UsageException e)
            {
                // A server error's retry-after, when longer than the interval, wins.
                var wait = e.RetryAfter is { } r && r > Interval ? r : Interval;
                if (e.StatusCode is >= 500) Log?.Invoke($"USAGE HTTP {e.StatusCode}{Tag} {e.Detail}");
                Fail(e.Kind, e.Message, _time.GetUtcNow() + wait);
            }
        }
        finally { _gate.Release(); }
    }

    private void Fail(UsageErrorKind kind, string message, DateTimeOffset retryAt)
    {
        _nextAttempt = retryAt;
        Publish(State with { Error = kind, ErrorMessage = message, RetryAt = retryAt, IsRefreshing = false });
        FallBackToClaudeCode();
    }

    private void Publish(UsageState state)
    {
        State = state;
        Changed?.Invoke(state);
    }

    public void Dispose()
    {
        _stop.Cancel();
        _stop.Dispose();
    }
}
