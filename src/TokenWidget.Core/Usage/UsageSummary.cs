namespace TokenWidget.Core.Usage;

public enum Severity { Normal, Warning, Critical }

/// One usage window ready to show: "Session · 42 % · Resets in 1h25 · On track".
public sealed record UsageMetric(string Id, string Title, string Caption, UsageBucket Bucket, TimeSpan Window)
{
    public int Percent => (int)Math.Clamp(Math.Round(Bucket.Utilization), 0, 999);

    /// Bars and rings stop at 100 even when the API says 104.
    public double Fill => Math.Clamp(Bucket.Utilization, 0, 100);

    public Severity Severity(int warning = 60, int critical = 85) =>
        Percent >= critical ? Usage.Severity.Critical : Percent >= warning ? Usage.Severity.Warning : Usage.Severity.Normal;

    public PacingResult? Pacing(DateTimeOffset now, double margin = 10) => Usage.Pacing.Calculate(Bucket, Window, now, margin);

    public string ResetText(DateTimeOffset now) => ResetCountdown.Sentence(Bucket.ResetsAt, Window, now);

    public string ShortReset(DateTimeOffset now) => ResetCountdown.Relative(Bucket.ResetsAt, Window, now);
}

/// The usage answer arranged for the screens: the main windows first, then per-model weekly limits.
public sealed record UsageSummary(IReadOnlyList<UsageMetric> Main, IReadOnlyList<UsageMetric> Models, ExtraUsage? Extra, IReadOnlyList<BreakdownRow> Breakdown)
{
    public static UsageSummary From(UsageResponse usage)
    {
        var main = new List<UsageMetric>();
        if (usage.FiveHour is { } s) main.Add(new("session", "Session", "5-hour window", s, Pacing.SessionWindow));
        if (usage.SevenDay is { } w) main.Add(new("weekly", "Weekly", "All models, 7 days", w, Pacing.WeekWindow));

        var models = new List<UsageMetric>();
        void Model(string id, string title, UsageBucket? bucket)
        {
            if (bucket is not null) models.Add(new(id, title, "Weekly limit", bucket, Pacing.WeekWindow));
        }
        Model("sonnet", "Sonnet", usage.SevenDaySonnet);
        Model("opus", "Opus", usage.SevenDayOpus);
        Model("fable", "Fable", usage.SevenDayFable);
        Model("cowork", "Cowork", usage.SevenDayCowork);
        Model("oauth-apps", "Connected apps", usage.SevenDayOauthApps);

        return new UsageSummary(main, models, usage.ExtraUsage, usage.WeeklyBreakdown);
    }

    public UsageMetric? Session => Main.FirstOrDefault(m => m.Id == "session");
    public UsageMetric? Weekly => Main.FirstOrDefault(m => m.Id == "weekly");

    /// What the tray tooltip says: "Session 42% · Week 18%".
    public string TrayLine()
    {
        var parts = Main.Select(m => $"{(m.Id == "session" ? "Session" : "Week")} {m.Percent}%").ToList();
        return parts.Count == 0 ? "No usage data" : string.Join(" · ", parts);
    }
}
