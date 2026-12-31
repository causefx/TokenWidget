using System.Text;
using TokenWidget.Core;
using TokenWidget.Core.Activity;
using Xunit;

public class TranscriptReaderTests
{
    // A real line's shape (December 2026), shortened: Claude Code writes one of these per content block.
    public static string Line(string id = "msg_1", string request = "req_1", string model = "claude-opus-5-5", string at = "2026-12-16T16:16:29.107Z",
        string cwd = @"C:\\Users\\me\\projects\\api", string session = "s1", long input = 2, long output = 189, long read = 23576,
        long w5 = 0, long w1 = 29020, string extra = "") =>
        $$$"""{"parentUuid":"p","cwd":"{{{cwd}}}","sessionId":"{{{session}}}","type":"assistant","timestamp":"{{{at}}}","requestId":"{{{request}}}","message":{"model":"{{{model}}}","id":"{{{id}}}","type":"message","role":"assistant","content":[{"type":"text","text":"secret words"}],"usage":{"input_tokens":{{{input}}},"cache_creation_input_tokens":{{{w5 + w1}}},"cache_read_input_tokens":{{{read}}},"output_tokens":{{{output}}},"server_tool_use":{"web_search_requests":0},"cache_creation":{"ephemeral_1h_input_tokens":{{{w1}}},"ephemeral_5m_input_tokens":{{{w5}}}}{{{extra}}}""" + "}}}";

    private static List<TokenEvent> Read(string line) => TranscriptReader.Read(Encoding.UTF8.GetBytes(line));

    [Fact]
    public void ReadsTokensModelSessionAndFolder()
    {
        var e = Assert.Single(Read(Line()));
        Assert.Equal("msg_1|req_1", e.Key);
        Assert.Equal("claude-opus-5-5", e.Model);
        Assert.Equal("s1", e.Session);
        Assert.Equal(@"C:\Users\me\projects\api", e.Project);
        Assert.Equal((2, 189, 23576, 0, 29020), (e.Input, e.Output, e.CacheRead, e.CacheWrite5m, e.CacheWrite1h));
        Assert.Equal(new DateTimeOffset(2026, 12, 16, 16, 16, 29, 107, TimeSpan.Zero), e.At);
    }

    [Theory]
    [InlineData("""{"type":"user","message":{"role":"user","content":"hello"}}""")]
    [InlineData("""{"type":"assistant","timestamp":"2026-12-16T16:16:29Z","message":{"model":"<synthetic>","id":"m","usage":{"input_tokens":0,"output_tokens":0}}}""")]
    [InlineData("""{"type":"assistant","timestamp":"2026-12-16T16:16:29Z","message":{"model":"claude-opus-5-5","id":"m","usage":{"input_tok""")]
    [InlineData("not json \"usage\" \"assistant\"")]
    public void SkipsOtherLinesAndBrokenOnes(string line) => Assert.Empty(Read(line));

    [Fact]
    public void AnAdvisorCallCountsOnItsOwn()
    {
        var events = Read(Line(extra: ""","iterations":[{"input_tokens":2,"output_tokens":100,"type":"message"},{"input_tokens":127014,"output_tokens":4406,"cache_read_input_tokens":0,"cache_creation_input_tokens":0,"type":"advisor_message","model":"claude-opus-5-5"}]"""));
        Assert.Equal(2, events.Count);
        Assert.Equal("msg_1|req_1|advisor|1", events[1].Key);
        Assert.Equal((127014, 4406), (events[1].Input, events[1].Output));
    }

    [Fact]
    public void AWriteWithoutItsSplitIsTheHourCache()
    {
        var line = """{"type":"assistant","timestamp":"2026-12-16T16:16:29Z","sessionId":"s","requestId":"r","message":{"model":"claude-opus-5-5","id":"m","usage":{"input_tokens":10,"output_tokens":3086,"cache_read_input_tokens":697336,"cache_creation_input_tokens":3346}}}""";
        var e = Assert.Single(Read(line));
        Assert.Equal((0, 3346), (e.CacheWrite5m, e.CacheWrite1h));
        // Claude Code's own cost for these tokens: $0.2279952.
        Assert.Equal(0.2279952, ModelPrices.Cost(e)!.Value, 6);
    }
}

public class ModelPriceTests
{
    private static TokenEvent E(string model, long input = 0, long output = 0, long read = 0, long w5 = 0, long w1 = 0, int web = 0) =>
        new("k", DateTimeOffset.UnixEpoch, "s", "p", model, input, output, read, w5, w1, web);

    [Fact]
    public void OpusFiveFivePrices()
    {
        // 1M of each: $4 in, $20 out, $0.20 cache read, $5 for 5-minute writes, $8 for 1-hour writes.
        Assert.Equal(4, ModelPrices.Cost(E("claude-opus-5-5", input: 1_000_000))!.Value, 6);
        Assert.Equal(20, ModelPrices.Cost(E("claude-opus-5-5", output: 1_000_000))!.Value, 6);
        Assert.Equal(0.20, ModelPrices.Cost(E("claude-opus-5-5", read: 1_000_000))!.Value, 6);
        Assert.Equal(5, ModelPrices.Cost(E("claude-opus-5-5", w5: 1_000_000))!.Value, 6);
        Assert.Equal(8, ModelPrices.Cost(E("claude-opus-5-5", w1: 1_000_000))!.Value, 6);
        Assert.Equal(0.03, ModelPrices.Cost(E("claude-opus-5-5", web: 3))!.Value, 6);
    }

    /// Dollars for 1M of each kind, as on Anthropic's price page.
    [Theory]
    [InlineData("claude-opus-5-6", 4, 20, 0.20, 5, 8)]
    [InlineData("claude-sonnet-5-6", 2, 10, 0.10, 2.50, 4)]
    public void FiveSixPrices(string model, double input, double output, double read, double write5m, double write1h)
    {
        Assert.Equal(input, ModelPrices.Cost(E(model, input: 1_000_000))!.Value, 6);
        Assert.Equal(output, ModelPrices.Cost(E(model, output: 1_000_000))!.Value, 6);
        Assert.Equal(read, ModelPrices.Cost(E(model, read: 1_000_000))!.Value, 6);
        Assert.Equal(write5m, ModelPrices.Cost(E(model, w5: 1_000_000))!.Value, 6);
        Assert.Equal(write1h, ModelPrices.Cost(E(model, w1: 1_000_000))!.Value, 6);
    }

    [Fact]
    public void HaikuCostsMoreAboveAHundredThousandTokens()
    {
        Assert.Equal(0.01, ModelPrices.Cost(E("claude-haiku-5-5", input: 100_000))!.Value, 6);
        Assert.Equal(0.0500005, ModelPrices.Cost(E("claude-haiku-5-5", input: 100_001))!.Value, 7);
    }

    [Fact]
    public void AnUnknownModelHasNoPrice() => Assert.Null(ModelPrices.Cost(E("some-new-model", input: 1000)));

    [Theory]
    [InlineData("claude-opus-5-5", "Opus 5.5")]
    [InlineData("claude-haiku-4-5-20251001", "Haiku 4.5")]
    [InlineData("claude-fable-5", "Fable 5")]
    [InlineData("claude-sonnet-5-5[1m]", "Sonnet 5.5")]
    [InlineData("gpt-x", "gpt-x")]
    public void DisplayNames(string model, string name) => Assert.Equal(name, ModelPrices.DisplayName(model));
}

public sealed class TranscriptScannerTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "tw-scan-" + Guid.NewGuid().ToString("N"));
    private readonly UsageStore _store;

    public TranscriptScannerTests()
    {
        Directory.CreateDirectory(Path.Combine(_dir, "proj", "s1", "subagents"));
        _store = new UsageStore(Path.Combine(_dir, "test.db"));
    }

    public void Dispose()
    {
        _store.Dispose();
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        try { Directory.Delete(_dir, true); } catch (IOException) { }
    }

    [Fact]
    public void RepeatedLinesCountOnceAndSubagentLogsCount()
    {
        var log = Path.Combine(_dir, "proj", "s1.jsonl");
        // Claude Code writes an answer once per content block: three lines, one answer.
        File.WriteAllText(log, TranscriptReaderTests.Line() + "\n" + TranscriptReaderTests.Line() + "\n" + TranscriptReaderTests.Line() + "\n");
        File.WriteAllText(Path.Combine(_dir, "proj", "s1", "subagents", "agent-a.jsonl"), TranscriptReaderTests.Line(id: "msg_2", request: "req_2") + "\n");
        TranscriptScanner.Scan(_dir, _store, TestContext.Current.CancellationToken);
        Assert.Equal(2, _store.TokenEventsSince(DateTimeOffset.UnixEpoch).Count);
    }

    [Fact]
    public void AScanReadsOnlyWhatIsNewAndWaitsForAnUnfinishedLine()
    {
        var log = Path.Combine(_dir, "proj", "s1.jsonl");
        var second = TranscriptReaderTests.Line(id: "msg_2", request: "req_2");
        File.WriteAllText(log, TranscriptReaderTests.Line() + "\n" + second[..40]);
        TranscriptScanner.Scan(_dir, _store, TestContext.Current.CancellationToken);
        Assert.Single(_store.TokenEventsSince(DateTimeOffset.UnixEpoch));

        File.AppendAllText(log, second[40..] + "\n");
        File.SetLastWriteTimeUtc(log, DateTime.UtcNow.AddSeconds(5));
        Assert.Equal(1, TranscriptScanner.Scan(_dir, _store, TestContext.Current.CancellationToken));
        Assert.Equal(2, _store.TokenEventsSince(DateTimeOffset.UnixEpoch).Count);
        // Nothing changed: nothing read.
        Assert.Equal(0, TranscriptScanner.Scan(_dir, _store, TestContext.Current.CancellationToken));
    }

    [Fact]
    public void AMissingFolderIsNoActivity() => Assert.Equal(0, TranscriptScanner.Scan(Path.Combine(_dir, "nope"), _store, TestContext.Current.CancellationToken));
}

public class ActivityReportTests
{
    private static readonly TimeZoneInfo Zone = TimeZoneInfo.CreateCustomTimeZone("test-5", TimeSpan.FromHours(-5), "test", "test");
    // 10:00 local (-05:00) on Wednesday, Dec 16 2026.
    private static readonly DateTimeOffset Now = new(2026, 12, 16, 15, 0, 0, TimeSpan.Zero);

    private static TokenEvent E(string key, DateTimeOffset at, string session = "s1", string project = "api", string model = "claude-opus-5-5", long output = 1_000_000) =>
        new(key, at, session, project, model, 0, output, 0, 0, 0);

    [Fact]
    public void TodayStartsAtLocalMidnight()
    {
        var events = new[]
        {
            E("a", new(2026, 12, 16, 5, 30, 0, TimeSpan.Zero)),   // 00:30 local: today
            E("b", new(2026, 12, 16, 4, 30, 0, TimeSpan.Zero)),   // 23:30 local yesterday
        };
        var r = ActivityReport.Build(events, Now, Zone, DayOfWeek.Sunday);
        Assert.Equal(20, r.TodayCost, 6);
        Assert.Equal(20, r.LastDays[^1], 6);
        Assert.Equal(20, r.LastDays[^2], 6);
    }

    [Fact]
    public void ProjectsRankByCostAndModelsSplit()
    {
        var at = Now.AddHours(-1);
        var events = new[]
        {
            E("a", at, project: "small", output: 100_000),
            E("b", at, project: "big"),
            E("c", at, project: "big", model: "claude-sonnet-5-5"),
        };
        var r = ActivityReport.Build(events, Now, Zone, DayOfWeek.Sunday);
        Assert.Equal(["big", "small"], r.TodayProjects.Select(p => p.Project));
        Assert.Equal(30, r.TodayProjects[0].Cost, 6);
        Assert.Equal(["Opus 5.5", "Sonnet 5.5"], r.TodayModels.Select(m => m.Name));
    }

    [Fact]
    public void ASessionIsActiveForFifteenMinutesAndItsRunStartsAfterABreak()
    {
        var events = new[]
        {
            E("old", Now.AddHours(-5)),                // yesterday's run of the same session
            E("a", Now.AddMinutes(-50)),
            E("b", Now.AddMinutes(-25)),
            E("c", Now.AddMinutes(-2)),
            E("d", Now.AddMinutes(-40), session: "s2"),  // quiet for 40 minutes: not running
        };
        var active = Assert.Single(ActivityReport.ActiveSessions(events, Now));
        Assert.Equal("s1", active.Session);
        Assert.Equal(Now.AddMinutes(-50), active.Started);
    }

    [Fact]
    public void TheYearEndsTodayInWeeksFromTheFirstDay()
    {
        var r = ActivityReport.Build([E("a", Now.AddMinutes(-5))], Now, Zone, DayOfWeek.Monday);
        Assert.Equal(ActivityReport.YearWeeks * 7, r.Year.Length);
        // Wednesday is the third day of a Monday week: the last column has three days, then four empty ones.
        var last = r.Year[^7..];
        Assert.Equal(20, last[2]!.Value, 6);
        Assert.All(last[3..], v => Assert.Null(v));
    }

    [Fact]
    public void TipsAndTheWeekNeedActivity()
    {
        var empty = ActivityReport.Build([], Now, Zone, DayOfWeek.Sunday);
        Assert.Empty(empty.Tips);
        Assert.Null(empty.WeekStory);

        var r = ActivityReport.Build([E("a", Now.AddHours(-1)), E("b", Now.AddDays(-2), session: "s2", project: "web")], Now, Zone, DayOfWeek.Sunday);
        Assert.Contains(r.Tips, t => t.StartsWith("Opus wrote 100% of your output", StringComparison.Ordinal));
        Assert.StartsWith("2 sessions in 2 projects this week, all on Opus 5.5.", r.WeekStory);
    }

    [Fact]
    public void TodayCountsAnswersAndSessions()
    {
        var events = new[]
        {
            E("a", Now.AddHours(-1)),
            E("b", Now.AddHours(-2)),
            E("c", Now.AddHours(-3), session: "s2"),
            E("d", Now.AddDays(-1), session: "s3"),   // yesterday
        };
        var r = ActivityReport.Build(events, Now, Zone, DayOfWeek.Sunday);
        Assert.Equal((3, 2), (r.TodayAnswers, r.TodaySessions));
    }

    [Theory]
    [InlineData(new double[] { 1, 1, 0, 1, 1, 1 }, 3, 3, 5)]      // ends today
    [InlineData(new double[] { 1, 1, 1, 0, 1, 1, 0 }, 2, 3, 5)]   // today has nothing yet: the run to yesterday still counts
    [InlineData(new double[] { 1, 1, 0, 0 }, 0, 2, 2)]            // broken yesterday
    [InlineData(new double[] { 0, 0 }, 0, 0, 0)]
    public void StreaksCountDaysInARow(double[] days, int current, int longest, int active)
    {
        // Days still to come (null) follow today, as in the year chart.
        var year = days.Select(d => (double?)d).Concat([null, null]).ToArray();
        Assert.Equal(new DayStreak(current, longest, active), DayStreak.Of(year));
    }

    [Theory]
    [InlineData(860, "860")]
    [InlineData(2_100, "2.1K")]
    [InlineData(23_600_000, "23.6M")]
    public void TokenCounts(long n, string text) => Assert.Equal(text, ActivityReport.Tokens(n));
}

public class TimeToLimitTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 16, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public void HalfInTwoHoursReachesTheLimitInTwoMore()
    {
        // The 5-hour window started two hours ago and resets in three: 50 % so far runs out in two.
        var bucket = new TokenWidget.Core.Usage.UsageBucket(50, Now.AddHours(3));
        Assert.Equal(TimeSpan.FromHours(2), TokenWidget.Core.Usage.Pacing.TimeToLimit(bucket, TimeSpan.FromHours(5), Now));
    }

    [Fact]
    public void ASlowPaceResetsFirst() =>
        Assert.Null(TokenWidget.Core.Usage.Pacing.TimeToLimit(new(10, Now.AddHours(3)), TimeSpan.FromHours(5), Now));

    [Fact]
    public void AtTheLimitItIsNow() =>
        Assert.Equal(TimeSpan.Zero, TokenWidget.Core.Usage.Pacing.TimeToLimit(new(100, Now.AddHours(3)), TimeSpan.FromHours(5), Now));
}
