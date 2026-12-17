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
    public UsagePoller(Func<ClaudeCredential?> readCredential, Fetcher? fetch, UsageStore store, TimeProvider? time = null)
    {
        _readCredential = readCredential;
        _fetch = fetch;
        _store = store;
        _time = time ?? TimeProvider.System;
        State = FromStore();
        if (_store.Hold() is { } hold)
        {
            _consecutiveRateLimits = hold.Count;
            _holdUntil = hold.Until;
            if (hold.Until > _time.GetUtcNow())
                State = State with { Error = UsageErrorKind.RateLimited, ErrorMessage = "Anthropic asked to slow down.", RetryAt = hold.Until };
        }
    }

    public UsageState State { get; private set; }

    /// Raised on a worker thread: marshal to the UI thread before touching controls.
    public event Action<UsageState>? Changed;

    /// 5 minutes, like TokenEater. Never less than a minute.
    public TimeSpan Interval { get; set { field = value < TimeSpan.FromMinutes(1) ? TimeSpan.FromMinutes(1) : value; } } = TimeSpan.FromMinutes(5);

    public bool IsOffline => _fetch is null;

    /// Where the poller says what Anthropic answered when it refused (raw headers, never the token).
    public Action<string>? Log { get; set; }

    private UsageState FromStore()
    {
        var plan = _readCredential()?.SubscriptionType;
        if (_store.Latest() is not { } latest) return UsageState.Empty with { Plan = plan };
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
        while (!stop.IsCancellationRequested)
        {
            var wait = _nextAttempt - _time.GetUtcNow();
            if (wait > TimeSpan.Zero)
            {
                bool poked;
                try { poked = await _poke.WaitAsync(wait, stop).ConfigureAwait(false); }
                catch (OperationCanceledException) { return; }
                if (poked)
                {
                    // A poke during a rate-limit pause waits for the pause to end: earlier retries fail.
                    if (_holdUntil > _time.GetUtcNow()) continue;
                    // Pokes come in bursts (a file watcher fires several times per write; Refresh
                    // pressed twice). Never ask Anthropic twice within MinimumGap.
                    if (_time.GetUtcNow() - _lastAttempt < MinimumGap) continue;
                }
            }
            await RefreshAsync(stop).ConfigureAwait(false);
            Drain();
        }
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
            _lastAttempt = now;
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
            try
            {
                var (json, usage) = await _fetch(credential.Token, cancel).ConfigureAwait(false);
                now = _time.GetUtcNow();
                _store.Add(new UsageSample(now, json));
                if (_consecutiveRateLimits != 0 || _holdUntil != default) _store.SetHold(null);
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
                _store.SetHold(new RateLimitHold(retryAt, count));
                Log?.Invoke($"USAGE 429 {e.Detail}, next try {retryAt:u} (ladder step {count})");
                Fail(e.Kind, e.Message, retryAt);
            }
            catch (UsageException e)
            {
                // A server error's retry-after, when longer than the interval, wins.
                var wait = e.RetryAfter is { } r && r > Interval ? r : Interval;
                if (e.StatusCode is >= 500) Log?.Invoke($"USAGE HTTP {e.StatusCode} {e.Detail}");
                Fail(e.Kind, e.Message, _time.GetUtcNow() + wait);
            }
        }
        finally { _gate.Release(); }
    }

    private void Fail(UsageErrorKind kind, string message, DateTimeOffset retryAt)
    {
        _nextAttempt = retryAt;
        Publish(State with { Error = kind, ErrorMessage = message, RetryAt = retryAt, IsRefreshing = false });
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
