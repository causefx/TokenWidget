namespace TokenWidget.Core.Usage;

/// One usage window as the API reports it: a percentage of the limit used,
/// and when the window resets. A bucket only exists when the API sent a
/// utilization: a null one means "unknown", never 0 %.
public sealed record UsageBucket(double Utilization, DateTimeOffset? ResetsAt);

/// The paid-credits pool that covers usage past the plan limits.
/// Every number is optional: the API leaves them null until the pool is set up.
public sealed record ExtraUsage(
    bool IsEnabled,
    double? MonthlyLimit,
    double? UsedCredits,
    double? Utilization,
    string? Currency,
    string? DisabledReason)
{
    /// Whole-number percentage. Prefers the API's utilization, then used / limit, then 0.
    public int Percent
    {
        get
        {
            if (Utilization is { } u) return (int)u;
            var limit = MonthlyLimit ?? 0;
            return limit > 0 ? (int)((UsedCredits ?? 0) / limit * 100) : 0;
        }
    }

    /// On, but with no monthly limit: a percentage means nothing, the spend is uncapped.
    public bool IsUncapped => IsEnabled && (MonthlyLimit ?? 0) <= 0;

    /// Spent this month, in major units (the API sends minor units, like cents).
    public double SpentMajor => (UsedCredits ?? 0) / 100;
}

/// One row of "this week by surface" (Claude Code, Chats, Cowork...).
public sealed record BreakdownRow(string Key, string DisplayName, double Percent, double PercentOfLimit);

/// The decoded answer of GET /api/oauth/usage. Only the parts the app shows.
public sealed record UsageResponse
{
    public UsageBucket? FiveHour { get; init; }
    public UsageBucket? SevenDay { get; init; }
    public UsageBucket? SevenDaySonnet { get; init; }
    public UsageBucket? SevenDayOpus { get; init; }
    public UsageBucket? SevenDayFable { get; init; }
    public UsageBucket? SevenDayOauthApps { get; init; }
    public UsageBucket? SevenDayCowork { get; init; }
    public ExtraUsage? ExtraUsage { get; init; }
    public IReadOnlyList<BreakdownRow> WeeklyBreakdown { get; init; } = [];

    /// Claude Ultra has a weekly limit and no 5-hour window.
    public bool HasSessionWindow => FiveHour is not null;
}
