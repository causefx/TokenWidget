using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using TokenWidget.Core.Usage;
using Windows.UI;
using Windows.UI.ViewManagement;

namespace TokenWidget.UI;

/// Three colors for usage, from low to high (0xRRGGBB). Dark is for dark surfaces; Light, when set,
/// replaces it on light ones. Without Light, the dark colors are darkened until they stand out on white.
public sealed record UsageColorSet(uint Normal, uint Warning, uint Critical)
{
    public uint this[Severity severity] => severity switch
    {
        Severity.Critical => Critical,
        Severity.Warning => Warning,
        _ => Normal,
    };
}

/// One choice in Settings > Usage colors. Dark is null for "Windows": the accent, then Windows'
/// caution and critical colors, from theme brushes, so high contrast and accent changes follow.
public sealed record UsageColorPreset(string Id, string Name, UsageColorSet? Dark, UsageColorSet? Light = null);

/// The colors of rings, bars, tray icons, the taskbar label, and the widget's bars, and the levels
/// where they change. XAML reads UsageNormalBrush, UsageWarningBrush, UsageCriticalBrush, and the Usage*TrackBrush keys (App.xaml);
/// Apply swaps them for a preset. Code that draws pixels asks Resolve for a color on a surface.
public static class UsageColors
{
    public const string WindowsId = "windows", CustomId = "custom";

    public static readonly UsageColorPreset[] Presets =
    [
        new(WindowsId, "Windows", null),
        // TokenEater's four themes.
        new("tokeneater", "TokenEater", new(0x22C55E, 0xF97316, 0xEF4444)),
        new("neon", "Neon", new(0x00FF87, 0xFFD000, 0xFF006E)),
        new("pastel", "Pastel", new(0x86EFAC, 0xFDE68A, 0xFCA5A5)),
        // Brighter is worse on a dark surface and darker is worse on a light one.
        new("monochrome", "Monochrome", new(0x8E8E93, 0xC7C7CC, 0xFFFFFF), new(0x8E8E93, 0x5C5C61, 0x1C1C1E)),
    ];

    /// The surfaces the colors sit on, opaque approximations: app cards, the taskbar, the Widgets board.
    public const uint CardLight = 0xFBFBFB, CardDark = 0x2D2D2D;
    public const uint TaskbarLight = 0xEEEEEE, TaskbarDark = 0x1C1C1C;
    public const uint BoardLight = 0xF3F3F3, BoardDark = 0x2B2B2B;

    /// Bars and rings are graphics: 3:1 against what they sit on (WCAG 1.4.11). Text needs 4.5:1.
    public const double GraphicContrast = 3, TextContrast = 4.5;

    /// The preset in use. APP_COLORS=<id> overrides it for snapshots, like APP_ACCENT.
    public static UsageColorPreset Current
    {
        get
        {
            var id = Environment.GetEnvironmentVariable("APP_COLORS") ?? Prefs.Current.UsageColors;
            if (id == CustomId && Custom is { } custom) return new(CustomId, "Custom", custom);
            return Presets.FirstOrDefault(p => p.Id == id) ?? Presets[0];
        }
    }

    public static bool IsWindows => Current.Dark is null;

    /// The colors the person picked, or null before they picked any.
    public static UsageColorSet? Custom =>
        Prefs.Current.CustomColors is [var n, var w, var c] && Parse(n) is { } normal && Parse(w) is { } warning && Parse(c) is { } critical
            ? new(normal, warning, critical) : null;

    /// The empty part of rings and bars the person picked (0xRRGGBB), or null for Windows' gray.
    /// One color on every surface: it is the person's choice, so no contrast shading.
    /// APP_TRACK=#RRGGBB overrides it for snapshots, like APP_COLORS.
    public static uint? Track => Parse(Environment.GetEnvironmentVariable("APP_TRACK") ?? Prefs.Current.TrackColor);

    /// The track as it shows on a surface, opaque: the picked color, or Windows' translucent gray
    /// (ControlStrongFillColorDisabled) over it. What the picker starts from.
    public static uint TrackOn(uint surface) =>
        Track ?? (Luminance(surface) < 0.5 ? Mix(surface, 0xFFFFFF, 0x3F / 255.0) : Mix(surface, 0x000000, 0x51 / 255.0));

    /// The Activity charts' bars and days (0xRRGGBB), or null for the normal usage color. Shaded to 3:1 on
    /// each theme like the custom usage colors. APP_ACTIVITY_COLOR=#RRGGBB overrides it for snapshots.
    public static uint? Activity => Parse(Environment.GetEnvironmentVariable("APP_ACTIVITY_COLOR") ?? Prefs.Current.ActivityColor);

    /// Behind the Activity charts' bars and their empty days (0xRRGGBB), or null for Windows' gray.
    /// The person's choice, so no shading, like Track. APP_ACTIVITY_TRACK=#RRGGBB overrides it.
    public static uint? ActivityTrack => Parse(Environment.GetEnvironmentVariable("APP_ACTIVITY_TRACK") ?? Prefs.Current.ActivityTrackColor);

    /// The Activity bars as they show on a surface: the picked color shaded, or the normal usage color.
    public static uint ActivityOn(uint surface) =>
        Activity is { } picked ? Readable(picked, surface, GraphicContrast) : Resolve(Current, Severity.Normal, surface);

    /// Behind the Activity bars as it shows on a surface: the picked color, or Windows' translucent
    /// gray (SubtleFillColorSecondary) over it. What the picker starts from.
    public static uint ActivityTrackOn(uint surface) =>
        ActivityTrack ?? (Luminance(surface) < 0.5 ? Mix(surface, 0xFFFFFF, 0x0F / 255.0) : Mix(surface, 0x000000, 0x09 / 255.0));

    public static UsageThresholds Thresholds => new UsageThresholds(Prefs.Current.WarningPercent, Prefs.Current.CriticalPercent).Valid();

    public static Severity Of(double percent) => Thresholds.Of(percent);

    public static Severity Of(UsageMetric metric) => metric.Severity(Thresholds);

    /// A preset's color for this severity on a surface (0xRRGGBB), at least `contrast` against it.
    /// Windows: the accent shade, then Windows' caution and critical colors for that theme.
    public static uint Resolve(UsageColorPreset preset, Severity severity, uint surface, double contrast = GraphicContrast)
    {
        var dark = Luminance(surface) < 0.5;
        if (preset.Dark is null) return WindowsColor(severity, dark);
        var set = dark ? preset.Dark : preset.Light ?? preset.Dark;
        return Readable(set[severity], surface, contrast);
    }

    /// Windows' own colors: AccentFillColorDefault (Light2 on dark, Dark1 on light), SystemFillColorCaution, SystemFillColorCritical.
    public static uint WindowsColor(Severity severity, bool dark) => severity switch
    {
        Severity.Critical => dark ? 0xFF99A4u : 0xC42B1Cu,
        Severity.Warning => dark ? 0xFCE100u : 0x9D5D00u,
        _ => AccentShade(dark),
    };

    /// The app's accent in the shade Windows fills with on that surface (Theme.ApplyAccent's shades).
    public static uint AccentShade(bool dark)
    {
        if (Theme.BaseOf(Theme.CurrentId) is not { } c)
        {
            var w = new UISettings().GetColorValue(dark ? UIColorType.AccentLight2 : UIColorType.AccentDark1);
            return Rgb(w.R, w.G, w.B);
        }
        var shade = dark ? Theme.Shades(c).Light2 : Theme.Shades(c).Dark1;
        return Rgb(shade.R, shade.G, shade.B);
    }

    /// The color moved toward black (on a light surface) or white (on a dark one) until it has
    /// the contrast asked for. A color that already stands out is returned as it is.
    public static uint Readable(uint color, uint surface, double contrast)
    {
        var target = Luminance(surface) < 0.5 ? 0xFFFFFFu : 0x000000u;
        for (var t = 0.0; t <= 1.0; t += 0.05)
        {
            var c = Mix(color, target, t);
            if (Contrast(c, surface) >= contrast) return c;
        }
        return target;
    }

    public static double Contrast(uint a, uint b)
    {
        var (la, lb) = (Luminance(a), Luminance(b));
        return (Math.Max(la, lb) + 0.05) / (Math.Min(la, lb) + 0.05);
    }

    /// Relative luminance (WCAG) of 0xRRGGBB.
    public static double Luminance(uint rgb)
    {
        static double Channel(uint v)
        {
            var s = v / 255.0;
            return s <= 0.03928 ? s / 12.92 : Math.Pow((s + 0.055) / 1.055, 2.4);
        }
        return 0.2126 * Channel((rgb >> 16) & 0xFF) + 0.7152 * Channel((rgb >> 8) & 0xFF) + 0.0722 * Channel(rgb & 0xFF);
    }

    public static uint Mix(uint a, uint b, double t)
    {
        uint Channel(int shift)
        {
            var x = (a >> shift) & 0xFF;
            var y = (b >> shift) & 0xFF;
            return (uint)Math.Round(x + ((double)y - x) * t) << shift;
        }
        return Channel(16) | Channel(8) | Channel(0);
    }

    public static uint Rgb(byte r, byte g, byte b) => ((uint)r << 16) | ((uint)g << 8) | b;

    public static Color ToColor(uint rgb) => Color.FromArgb(255, (byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb);

    public static string Hex(uint rgb) => $"#{rgb & 0xFFFFFF:X6}";

    public static uint? Parse(string? hex) =>
        hex is { Length: 7 } && hex[0] == '#' && uint.TryParse(hex.AsSpan(1), System.Globalization.NumberStyles.HexNumber, null, out var v) ? v : null;

    private static readonly string[] Keys = ["UsageNormalBrush", "UsageWarningBrush", "UsageCriticalBrush"];
    private static readonly string[] TrackKeys = ["UsageTrackBrush", "UsageBarTrackBrush"];
    private static readonly string[] ActivityTrackKeys = ["ActivityTrackBrush", "ActivityCellTrackBrush"];
    public const string ActivityBarKey = "ActivityBarBrush";
    private static readonly Dictionary<(string Theme, string Key), object> Originals = [];

    /// Points the app's usage brushes at the preset: Windows' theme brushes for "Windows", the
    /// preset's colors (shaded per theme) otherwise. High contrast keeps the system colors always.
    /// The track brushes take the picked color, or go back to Windows' gray; Activity's take their own.
    /// Call before the first window, or follow with Theme.Reapply.
    public static void Apply()
    {
        var themes = Application.Current.Resources.ThemeDictionaries;
        var preset = Current;
        var track = Track;
        var activityTrack = ActivityTrack;
        var activity = Activity;
        foreach (var (theme, surface) in new[] { ("Light", CardLight), ("Dark", CardDark) })
        {
            if (!themes.TryGetValue(theme, out var found) || found is not ResourceDictionary dict) continue;
            for (var i = 0; i < Keys.Length; i++)
            {
                if (!Originals.ContainsKey((theme, Keys[i])) && dict.TryGetValue(Keys[i], out var original)) Originals[(theme, Keys[i])] = original;
                if (preset.Dark is null)
                {
                    if (Originals.TryGetValue((theme, Keys[i]), out var back)) dict[Keys[i]] = back;
                }
                else dict[Keys[i]] = new SolidColorBrush(ToColor(Resolve(preset, (Severity)i, surface)));
            }
            Swap(theme, dict, TrackKeys, track);
            Swap(theme, dict, ActivityTrackKeys, activityTrack);
            // Activity's bars: the picked color, or the very brush the normal usage color is now.
            dict[ActivityBarKey] = activity is { } bars ? new SolidColorBrush(ToColor(Readable(bars, surface, GraphicContrast))) : dict[Keys[0]];
        }
    }

    /// Points these keys at one picked color, or back at the brushes App.xaml gave them.
    private static void Swap(string theme, ResourceDictionary dict, string[] keys, uint? picked)
    {
        foreach (var key in keys)
        {
            if (!Originals.ContainsKey((theme, key)) && dict.TryGetValue(key, out var original)) Originals[(theme, key)] = original;
            if (picked is { } color) dict[key] = new SolidColorBrush(ToColor(color));
            else if (Originals.TryGetValue((theme, key), out var back)) dict[key] = back;
        }
    }
}
