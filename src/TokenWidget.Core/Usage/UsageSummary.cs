namespace TokenWidget.Core.Usage;

public enum Severity { Normal, Warning, Critical }

/// Where a bar turns the warning color, then the critical one. 60 and 85, like TokenEater; people change them in Settings.
public readonly record struct UsageThresholds(int Warning, int Critical)
{
    public static readonly UsageThresholds Default = new(60, 85);

    /// Both between 1 and 100, the warning level below the critical one.
    public UsageThresholds Valid()
    {
        var critical = Math.Clamp(Critical, 2, 100);
        return new(Math.Clamp(Warning, 1, critical - 1), critical);
    }

    public Severity Of(double percent) =>
        percent >= Critical ? Usage.Severity.Critical : percent >= Warning ? Usage.Severity.Warning : Usage.Severity.Normal;
}

/// One usage window ready to show: "Session · 42 % · Resets in 1h25 · On track".
public sealed record UsageMetric(string Id, string Title, string Caption, UsageBucket Bucket, TimeSpan Window)
{
    public int Percent => (int)Math.Clamp(Math.Round(Bucket.Utilization), 0, 999);

    /// Bars and rings stop at 100 even when the API says 104.
    public double Fill => Math.Clamp(Bucket.Utilization, 0, 100);

    public Severity Severity(UsageThresholds thresholds) => thresholds.Of(Percent);

    public Severity Severity() => Severity(UsageThresholds.Default);

    public PacingResult? Pacing(DateTimeOffset now, double margin = 10) => Usage.Pacing.Calculate(Bucket, Window, now, margin);

    /// When it runs out, if that is before it resets and worth a warning (Pacing.RunsOut). Severity: the color it has on screen.
    public RunOut? RunOut(DateTimeOffset now, Severity severity) => Usage.Pacing.RunsOut(Bucket, Window, now, severity == Usage.Severity.Critical);

    public string ResetText(DateTimeOffset now) => ResetCountdown.Sentence(Bucket.ResetsAt, Window, now);

    public string ShortReset(DateTimeOffset now) => ResetCountdown.Relative(Bucket.ResetsAt, Window, now);

    /// The tray's word for it.
    public string ShortTitle => Id == "session" ? "Session" : "Week";

    /// When it runs out and when it resets in one line, for the tray and the widget: "Runs out around 3:40 PM,
    /// resets in 2h11", or only "Resets in 2h11". With a subject: "Session resets in 2h11". Empty without a reset time.
    public string Outlook(DateTimeOffset now, Severity severity, string? subject = null)
    {
        var resets = ShortReset(now) switch { "" => "", "now" => "resets now", var reset => $"resets in {reset}" };
        var line = RunOut(now, severity) is { } runOut ? $"runs out {runOut.When(now)}, {resets}" : resets;
        return line.Length == 0 ? "" : subject is null ? char.ToUpperInvariant(line[0]) + line[1..] : $"{subject} {line}";
    }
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
        var parts = Main.Select(m => $"{m.ShortTitle} {m.Percent}%").ToList();
        return parts.Count == 0 ? "No usage data" : string.Join(" · ", parts);
    }

    /// Windows cuts a tray tooltip after this many characters.
    public const int TrayTipLength = 127;

    /// The whole tray tooltip: whose numbers and the numbers, when the first limit resets, any limit that runs out
    /// before it does, how long a pause would take to help, and what is wrong.
    public string TrayTip(string who, DateTimeOffset now, Func<UsageMetric, Severity> severity, string? problem = null)
    {
        var lines = new List<string> { $"{who}: {TrayLine()}" };
        string? pause = null;
        foreach (var m in Main)
        {
            var runOut = m.RunOut(now, severity(m));
            pause ??= runOut?.PauseText(now);
            var line = m == Main[0] ? m.Outlook(now, severity(m), m.ShortTitle) : runOut is null ? "" : $"{m.ShortTitle} runs out {runOut.When(now)}";
            if (line.Length > 0) lines.Add(line);
        }
        if (pause is not null) lines.Add(pause);
        // What has no room is left out whole, from the end: the pause, then the week.
        while (lines.Count > 1 && lines.Sum(l => l.Length + 1) + (problem?.Length ?? -1) > TrayTipLength) lines.RemoveAt(lines.Count - 1);
        if (problem is not null) lines.Add(problem);
        return string.Join("\n", lines);
    }
}
