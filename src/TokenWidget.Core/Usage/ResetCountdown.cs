using System.Globalization;

namespace TokenWidget.Core.Usage;

/// The reset countdown shared by the dashboard, the tray and the widget (ResetCountdownFormatter.swift).
public static class ResetCountdown
{
    /// Session (5 h): "1h25", "25min", "now".
    public static string SessionRelative(DateTimeOffset? resetsAt, DateTimeOffset now)
    {
        if (resetsAt is not { } date) return "";
        var diff = date - now;
        if (diff <= TimeSpan.Zero) return "now";
        var h = (int)diff.TotalHours;
        var m = diff.Minutes;
        return h > 0 ? $"{h}h{m:00}" : $"{Math.Max(1, m)}min";
    }

    /// Weekly (7 d): "3d 14h", "14h 05", "25min", "now".
    public static string WeeklyRelative(DateTimeOffset? resetsAt, DateTimeOffset now)
    {
        if (resetsAt is not { } date) return "";
        var diff = date - now;
        if (diff <= TimeSpan.Zero) return "now";
        if (diff.Days > 0) return $"{diff.Days}d {diff.Hours}h";
        if (diff.Hours > 0) return $"{diff.Hours}h {diff.Minutes:00}";
        return $"{Math.Max(1, diff.Minutes)}min";
    }

    public static string Relative(DateTimeOffset? resetsAt, TimeSpan window, DateTimeOffset now) =>
        window <= Pacing.SessionWindow ? SessionRelative(resetsAt, now) : WeeklyRelative(resetsAt, now);

    /// "20:30" today, "Thu 19:00" within the week, "Apr 24 19:00" beyond. In local time.
    public static string Absolute(DateTimeOffset? resetsAt, DateTimeOffset now, CultureInfo? culture = null)
    {
        if (resetsAt is not { } date) return "";
        culture ??= CultureInfo.CurrentCulture;
        var local = date.ToLocalTime();
        var today = now.ToLocalTime();
        var time = local.ToString(culture.DateTimeFormat.ShortTimePattern, culture);
        if (local.Date == today.Date) return time;
        if ((local.Date - today.Date).TotalDays <= 6) return $"{local.ToString("ddd", culture)} {time}";
        return $"{local.ToString("MMM d", culture)} {time}";
    }

    /// The same after a verb: "at 20:30" today, "Thu 19:00" on another day.
    public static string At(DateTimeOffset? resetsAt, DateTimeOffset now, CultureInfo? culture = null)
    {
        var text = Absolute(resetsAt, now, culture);
        return text.Length > 0 && char.IsDigit(text[0]) ? $"at {text}" : text;
    }

    /// "Resets in 1h25 · 20:30".
    public static string Sentence(DateTimeOffset? resetsAt, TimeSpan window, DateTimeOffset now)
    {
        if (resetsAt is null) return "No reset scheduled";
        var relative = Relative(resetsAt, window, now);
        return relative == "now" ? "Resets now" : $"Resets in {relative} · {Absolute(resetsAt, now)}";
    }
}
