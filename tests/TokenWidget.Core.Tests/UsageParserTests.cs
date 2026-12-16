using TokenWidget.Core.Usage;
using Xunit;

/// Decoding cases ported from TokenEater's ModelScopedLimitTests, FableTests and UltraPlanTests.
public class UsageParserTests
{
    [Fact]
    public void ReadsTheRealResponseShape()
    {
        // Trimmed from a real Pro-plan answer (December 2026): dozens of unknown null keys,
        // a limits array that mirrors the flat keys, and extra keys inside each bucket.
        var usage = UsageParser.Parse("""
        {"five_hour":{"utilization":15.0,"utilization_precise":14.3,"resets_at":"2026-12-16T04:50:00.177531+00:00","limit_dollars":null},
         "seven_day":{"utilization":13.0,"resets_at":"2026-12-17T16:00:00.177548+00:00"},
         "seven_day_oauth_apps":null,"seven_day_opus":null,"seven_day_sonnet":null,"tangelo":null,
         "extra_usage":{"is_enabled":false,"monthly_limit":null,"used_credits":0.0,"utilization":null,"currency":"USD","disabled_reason":"out_of_credits"},
         "limits":[{"kind":"session","group":"session","percent":15,"resets_at":"2026-12-16T04:50:00.177531+00:00","scope":null},
                   {"kind":"weekly_all","group":"weekly","percent":13,"resets_at":"2026-12-17T16:00:00.177548+00:00","scope":null}],
         "seven_day_breakdown":{"rows":[{"key":"claude_code","display_name":"Claude Code","percent":68,"percent_of_limit":9},
                                        {"key":"chat","display_name":"Chats","percent":32,"percent_of_limit":4}]}}
        """);
        Assert.Equal(15, usage.FiveHour!.Utilization);
        Assert.Equal(new DateTimeOffset(2026, 12, 16, 4, 50, 0, 177, TimeSpan.Zero), usage.FiveHour.ResetsAt!.Value, TimeSpan.FromMilliseconds(1));
        Assert.Equal(13, usage.SevenDay!.Utilization);
        Assert.Null(usage.SevenDaySonnet);
        Assert.Null(usage.SevenDayOpus);
        Assert.False(usage.ExtraUsage!.IsEnabled);
        Assert.Equal("out_of_credits", usage.ExtraUsage.DisabledReason);
        Assert.Equal(["Claude Code", "Chats"], usage.WeeklyBreakdown.Select(r => r.DisplayName));
    }

    [Fact]
    public void AbsentSonnetAndOpusStayAbsentWhileFableComesFromLimits()
    {
        var usage = UsageParser.Parse("""
        { "five_hour": { "utilization": 12, "resets_at": null },
          "seven_day": { "utilization": 30, "resets_at": null },
          "seven_day_sonnet": null, "seven_day_opus": null,
          "limits": [ { "kind": "weekly_scoped", "group": "weekly", "percent": 23, "resets_at": null,
                        "scope": { "model": { "display_name": "Fable" } }, "is_active": true } ] }
        """);
        Assert.Null(usage.SevenDaySonnet);
        Assert.Null(usage.SevenDayOpus);
        Assert.Equal(23, usage.SevenDayFable!.Utilization);
    }

    [Fact]
    public void FlatSonnetUtilizationIsASonnetLimit() =>
        Assert.Equal(41, UsageParser.Parse("""{ "seven_day_sonnet": { "utilization": 41, "resets_at": null } }""").SevenDaySonnet!.Utilization);

    [Fact]
    public void WeeklyScopedEntriesMatchByModelNameIgnoringCase()
    {
        var usage = UsageParser.Parse("""
        { "seven_day_sonnet": null,
          "limits": [
            { "kind": "weekly_scoped", "percent": 18, "scope": { "model": { "display_name": "sonnet" } } },
            { "kind": "weekly_scoped", "percent": 7, "scope": { "model": { "display_name": "Opus" } } } ] }
        """);
        Assert.Equal(18, usage.SevenDaySonnet!.Utilization);
        Assert.Equal(7, usage.SevenDayOpus!.Utilization);
    }

    [Fact]
    public void FlatKeyWithUtilizationWinsWholeIncludingANullReset()
    {
        // A null reset on the flat key means no window is open; borrowing the limits date would invent a countdown.
        var usage = UsageParser.Parse("""
        { "five_hour": { "utilization": 50, "resets_at": null },
          "limits": [ { "kind": "session", "percent": 99, "resets_at": "2026-12-16T04:50:00Z", "scope": null } ] }
        """);
        Assert.Equal(50, usage.FiveHour!.Utilization);
        Assert.Null(usage.FiveHour.ResetsAt);
    }

    [Fact]
    public void LimitsEntryFillsANullUtilizationAndKeepsTheFlatReset()
    {
        var usage = UsageParser.Parse("""
        { "seven_day": { "utilization": null, "resets_at": "2026-12-17T16:00:00Z" },
          "limits": [ { "kind": "weekly_all", "percent": 13, "scope": null } ] }
        """);
        Assert.Equal(13, usage.SevenDay!.Utilization);
        Assert.Equal(new DateTimeOffset(2026, 12, 17, 16, 0, 0, TimeSpan.Zero), usage.SevenDay.ResetsAt);
    }

    [Fact]
    public void AScopedSessionEntryIsNeverTheAccountWidePool()
    {
        var usage = UsageParser.Parse("""
        { "limits": [ { "kind": "session", "percent": 80, "scope": { "surface": "chat" } },
                      { "kind": "weekly_all", "percent": 40, "scope": "weird" } ] }
        """);
        Assert.Null(usage.FiveHour);
        Assert.Null(usage.SevenDay);
    }

    [Fact]
    public void NullUtilizationIsUnknownNotZero()
    {
        var usage = UsageParser.Parse("""{ "five_hour": { "utilization": null, "resets_at": null } }""");
        Assert.Null(usage.FiveHour);
    }

    [Fact]
    public void UltraHasAWeekAndNoSessionWindow()
    {
        var usage = UsageParser.Parse("""{ "five_hour": null, "seven_day": { "utilization": 33, "resets_at": "2026-12-20T00:00:00Z" } }""");
        Assert.False(usage.HasSessionWindow);
        var summary = UsageSummary.From(usage);
        Assert.Equal("weekly", Assert.Single(summary.Main).Id);
        Assert.Equal("Week 33%", summary.TrayLine());
    }

    [Theory]
    [InlineData("1797368400", 1797368400)]          // seconds
    [InlineData("1797368400000", 1797368400)]       // milliseconds
    public void EpochResetsAreNormalized(string raw, long expectedSeconds)
    {
        var usage = UsageParser.Parse($$"""{ "five_hour": { "utilization": 1, "resets_at": {{raw}} } }""");
        Assert.Equal(expectedSeconds, usage.FiveHour!.ResetsAt!.Value.ToUnixTimeSeconds());
    }

    [Fact]
    public void ABrokenBucketDropsOnlyItself()
    {
        var usage = UsageParser.Parse("""
        { "five_hour": "oops", "seven_day": { "utilization": "high" }, "seven_day_opus": { "utilization": 9 },
          "limits": [ 42, null, { "kind": "weekly_scoped", "percent": "x", "scope": { "model": { "display_name": "Fable" } } } ] }
        """);
        Assert.Null(usage.FiveHour);
        Assert.Null(usage.SevenDay);
        Assert.Null(usage.SevenDayFable);
        Assert.Equal(9, usage.SevenDayOpus!.Utilization);
    }

    [Fact]
    public void NotAnObjectThrows() => Assert.ThrowsAny<System.Text.Json.JsonException>(() => UsageParser.Parse("[1,2]"));
}

public class ExtraUsageTests
{
    [Fact]
    public void PercentPrefersTheApiValue() => Assert.Equal(67, new ExtraUsage(true, 40000, 27000, 67.5, "USD", null).Percent);

    [Fact]
    public void PercentFallsBackToUsedOverLimit() => Assert.Equal(50, new ExtraUsage(true, 40000, 20000, null, "USD", null).Percent);

    [Fact]
    public void NoLimitMeansUncapped()
    {
        var pool = new ExtraUsage(true, null, 2049, null, "USD", null);
        Assert.True(pool.IsUncapped);
        Assert.Equal(0, pool.Percent);
        Assert.Equal(20.49, pool.SpentMajor, 2);
    }
}
