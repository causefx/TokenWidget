using Xunit;
using TokenWidget.Core;
using TokenWidget.Core.Usage;

/// Claude Code's own copy of the usage answer in .claude.json (ClaudeCodeUsageCache), and how the
/// poller shows it instead of asking Anthropic.
public class ClaudeCodeCopyTests : IDisposable
{
    // Every test gets its own files in %TEMP%. Never the real .claude.json or database.
    private readonly string _dir = Directory.CreateTempSubdirectory("TokenWidget-test-").FullName;
    private string ConfigPath => Path.Combine(_dir, ".claude.json");
    private string StorePath => Path.Combine(_dir, "usage.db");

    private const string Usage = """
        {"five_hour":{"utilization":7,"resets_at":"2026-12-17T20:00:00+00:00"},
         "seven_day":{"utilization":62,"resets_at":"2026-12-17T16:00:00+00:00"},
         "seven_day_opus":null,"extra_usage":{"is_enabled":false,"monthly_limit":null,"used_credits":0,"utilization":null},
         "limits":[{"kind":"session","group":"session","percent":7,"resets_at":"2026-12-17T20:00:00+00:00"},
                   {"kind":"weekly_all","group":"weekly","percent":62,"resets_at":"2026-12-17T16:00:00+00:00"}]}
        """;

    /// The shape Claude Code writes, cut down: an account, other settings, and the cached answer.
    private static string Config(DateTimeOffset fetchedAt, string account = "acct-1", string? cachedFor = "acct-1", bool signedIn = true, string usage = Usage) => $$"""
        {
          "numStartups": 17,
          {{(signedIn ? $$"""
          "oauthAccount": {"accountUuid": "{{account}}", "emailAddress": "someone@example.com"},
          """ : "")}}
          "cachedUsageUtilization": {
            "fetchedAtMs": {{fetchedAt.ToUnixTimeMilliseconds()}},
            {{(cachedFor is null ? "" : $"\"accountUuid\": \"{cachedFor}\",")}}
            "utilization": {{usage}}
          }
        }
        """;

    private static UsageSample? ParseText(string json) => ClaudeCodeUsageCache.Parse(new MemoryStream(System.Text.Encoding.UTF8.GetBytes(json)));

    [Fact]
    public void TheCopyKeepsClaudeCodesTimeAndOnlyTheUsage()
    {
        var at = new DateTimeOffset(2026, 12, 17, 15, 57, 35, 646, TimeSpan.Zero);
        var copy = ParseText(Config(at))!;
        Assert.Equal(at, copy.FetchedAt);
        Assert.DoesNotContain("someone@example.com", copy.Json);
        Assert.DoesNotContain("acct-1", copy.Json);
        var summary = UsageSummary.From(UsageParser.Parse(copy.Json));
        Assert.Equal("Session 7% · Week 62%", summary.TrayLine());
    }

    [Fact]
    public void AnotherAccountsCopyOrASignedOutOneIsIgnored()
    {
        var at = DateTimeOffset.UtcNow;
        Assert.Null(ParseText(Config(at, account: "acct-2")));
        Assert.Null(ParseText(Config(at, signedIn: false)));
        Assert.NotNull(ParseText(Config(at, cachedFor: null)));
        Assert.Null(ParseText("""{"oauthAccount":{"accountUuid":"a"}}"""));
        Assert.Null(ParseText("""{"oauthAccount":{"accountUuid":"a"},"cachedUsageUtilization":{"fetchedAtMs":1,"utilization":{"five_hour":null}}}"""));
    }

    [Fact]
    public void AHalfWrittenFileKeepsTheLastCopy()
    {
        var at = DateTimeOffset.UtcNow.AddMinutes(-2);
        File.WriteAllText(ConfigPath, Config(at));
        var cache = new ClaudeCodeUsageCache(ConfigPath);
        Assert.Equal(at.ToUnixTimeMilliseconds(), cache.Read()!.FetchedAt.ToUnixTimeMilliseconds());
        File.WriteAllText(ConfigPath, Config(at.AddMinutes(1))[..40]);
        Assert.Equal(at.ToUnixTimeMilliseconds(), cache.Read()!.FetchedAt.ToUnixTimeMilliseconds());
        File.Delete(ConfigPath);
        Assert.Null(cache.Read());
    }

    [Fact]
    public void ThePathFollowsClaudeCode()
    {
        string? Env(string name) => name == "CLAUDE_CONFIG_DIR" ? _dir : null;
        Assert.Equal(Path.Combine(_dir, ".claude.json"), ClaudeCodeUsageCache.DefaultPath(Env));
        File.WriteAllText(Path.Combine(_dir, ".config.json"), "{}");
        Assert.Equal(Path.Combine(_dir, ".config.json"), ClaudeCodeUsageCache.DefaultPath(Env));
        // No CLAUDE_CONFIG_DIR: next to the .claude folder in the home folder, not inside it.
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        Assert.Equal(Path.Combine(home, ".claude.json"), ClaudeCodeUsageCache.DefaultPath(_ => null));
    }

    private static string UsageAt(int session, int week, string weekResets = "2026-12-17T16:00:00+00:00") =>
        $$"""{"five_hour":{"utilization":{{session}},"resets_at":"2026-12-17T20:00:00+00:00"},"seven_day":{"utilization":{{week}},"resets_at":"{{weekResets}}"} }""";

    /// A poller whose API answers 7 % / 62 % (the same numbers as Claude Code's copy in Config) until told to send 429s.
    private sealed class Api
    {
        public int Calls;
        public volatile bool Limited;
        public UsagePoller.Fetcher Fetch => (_, _) =>
        {
            Interlocked.Increment(ref Calls);
            if (Limited) throw new UsageException(UsageErrorKind.RateLimited, "slow down");
            return Task.FromResult((Usage, UsageParser.Parse(Usage)));
        };
    }

    [Fact]
    public async Task TheApiComesFirst()
    {
        using var store = new UsageStore(StorePath);
        var copy = ParseText(Config(DateTimeOffset.UtcNow.AddSeconds(-10), usage: UsageAt(30, 70)))!;
        var api = new Api();
        using var poller = new UsagePoller(() => new ClaudeCredential("t", null, null), api.Fetch, store) { ClaudeCodeCopy = () => copy };
        poller.Start();
        await WaitFor(() => poller.State.Usage is not null);
        await Task.Delay(200, TestContext.Current.CancellationToken);
        Assert.Equal(1, Volatile.Read(ref api.Calls));
        Assert.Equal(7, poller.State.Usage!.FiveHour!.Utilization);
        Assert.False(poller.State.FromClaudeCode);
    }

    [Fact]
    public async Task WhenTheApiFailsAHigherCopyIsShownAndTheRetryStays()
    {
        using var store = new UsageStore(StorePath);
        var api = new Api();
        UsageSample? copy = null;
        using var poller = new UsagePoller(() => new ClaudeCredential("t", null, null), api.Fetch, store) { ClaudeCodeCopy = () => copy };
        await poller.RefreshAsync(TestContext.Current.CancellationToken);
        copy = ParseText(Config(DateTimeOffset.UtcNow.AddSeconds(1), usage: UsageAt(15, 64)));
        api.Limited = true;
        await poller.RefreshAsync(TestContext.Current.CancellationToken);

        Assert.Equal(UsageErrorKind.RateLimited, poller.State.Error);
        Assert.True(poller.State.FromClaudeCode);
        Assert.Equal(15, poller.State.Usage!.FiveHour!.Utilization);
        Assert.Equal(64, poller.State.Usage!.SevenDay!.Utilization);
        Assert.Equal(copy!.FetchedAt, poller.State.FetchedAt);
        // The API is still asked at the retry time; the store keeps only the API's answers.
        Assert.Equal(poller.State.RetryAt, poller.NextAttempt);
        Assert.InRange((poller.NextAttempt - DateTimeOffset.UtcNow).TotalMinutes, 29, 31);
        Assert.Equal(1, store.Count());
    }

    [Fact]
    public async Task ACopyWithTheSameNumbersChangesNothing()
    {
        using var store = new UsageStore(StorePath);
        var api = new Api();
        UsageSample? copy = null;
        using var poller = new UsagePoller(() => new ClaudeCredential("t", null, null), api.Fetch, store) { ClaudeCodeCopy = () => copy };
        await poller.RefreshAsync(TestContext.Current.CancellationToken);
        var apiAt = poller.State.FetchedAt;
        copy = ParseText(Config(DateTimeOffset.UtcNow.AddSeconds(1)));
        api.Limited = true;
        await poller.RefreshAsync(TestContext.Current.CancellationToken);

        Assert.Equal(UsageErrorKind.RateLimited, poller.State.Error);
        Assert.False(poller.State.FromClaudeCode);
        Assert.Equal(apiAt, poller.State.FetchedAt);
        Assert.Equal(poller.State.RetryAt, poller.NextAttempt);
    }

    [Fact]
    public void AheadMeansNewerWithAHigherNumberOrANewWindow()
    {
        var shownAt = DateTimeOffset.UtcNow;
        var shown = UsageParser.Parse(UsageAt(7, 62));
        bool Ahead(string usage, int secondsLater = 60) => UsagePoller.IsAhead(UsageParser.Parse(usage), shownAt.AddSeconds(secondsLater), shown, shownAt);
        Assert.True(Ahead(UsageAt(8, 62)));
        Assert.True(Ahead(UsageAt(7, 63)));
        Assert.False(Ahead(UsageAt(7, 62)));
        Assert.False(Ahead(UsageAt(5, 60)));
        Assert.False(Ahead(UsageAt(9, 70), secondsLater: -60));
        // The week reset: a lower number in a later window is the newer truth.
        Assert.True(Ahead(UsageAt(7, 1, weekResets: "2026-12-24T16:00:00+00:00")));
        Assert.True(UsagePoller.IsAhead(shown, shownAt, null, null));
    }

    [Fact]
    public async Task APauseAtLaunchLooksAtTheCopyWithoutARequest()
    {
        using (var store = new UsageStore(StorePath))
            store.SetHold(new RateLimitHold(DateTimeOffset.UtcNow.AddHours(2), 3));
        using var reopened = new UsageStore(StorePath);
        var copy = ParseText(Config(DateTimeOffset.UtcNow.AddSeconds(-30)))!;
        using var poller = new UsagePoller(() => new ClaudeCredential("t", null, null),
            (_, _) => throw new InvalidOperationException("must not fetch during the pause"), reopened) { ClaudeCodeCopy = () => copy };
        poller.Start();
        await WaitFor(() => poller.State.Usage is not null);
        Assert.Equal(UsageErrorKind.RateLimited, poller.State.Error);
        Assert.True(poller.State.FromClaudeCode);
        Assert.Equal(7, poller.State.Usage!.FiveHour!.Utilization);
        Assert.Equal(3, reopened.Hold()!.Count);
    }

    [Fact]
    public async Task ACopyNeverShortensAServersRetryAfter()
    {
        using var store = new UsageStore(StorePath);
        UsageSample? copy = null;
        using var poller = new UsagePoller(() => new ClaudeCredential("t", null, null),
            (_, _) => throw new UsageException(UsageErrorKind.Http, "overloaded", TimeSpan.FromMinutes(20), 529), store)
        { ClaudeCodeCopy = () => Volatile.Read(ref copy) };
        poller.Start();
        await WaitFor(() => poller.State.Error == UsageErrorKind.Http);
        var retryAfter = poller.NextAttempt;
        Volatile.Write(ref copy, ParseText(Config(DateTimeOffset.UtcNow.AddMinutes(-1))));
        poller.Poke();
        await WaitFor(() => poller.State.Usage is not null);
        Assert.Equal(retryAfter, poller.NextAttempt);
    }

    [Fact]
    public async Task ANewTokenIsTriedAtOnceAfterAnExpiredOne()
    {
        using var store = new UsageStore(StorePath);
        var credential = new ClaudeCredential("old", DateTimeOffset.UtcNow.AddMinutes(-5), null);
        var calls = 0;
        const string fresh = """{"five_hour":{"utilization":9,"resets_at":null},"seven_day":{"utilization":63,"resets_at":null}}""";
        using var poller = new UsagePoller(() => Volatile.Read(ref credential), (token, _) =>
        {
            Assert.Equal("new", token);
            Interlocked.Increment(ref calls);
            return Task.FromResult((fresh, UsageParser.Parse(fresh)));
        }, store);
        poller.Start();
        await WaitFor(() => poller.State.Error == UsageErrorKind.TokenExpired);
        // Claude Code writes a new token; the credentials watcher pokes.
        Volatile.Write(ref credential, new ClaudeCredential("new", DateTimeOffset.UtcNow.AddHours(8), null));
        poller.Poke();
        await WaitFor(() => Volatile.Read(ref calls) == 1 && poller.State.Error is null);
    }

    private static async Task WaitFor(Func<bool> condition)
    {
        for (var i = 0; i < 100 && !condition(); i++) await Task.Delay(20, TestContext.Current.CancellationToken);
        Assert.True(condition());
    }

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); } catch (IOException) { }
    }
}
