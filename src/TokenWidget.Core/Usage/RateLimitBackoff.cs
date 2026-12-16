namespace TokenWidget.Core.Usage;

/// What to do after a 429 (RateLimitBackoff.swift). The usage endpoint rarely sends a useful
/// Retry-After, so a missing hint falls back to a capped ladder: 30 min, 1 h, 2 h, 4 h, then 6 h.
public static class RateLimitBackoff
{
    public static readonly TimeSpan[] Ladder =
    [
        TimeSpan.FromMinutes(30),
        TimeSpan.FromHours(1),
        TimeSpan.FromHours(2),
        TimeSpan.FromHours(4),
        TimeSpan.FromHours(6),
    ];

    /// A real positive Retry-After is honoured as is and leaves the count alone.
    public static (DateTimeOffset RetryAt, int ConsecutiveRateLimits) Next(int consecutiveRateLimits, TimeSpan? serverRetryAfter, DateTimeOffset now)
    {
        if (serverRetryAfter is { } r && r > TimeSpan.Zero) return (now + r, consecutiveRateLimits);
        var bumped = consecutiveRateLimits + 1;
        return (now + Ladder[Math.Min(bumped - 1, Ladder.Length - 1)], bumped);
    }
}
