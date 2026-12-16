namespace TokenWidget.Core.Usage;

public enum PacingZone { Chill, OnTrack, Warning, Hot }

/// How usage compares with a steady pace through the window (PacingCalculator.swift).
/// Delta is used minus expected, in percentage points.
public sealed record PacingResult(double Delta, double ExpectedUsage, double ActualUsage, PacingZone Zone, DateTimeOffset ResetsAt, DateTimeOffset? CoolingAt)
{
    public string Label => Zone switch
    {
        PacingZone.Chill => "Chill",
        PacingZone.OnTrack => "On track",
        PacingZone.Warning => "Warning",
        _ => "Hot",
    };

    /// "+12 pts ahead of pace" / "8 pts under pace" / "on pace".
    public string DeltaText
    {
        get
        {
            var d = (int)Math.Round(Delta);
            return d switch
            {
                > 0 => $"{d} pts ahead of pace",
                < 0 => $"{-d} pts under pace",
                _ => "on pace",
            };
        }
    }
}

public static class Pacing
{
    public static readonly TimeSpan SessionWindow = TimeSpan.FromHours(5);
    public static readonly TimeSpan WeekWindow = TimeSpan.FromDays(7);

    /// The 4 zones: chill (more than margin under), on track (within the margin),
    /// warning (margin to 2x margin over), hot (more than 2x margin over).
    public static PacingResult? Calculate(UsageBucket? bucket, TimeSpan window, DateTimeOffset now, double margin = 10)
    {
        if (bucket?.ResetsAt is not { } resetsAt || window <= TimeSpan.Zero) return null;
        var start = resetsAt - window;
        var elapsed = Math.Clamp((now - start) / window, 0, 1);
        var expected = elapsed * 100;
        var delta = bucket.Utilization - expected;
        var zone = delta < -margin ? PacingZone.Chill
            : delta <= margin ? PacingZone.OnTrack
            : delta <= margin * 2 ? PacingZone.Warning
            : PacingZone.Hot;
        // When the steady-pace line catches up with today's usage, if you stopped now.
        DateTimeOffset? cooling = delta > 0 ? Min(now + window * (delta / 100), resetsAt) : null;
        return new PacingResult(delta, expected, bucket.Utilization, zone, resetsAt, cooling);
    }

    /// How long until the limit at the pace of the window so far, or null when it resets first
    /// (or when too little of the window has passed to tell: under 5 minutes, or no use yet).
    public static TimeSpan? TimeToLimit(UsageBucket? bucket, TimeSpan window, DateTimeOffset now)
    {
        if (bucket?.ResetsAt is not { } resetsAt || bucket.Utilization <= 0) return null;
        if (bucket.Utilization >= 100) return TimeSpan.Zero;
        var elapsed = now - (resetsAt - window);
        if (elapsed < TimeSpan.FromMinutes(5)) return null;
        var left = elapsed * ((100 - bucket.Utilization) / bucket.Utilization);
        return now + left < resetsAt ? left : null;
    }

    private static DateTimeOffset Min(DateTimeOffset a, DateTimeOffset b) => a < b ? a : b;
}
