using System.Globalization;
using TokenWidget.Core;
using TokenWidget.Core.Usage;
using Xunit;

public class CredentialTests
{
    [Fact]
    public void ReadsTokenExpiryAndPlan()
    {
        var c = ClaudeCredential.Parse("""{"claudeAiOauth":{"accessToken":"sk-test","expiresAt":1797368400000,"subscriptionType":"pro"}}""");
        Assert.NotNull(c);
        Assert.Equal("sk-test", c.Token);
        Assert.Equal(1797368400, c.ExpiresAt!.Value.ToUnixTimeSeconds());
        Assert.Equal("pro", c.SubscriptionType);
    }

    [Fact]
    public void ExpiryInSecondsIsReadAsSeconds() =>
        Assert.Equal(1797368400, ClaudeCredential.Parse("""{"claudeAiOauth":{"accessToken":"t","expiresAt":1797368400}}""")!.ExpiresAt!.Value.ToUnixTimeSeconds());

    [Theory]
    [InlineData("")]
    [InlineData("not json")]
    [InlineData("""{"claudeAiOauth":{"accessToken":""}}""")]
    [InlineData("""{"other":{}}""")]
    public void MissingOrEmptyTokenIsNull(string json) => Assert.Null(ClaudeCredential.Parse(json));

    [Fact]
    public void ToStringNeverShowsTheToken() =>
        Assert.DoesNotContain("sk-secret", new ClaudeCredential("sk-secret", null, "max").ToString());

    [Fact]
    public void ConfigFolderHonoursClaudeConfigDir()
    {
        Assert.Equal(@"D:\claude-work", ClaudeCredentialsFile.ConfigFolder(k => k == "CLAUDE_CONFIG_DIR" ? @"D:\claude-work" : null));
        Assert.EndsWith(".claude", ClaudeCredentialsFile.ConfigFolder(_ => null));
    }
}

public class PacingTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 15, 12, 0, 0, TimeSpan.Zero);

    [Theory]
    // 5 h window, 2.5 h left: half elapsed, 50 % expected.
    [InlineData(50, PacingZone.OnTrack)]
    [InlineData(39, PacingZone.Chill)]
    [InlineData(65, PacingZone.Warning)]
    [InlineData(71, PacingZone.Hot)]
    public void ZonesFollowTheMargin(double used, PacingZone zone)
    {
        var result = Pacing.Calculate(new UsageBucket(used, Now.AddHours(2.5)), Pacing.SessionWindow, Now);
        Assert.Equal(50, result!.ExpectedUsage, 3);
        Assert.Equal(zone, result.Zone);
    }

    [Fact]
    public void NoResetNoPacing() => Assert.Null(Pacing.Calculate(new UsageBucket(50, null), Pacing.SessionWindow, Now));

    [Fact]
    public void CoolingDateIsWhenThePaceCatchesUp()
    {
        // 20 pts ahead on a 5 h window: 20 % of 5 h = 1 h.
        var result = Pacing.Calculate(new UsageBucket(70, Now.AddHours(2.5)), Pacing.SessionWindow, Now)!;
        Assert.Equal(Now.AddHours(1), result.CoolingAt);
        Assert.Null(Pacing.Calculate(new UsageBucket(10, Now.AddHours(2.5)), Pacing.SessionWindow, Now)!.CoolingAt);
    }
}

public class RunOutTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 15, 12, 0, 0, TimeSpan.Zero);

    /// A 5-hour window that started this long ago.
    private static RunOut? Session(double used, TimeSpan elapsed, bool critical = false, DateTimeOffset? now = null) =>
        Pacing.RunsOut(new UsageBucket(used, (now ?? Now) - elapsed + Pacing.SessionWindow), Pacing.SessionWindow, now ?? Now, critical);

    [Fact]
    public void FarAheadOfPaceItSaysWhenItRunsOutAndWhenAPauseHelps()
    {
        // Halfway through, 75 % used: the last quarter lasts 50 minutes, and 25 points are a quarter of 5 hours.
        var runOut = Session(75, TimeSpan.FromHours(2.5))!;
        Assert.Equal(Now.AddMinutes(50), runOut.At);
        Assert.Equal(Now.AddMinutes(75), runOut.BackOnPaceAt);
    }

    [Theory]
    [InlineData(0)]      // not used yet
    [InlineData(30)]     // under pace
    [InlineData(60)]     // ahead, but still "On track"
    [InlineData(100)]    // at the limit: the reset says it all
    public void OtherwiseItSaysNothing(double used) => Assert.Null(Session(used, TimeSpan.FromHours(2.5)));

    [Fact]
    public void AFewPercentEarlySayNothing()
    {
        Assert.Null(Session(8, TimeSpan.FromMinutes(12)));     // 8 % in 12 minutes would run out after 2.5 hours
        Assert.Null(Session(20, TimeSpan.FromMinutes(4)));
        Assert.NotNull(Session(25, TimeSpan.FromMinutes(20))); // a quarter gone in 20 minutes is worth a warning
    }

    [Fact]
    public void NearlyUsedUpItWarnsThoughOnTrack()
    {
        // Half an hour left and 96 % used: only 6 points ahead, and 11 minutes to go.
        var elapsed = TimeSpan.FromHours(4.5);
        Assert.Null(Session(96, elapsed));
        Assert.Equal(Now.AddMinutes(10), Session(96, elapsed, critical: true)!.At);
        // Out one minute before the reset is no news.
        Assert.Null(Session(99, TimeSpan.FromMinutes(296), critical: true));
    }

    [Fact]
    public void NoResetNoRunOut() => Assert.Null(Pacing.RunsOut(new UsageBucket(90, null), Pacing.SessionWindow, Now, critical: true));

    [Fact]
    public void ATimeThatHasPassedIsNeverShown()
    {
        // 97.5 % after 81 minutes: two minutes left at 12:00:20, and the nearest 5 minutes would be 12:00.
        var now = Now.AddSeconds(20);
        Assert.Equal(Now.AddMinutes(5), Session(97.5, TimeSpan.FromMinutes(81), now: now)!.At);
    }

    [Fact]
    public void FarOffItRoundsToTheHour()
    {
        // Two days into the week and 62 % used: out in 29 hours and 25 minutes.
        var runOut = Pacing.RunsOut(new UsageBucket(62, Now.AddDays(5)), Pacing.WeekWindow, Now, critical: false)!;
        Assert.Equal(0, runOut.At.Minute);
        Assert.InRange(runOut.At - Now, TimeSpan.FromHours(28.9), TimeSpan.FromHours(30));
        Assert.Equal(0, runOut.BackOnPaceAt.Minute);
    }

    [Fact]
    public void ItsWordsNameTheDayOnlyWhenItIsAnother()
    {
        var culture = CultureInfo.GetCultureInfo("en-US");
        var noon = new DateTimeOffset(new DateTime(2026, 12, 15, 12, 0, 0, DateTimeKind.Local));
        var today = new RunOut(noon.AddMinutes(220), noon.AddMinutes(130));
        Assert.Matches(@"^Runs out around 3:40\sPM$", today.Text(noon, culture));
        Assert.Matches(@"^Back on pace at\s2:10\sPM if you pause$", today.PauseText(noon, culture));
        var later = new RunOut(noon.AddDays(2).AddHours(2), noon.AddDays(1));
        Assert.Matches(@"^Runs out around Thu\s2:00\sPM$", later.Text(noon, culture));
        Assert.Matches(@"^Back on pace Wed\s12:00\sPM if you pause$", later.PauseText(noon, culture));
    }
}

public class TrayTipTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 15, 12, 0, 0, TimeSpan.Zero);

    private static string Tip(double session, double week, string who = "Claude", string? problem = null) =>
        UsageSummary.From(new UsageResponse { FiveHour = new(session, Now.AddMinutes(150)), SevenDay = new(week, Now.AddDays(3.5)) })
            .TrayTip(who, Now, m => m.Severity(), problem);

    [Fact]
    public void ACalmTipIsTheNumbersAndTheReset() =>
        Assert.Equal("Claude: Session 42% · Week 18%\nSession resets in 2h30", Tip(42, 18));

    [Fact]
    public void ALimitThatRunsOutSaysWhenAndHowLongAPauseTakes()
    {
        var lines = Tip(75, 18).Split('\n');
        Assert.Equal(3, lines.Length);
        Assert.StartsWith("Session runs out around ", lines[1]);
        Assert.EndsWith(", resets in 2h30", lines[1]);
        Assert.EndsWith(" if you pause", lines[2]);
    }

    [Fact]
    public void AWeekThatRunsOutHasItsOwnLine()
    {
        var lines = Tip(42, 70).Split('\n');
        Assert.Equal("Session resets in 2h30", lines[1]);
        Assert.StartsWith("Week runs out around ", lines[2]);
        Assert.StartsWith("Back on pace ", lines[3]);
    }

    [Fact]
    public void WhatHasNoRoomIsLeftOutWhole()
    {
        Assert.EndsWith(" if you pause\nPaused", Tip(75, 18, problem: "Paused"));
        // Both run out and the sign-in is gone, on an account with a long name: Windows would cut the last lines short.
        const string problem = "Not signed in: run Claude Code with CLAUDE_CONFIG_DIR, then /login";
        foreach (var tip in new[] { Tip(75, 70), Tip(75, 70, problem: problem), Tip(75, 70, "Client projects", "Couldn't update"), Tip(75, 70, "Client projects", problem) })
        {
            Assert.InRange(tip.Length, 1, UsageSummary.TrayTipLength);
            Assert.DoesNotContain("if you pause", tip);
            Assert.Contains("Session 75% · Week 70%", tip);
            Assert.True(tip.EndsWith(problem, StringComparison.Ordinal) || tip.Contains("\nSession runs out around ", StringComparison.Ordinal), tip);
        }
    }
}

public class CountdownTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 15, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public void SessionFormats()
    {
        Assert.Equal("1h25", ResetCountdown.SessionRelative(Now.AddMinutes(85), Now));
        Assert.Equal("25min", ResetCountdown.SessionRelative(Now.AddMinutes(25), Now));
        Assert.Equal("now", ResetCountdown.SessionRelative(Now.AddMinutes(-1), Now));
        Assert.Equal("", ResetCountdown.SessionRelative(null, Now));
    }

    [Fact]
    public void WeeklyFormats()
    {
        Assert.Equal("3d 14h", ResetCountdown.WeeklyRelative(Now.AddDays(3).AddHours(14).AddMinutes(20), Now));
        Assert.Equal("14h 05", ResetCountdown.WeeklyRelative(Now.AddHours(14).AddMinutes(5), Now));
        Assert.Equal("25min", ResetCountdown.WeeklyRelative(Now.AddMinutes(25), Now));
    }

    [Fact]
    public void AbsoluteShowsTheDayBeyondToday()
    {
        var culture = CultureInfo.GetCultureInfo("en-US");
        var text = ResetCountdown.Absolute(Now.AddDays(2), Now, culture);
        Assert.Matches(@"^[A-Z][a-z]{2} ", text);
    }
}

public class BackoffTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 15, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public void LadderClimbsAndCaps()
    {
        var count = 0;
        var waits = new List<TimeSpan>();
        for (var i = 0; i < 7; i++)
        {
            var (at, next) = RateLimitBackoff.Next(count, null, Now);
            waits.Add(at - Now);
            count = next;
        }
        Assert.Equal([30, 60, 120, 240, 360, 360, 360], waits.Select(w => (int)w.TotalMinutes));
    }

    [Fact]
    public void ARealRetryAfterIsHonoured()
    {
        var (at, count) = RateLimitBackoff.Next(2, TimeSpan.FromSeconds(90), Now);
        Assert.Equal(Now.AddSeconds(90), at);
        Assert.Equal(2, count);
    }
}

public class UsageStoreTests : IDisposable
{
    // Every test gets its own file in %TEMP%. Never the real database.
    private readonly string _path = Path.Combine(Path.GetTempPath(), $"TokenWidget-test-{Guid.NewGuid():N}.db");

    [Fact]
    public void LatestSampleSurvivesReopening()
    {
        var t = new DateTimeOffset(2026, 12, 15, 12, 0, 0, TimeSpan.Zero);
        using (var store = new UsageStore(_path))
        {
            store.Add(new UsageSample(t, """{"a":1}"""));
            store.Add(new UsageSample(t.AddMinutes(5), """{"a":2}"""));
        }
        using var reopened = new UsageStore(_path);
        Assert.Equal("""{"a":2}""", reopened.Latest()!.Json);
        Assert.Equal(t.AddMinutes(5), reopened.Latest()!.FetchedAt);
        Assert.Equal(2, reopened.Since(t).Count);
    }

    [Fact]
    public void OldSamplesArePruned()
    {
        var t = new DateTimeOffset(2026, 12, 15, 12, 0, 0, TimeSpan.Zero);
        using var store = new UsageStore(_path);
        store.Add(new UsageSample(t - UsageStore.Retention - TimeSpan.FromDays(1), "{}"));
        store.Add(new UsageSample(t, "{}"));
        Assert.Equal(1, store.Count());
    }

    public void Dispose()
    {
        foreach (var suffix in new[] { "", "-wal", "-shm" }) File.Delete(_path + suffix);
    }
}

public class PollerTests : IDisposable
{
    private readonly string _path = Path.Combine(Path.GetTempPath(), $"TokenWidget-test-{Guid.NewGuid():N}.db");
    private const string Json = """{"five_hour":{"utilization":42,"resets_at":null},"seven_day":{"utilization":18,"resets_at":null}}""";

    [Fact]
    public async Task ASuccessfulFetchIsSavedAndShown()
    {
        using var store = new UsageStore(_path);
        using var poller = new UsagePoller(() => new ClaudeCredential("t", null, "pro"),
            (_, _) => Task.FromResult((Json, UsageParser.Parse(Json))), store);
        await poller.RefreshAsync(TestContext.Current.CancellationToken);
        Assert.Null(poller.State.Error);
        Assert.Equal("Session 42% · Week 18%", poller.State.Summary!.TrayLine());
        Assert.Equal(1, store.Count());
    }

    [Fact]
    public async Task AnErrorKeepsTheLastGoodNumbers()
    {
        using var store = new UsageStore(_path);
        var fail = false;
        using var poller = new UsagePoller(() => new ClaudeCredential("t", null, null), (_, _) =>
            fail ? throw new UsageException(UsageErrorKind.TokenExpired, "expired") : Task.FromResult((Json, UsageParser.Parse(Json))), store);
        await poller.RefreshAsync(TestContext.Current.CancellationToken);
        fail = true;
        await poller.RefreshAsync(TestContext.Current.CancellationToken);
        Assert.Equal(UsageErrorKind.TokenExpired, poller.State.Error);
        Assert.Equal(42, poller.State.Usage!.FiveHour!.Utilization);
        Assert.Contains("Open Claude Code", poller.State.ErrorAdvice);
    }

    [Fact]
    public async Task ABurstOfRefreshesMakesOneRequest()
    {
        using var store = new UsageStore(_path);
        var calls = 0;
        using var poller = new UsagePoller(() => new ClaudeCredential("t", null, null), (_, _) =>
        {
            Interlocked.Increment(ref calls);
            return Task.FromResult((Json, UsageParser.Parse(Json)));
        }, store);
        poller.Start();
        // The first fetch runs at start; five pokes right after (a file watcher burst) ask for nothing more.
        for (var i = 0; i < 50 && Volatile.Read(ref calls) == 0; i++) await Task.Delay(20, TestContext.Current.CancellationToken);
        for (var i = 0; i < 5; i++) poller.Poke();
        await Task.Delay(500, TestContext.Current.CancellationToken);
        Assert.Equal(1, Volatile.Read(ref calls));
    }

    [Fact]
    public async Task APauseOutlivesARestartAndTheLadderGoesOn()
    {
        var limited = new UsagePoller.Fetcher((_, _) => throw new UsageException(UsageErrorKind.RateLimited, "slow down"));
        DateTimeOffset firstUntil;
        using (var store = new UsageStore(_path))
        using (var poller = new UsagePoller(() => new ClaudeCredential("t", null, null), limited, store))
        {
            await poller.RefreshAsync(TestContext.Current.CancellationToken);
            firstUntil = poller.State.RetryAt!.Value;
            var hold = store.Hold()!;
            Assert.Equal(1, hold.Count);
            Assert.InRange(hold.Until - firstUntil, TimeSpan.FromMilliseconds(-1), TimeSpan.Zero); // kept to the millisecond
        }

        // The next copy (an update, the widget board's handover) shows the pause and asks nothing.
        var calls = 0;
        using (var store = new UsageStore(_path))
        using (var poller = new UsagePoller(() => new ClaudeCredential("t", null, null), (_, _) =>
        {
            Interlocked.Increment(ref calls);
            throw new UsageException(UsageErrorKind.RateLimited, "slow down");
        }, store))
        {
            Assert.Equal(UsageErrorKind.RateLimited, poller.State.Error);
            Assert.InRange(poller.State.RetryAt!.Value - firstUntil, TimeSpan.FromMilliseconds(-1), TimeSpan.Zero);
            poller.Start();
            poller.Poke();
            await Task.Delay(300, TestContext.Current.CancellationToken);
            Assert.Equal(0, Volatile.Read(ref calls));

            // Once it does ask and is refused again, the wait doubles instead of starting over at 30 minutes.
            await poller.RefreshAsync(TestContext.Current.CancellationToken);
            Assert.Equal(2, store.Hold()!.Count);
            Assert.InRange((poller.State.RetryAt!.Value - DateTimeOffset.UtcNow).TotalMinutes, 59, 61);
        }

        // A good answer ends the pause for good.
        using (var store = new UsageStore(_path))
        using (var poller = new UsagePoller(() => new ClaudeCredential("t", null, null), (_, _) => Task.FromResult((Json, UsageParser.Parse(Json))), store))
        {
            await poller.RefreshAsync(TestContext.Current.CancellationToken);
            Assert.Null(store.Hold());
            Assert.Null(poller.State.Error);
        }
    }

    [Fact]
    public async Task ALongForgottenPauseStartsTheLadderOver()
    {
        using var store = new UsageStore(_path);
        store.SetHold(new RateLimitHold(DateTimeOffset.UtcNow.AddDays(-7), 5));
        using var poller = new UsagePoller(() => new ClaudeCredential("t", null, null),
            (_, _) => throw new UsageException(UsageErrorKind.RateLimited, "slow down"), store);
        Assert.Null(poller.State.Error);
        await poller.RefreshAsync(TestContext.Current.CancellationToken);
        Assert.Equal(1, store.Hold()!.Count);
    }

    [Fact]
    public async Task ALaunchWithAFreshAnswerAsksNothing()
    {
        using var store = new UsageStore(_path);
        store.Add(new UsageSample(DateTimeOffset.UtcNow.AddMinutes(-1), Json));
        var calls = 0;
        using var poller = new UsagePoller(() => new ClaudeCredential("t", null, null), (_, _) =>
        {
            Interlocked.Increment(ref calls);
            return Task.FromResult((Json, UsageParser.Parse(Json)));
        }, store);
        poller.Start();
        await Task.Delay(300, TestContext.Current.CancellationToken);
        Assert.Equal(0, Volatile.Read(ref calls));
        Assert.Equal(42, poller.State.Usage!.FiveHour!.Utilization);
    }

    [Fact]
    public async Task AnExpiredTokenIsNeverSent()
    {
        using var store = new UsageStore(_path);
        using var poller = new UsagePoller(() => new ClaudeCredential("t", DateTimeOffset.UtcNow.AddMinutes(-5), null),
            (_, _) => throw new InvalidOperationException("must not fetch"), store);
        await poller.RefreshAsync(TestContext.Current.CancellationToken);
        Assert.Equal(UsageErrorKind.TokenExpired, poller.State.Error);
    }

    [Fact]
    public async Task AServerErrorsRetryAfterIsHonoured()
    {
        using var store = new UsageStore(_path);
        using var poller = new UsagePoller(() => new ClaudeCredential("t", null, null),
            (_, _) => throw new UsageException(UsageErrorKind.Http, "overloaded", TimeSpan.FromMinutes(20), 529), store);
        await poller.RefreshAsync(TestContext.Current.CancellationToken);
        Assert.InRange((poller.State.RetryAt!.Value - DateTimeOffset.UtcNow).TotalMinutes, 19, 21);
    }

    [Fact]
    public async Task NoCredentialsSaysHowToSignIn()
    {
        using var store = new UsageStore(_path);
        using var poller = new UsagePoller(() => null, (_, _) => throw new InvalidOperationException("must not fetch"), store);
        await poller.RefreshAsync(TestContext.Current.CancellationToken);
        Assert.Equal(UsageErrorKind.NoCredentials, poller.State.Error);
    }

    [Fact]
    public void OfflineModeShowsTheStore()
    {
        using (var store = new UsageStore(_path)) store.Add(new UsageSample(DateTimeOffset.UtcNow, Json));
        using var reopened = new UsageStore(_path);
        using var poller = new UsagePoller(() => null, null, reopened);
        Assert.True(poller.IsOffline);
        Assert.Equal(18, poller.State.Usage!.SevenDay!.Utilization);
    }

    public void Dispose()
    {
        foreach (var suffix in new[] { "", "-wal", "-shm" }) File.Delete(_path + suffix);
    }
}

public class ThresholdTests
{
    [Theory]
    [InlineData(59, Severity.Normal)]
    [InlineData(60, Severity.Warning)]
    [InlineData(84, Severity.Warning)]
    [InlineData(85, Severity.Critical)]
    [InlineData(104, Severity.Critical)]
    public void DefaultsAreSixtyAndEightyFive(double percent, Severity expected) =>
        Assert.Equal(expected, UsageThresholds.Default.Of(percent));

    [Fact]
    public void LowerLevelsWarnSooner()
    {
        var t = new UsageThresholds(40, 70);
        Assert.Equal(Severity.Warning, t.Of(42));
        Assert.Equal(Severity.Critical, t.Of(70));
    }

    [Theory]
    [InlineData(90, 80, 79, 80)]
    [InlineData(0, 0, 1, 2)]
    [InlineData(50, 150, 50, 100)]
    [InlineData(100, 100, 99, 100)]
    public void InvalidLevelsAreFixed(int warning, int critical, int validWarning, int validCritical) =>
        Assert.Equal(new UsageThresholds(validWarning, validCritical), new UsageThresholds(warning, critical).Valid());
}
