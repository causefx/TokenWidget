using System.Globalization;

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

/// A limit that runs out before it resets: when, at the pace of the window so far, and when a steady pace
/// catches up with it if you pause now. Both rounded, since a forecast is no more exact than that: to
/// 5 minutes, or to the hour when more than 5 hours off. In the texts a time never breaks across lines.
public sealed record RunOut(DateTimeOffset At, DateTimeOffset BackOnPaceAt)
{
    /// "Runs out around 3:40 PM", or "Runs out around Thu 2:00 PM" on another day.
    public string Text(DateTimeOffset now, CultureInfo? culture = null) => $"Runs out {When(now, culture)}";

    /// "around 3:40 PM".
    public string When(DateTimeOffset now, CultureInfo? culture = null) => $"around {Unbroken(ResetCountdown.Absolute(At, now, culture))}";

    /// "Back on pace at 2:10 PM if you pause".
    public string PauseText(DateTimeOffset now, CultureInfo? culture = null) => $"Back on pace {Unbroken(ResetCountdown.At(BackOnPaceAt, now, culture))} if you pause";

    private static string Unbroken(string time) => time.Replace(' ', '\u00A0');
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

    /// When the limit runs out before it resets, or null while there is nothing to warn of. A few percent early in
    /// a window say little about the rest of it, and most such forecasts never come true. So only once usage is
    /// further ahead of pace than "On track" allows, or when the limit is nearly used up (critical): the end of a
    /// window leaves no room to be that far ahead. Running out just before the reset is no news either.
    public static RunOut? RunsOut(UsageBucket? bucket, TimeSpan window, DateTimeOffset now, bool critical)
    {
        if (Calculate(bucket, window, now) is not { CoolingAt: { } backOnPace } pace) return null;
        if (pace.Zone is not (PacingZone.Warning or PacingZone.Hot) && !critical) return null;
        if (TimeToLimit(bucket, window, now) is not { } left || left <= TimeSpan.Zero) return null;
        var at = now + left;
        return pace.ResetsAt - at < window * 0.02 ? null : new RunOut(Rounded(at, now), Rounded(backOnPace, now));
    }

    /// On the clock people read, so in local time, and never a time that has passed.
    private static DateTimeOffset Rounded(DateTimeOffset at, DateTimeOffset now)
    {
        var step = at - now < SessionWindow ? TimeSpan.FromMinutes(5) : TimeSpan.FromHours(1);
        var local = at.ToLocalTime();
        var rounded = new DateTimeOffset((local.Ticks + step.Ticks / 2) / step.Ticks * step.Ticks, local.Offset);
        return rounded > now ? rounded : rounded + step;
    }

    private static DateTimeOffset Min(DateTimeOffset a, DateTimeOffset b) => a < b ? a : b;
}
