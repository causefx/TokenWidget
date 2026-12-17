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
    private static string Config(DateTimeOffset fetchedAt, string account = "acct-1", string? cachedFor = "acct-1", bool signedIn = true) => $$"""
        {
          "numStartups": 17,
          {{(signedIn ? $$"""
          "oauthAccount": {"accountUuid": "{{account}}", "emailAddress": "someone@example.com"},
          """ : "")}}
          "cachedUsageUtilization": {
            "fetchedAtMs": {{fetchedAt.ToUnixTimeMilliseconds()}},
            {{(cachedFor is null ? "" : $"\"accountUuid\": \"{cachedFor}\",")}}
            "utilization": {{Usage}}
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

    [Fact]
    public async Task ANewerCopyIsShownWithoutARequest()
    {
        using var store = new UsageStore(StorePath);
        var copy = ParseText(Config(DateTimeOffset.UtcNow.AddMinutes(-1)))!;
        var calls = 0;
        using var poller = new UsagePoller(() => new ClaudeCredential("t", null, "max"), (_, _) =>
        {
            Interlocked.Increment(ref calls);
            throw new UsageException(UsageErrorKind.RateLimited, "slow down");
        }, store) { ClaudeCodeCopy = () => copy };
        poller.Start();
        await WaitFor(() => poller.State.Usage is not null);
        poller.Poke();
        await Task.Delay(300, TestContext.Current.CancellationToken);
        Assert.Equal(0, Volatile.Read(ref calls));
        Assert.Equal(copy.FetchedAt, poller.State.FetchedAt);
        Assert.Equal(62, poller.State.Usage!.SevenDay!.Utilization);
        Assert.Equal(1, store.Count());
    }

    [Fact]
    public async Task DuringAPauseClaudeCodesCopyKeepsTheNumbersCurrent()
    {
        using (var store = new UsageStore(StorePath))
            store.SetHold(new RateLimitHold(DateTimeOffset.UtcNow.AddHours(2), 3));
        using var reopened = new UsageStore(StorePath);
        var copy = ParseText(Config(DateTimeOffset.UtcNow.AddSeconds(-30)))!;
        using var poller = new UsagePoller(() => new ClaudeCredential("t", null, null),
            (_, _) => throw new InvalidOperationException("must not fetch during the pause"), reopened) { ClaudeCodeCopy = () => copy };
        Assert.Equal(UsageErrorKind.RateLimited, poller.State.Error);
        poller.Start();
        await WaitFor(() => poller.State.Usage is not null);
        Assert.Null(poller.State.Error);
        Assert.Equal(7, poller.State.Usage!.FiveHour!.Utilization);
        // The pause itself still stands: the copy is no answer to our own request.
        Assert.Equal(3, reopened.Hold()!.Count);
    }

    [Fact]
    public async Task AnOldCopyStillLeadsToARequest()
    {
        using var store = new UsageStore(StorePath);
        var copy = ParseText(Config(DateTimeOffset.UtcNow.AddMinutes(-30)))!;
        var calls = 0;
        const string fresh = """{"five_hour":{"utilization":9,"resets_at":null},"seven_day":{"utilization":63,"resets_at":null}}""";
        using var poller = new UsagePoller(() => new ClaudeCredential("t", null, null), (_, _) =>
        {
            Interlocked.Increment(ref calls);
            return Task.FromResult((fresh, UsageParser.Parse(fresh)));
        }, store) { ClaudeCodeCopy = () => copy };
        poller.Start();
        await WaitFor(() => Volatile.Read(ref calls) > 0 && poller.State.Usage?.FiveHour?.Utilization == 9);
        Assert.Equal(1, Volatile.Read(ref calls));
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
