namespace TokenWidget.Core.Usage;

/// The taskbar label's "take turns": each account's numbers (and Clawd) hold for the interval, then
/// slide out as the next account's slide in. Pure timing, so the label's thread only asks where it is.
public static class LabelTurns
{
    /// How long one slide takes.
    public static readonly TimeSpan Slide = TimeSpan.FromMilliseconds(320);

    /// The intervals Settings offers, in seconds; 10 is the default.
    public static readonly int[] Choices = [5, 10, 30, 60];
    public const int DefaultSeconds = 10;

    /// Where the turns are after elapsed (paused time not counted): the account shown, the one coming
    /// in, and how far the slide has come (0 while one holds). With animate off a turn swaps at once.
    /// Fewer than two accounts never turn.
    public static (int Index, int Next, double Progress) At(TimeSpan elapsed, TimeSpan every, int count, bool animate)
    {
        if (count < 2 || every <= TimeSpan.Zero) return (0, 0, 0);
        var slide = animate ? Slide : TimeSpan.Zero;
        var period = every + slide;
        var turn = (long)(Math.Max(0, elapsed.Ticks) / period.Ticks);
        var into = TimeSpan.FromTicks(Math.Max(0, elapsed.Ticks) - turn * period.Ticks);
        var index = (int)(turn % count);
        if (into < every) return (index, index, 0);
        var next = (index + 1) % count;
        return (index, next, Ease((into - every) / slide));
    }

    /// Time until the picture changes: the rest of a hold, or one frame while sliding.
    public static TimeSpan Wait(TimeSpan elapsed, TimeSpan every, int count, bool animate, TimeSpan frame)
    {
        if (count < 2 || every <= TimeSpan.Zero) return TimeSpan.MaxValue;
        var slide = animate ? Slide : TimeSpan.Zero;
        var period = every + slide;
        var into = TimeSpan.FromTicks(Math.Max(0, elapsed.Ticks) % period.Ticks);
        return into < every ? every - into : frame;
    }

    /// Slow at both ends, so the numbers neither jump off nor land with a bump.
    public static double Ease(double t)
    {
        t = Math.Clamp(t, 0, 1);
        return t < 0.5 ? 4 * t * t * t : 1 - Math.Pow(-2 * t + 2, 3) / 2;
    }
}
