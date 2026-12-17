using Microsoft.UI.Xaml;
using Windows.UI;

namespace TokenWidget.UI;

/// One accent choice. Base is null for "Windows default", which follows the accent
/// the person picked in Windows Settings > Personalization > Colors.
public sealed record AccentChoice(string Id, string Name, Color? Base);

public sealed record AccentShades(Color Base, Color Light1, Color Light2, Color Light3, Color Dark1, Color Dark2, Color Dark3);

/// The accent and the app theme. Views never hold a color: they use theme resources
/// (AccentFillColorDefaultBrush, AccentTextFillColorPrimaryBrush, TextOnAccentFillColorPrimaryBrush),
/// which this file feeds.
public static class Theme
{
    public const string DefaultId = "system";

    public static readonly AccentChoice[] All =
    [
        new("system", "Windows default", null),
        new("blue", "Blue", Hex(0x0067C0)),
        new("purple", "Purple", Hex(0x8764B8)),
        new("pink", "Pink", Hex(0xBF0077)),
        new("red", "Red", Hex(0xC42B1C)),
        new("orange", "Orange", Hex(0xCA5010)),
        new("green", "Green", Hex(0x0F7B0F)),
        new("teal", "Teal", Hex(0x038387)),
        new("graphite", "Graphite", Hex(0x5D5A58)),
    ];

    public static readonly (string Id, string Name)[] Modes =
        [("system", "Use system setting"), ("light", "Light"), ("dark", "Dark")];

    /// "Custom": the color picked in Settings > Appearance (Prefs.AccentColor).
    public const string CustomId = "custom";

    /// The accent in use. APP_ACCENT=<id> or APP_ACCENT=#RRGGBB overrides it for snapshots.
    public static string CurrentId => Environment.GetEnvironmentVariable("APP_ACCENT") ?? Prefs.Current.Accent;

    /// The picked accent, or null before the person picked one.
    public static Color? Custom => UsageColors.Parse(Prefs.Current.AccentColor) is { } rgb ? UsageColors.ToColor(rgb) : null;

    /// The presets, then "Custom" once a color was picked.
    public static AccentChoice[] Choices => Custom is { } c ? [.. All, new(CustomId, "Custom", c)] : All;

    /// An accent's base color: a preset's, the picked one for "custom", a "#RRGGBB", or null for Windows'.
    public static Color? BaseOf(string id) =>
        id == CustomId ? Custom
        : UsageColors.Parse(id) is { } rgb ? UsageColors.ToColor(rgb)
        : All.FirstOrDefault(a => a.Id == id)?.Base;

    /// The seven shades WinUI derives every accent brush from: Light1-3, Dark1-3 are mixes toward white
    /// and black, pushed further where text would not read. Light mode fills with Dark1 under white text
    /// and writes accent text in Dark2 on light surfaces; dark mode fills with Light2 under black text and
    /// writes in Light3 on dark surfaces. Each of those four gets at least 4.5:1, so a picked yellow or
    /// navy still reads; the presets already have it and come out as plain mixes.
    public static AccentShades Shades(Color c)
    {
        var rgb = UsageColors.Rgb(c.R, c.G, c.B);
        Color Shade(uint target, double t, uint surface) =>
            UsageColors.ToColor(UsageColors.Readable(UsageColors.Mix(rgb, target, t), surface, UsageColors.TextContrast));
        return new(c,
            UsageColors.ToColor(UsageColors.Mix(rgb, 0xFFFFFF, 0.25)),
            Shade(0xFFFFFF, 0.5, 0x000000),
            Shade(0xFFFFFF, 0.7, WindowDark),
            Shade(0x000000, 0.15, 0xFFFFFF),
            Shade(0x000000, 0.35, WindowLight),
            UsageColors.ToColor(UsageColors.Mix(rgb, 0x000000, 0.55)));
    }

    /// The window's surfaces under Mica, opaque approximations: where accent text sits.
    public const uint WindowLight = 0xF3F3F3, WindowDark = 0x202020;

    private static readonly string[] Keys = ["SystemAccentColor", "SystemAccentColorLight1", "SystemAccentColorLight2", "SystemAccentColorLight3",
                                             "SystemAccentColorDark1", "SystemAccentColorDark2", "SystemAccentColorDark3"];

    /// Overrides the seven SystemAccentColor shades (Shades). Call before the first window, or follow with Reapply.
    public static void ApplyAccent(string id)
    {
        var resources = Application.Current.Resources;
        if (BaseOf(id) is not Color c)
        {
            // Remove throws on a key that is not there, and an exception this early kills the app.
            foreach (var key in Keys) if (resources.ContainsKey(key)) resources.Remove(key);
            return;
        }
        var shades = Shades(c);
        Color[] values = [shades.Base, shades.Light1, shades.Light2, shades.Light3, shades.Dark1, shades.Dark2, shades.Dark3];
        for (var i = 0; i < Keys.Length; i++) resources[Keys[i]] = values[i];
    }

    public static ElementTheme Element(string mode) => mode switch
    {
        "light" => ElementTheme.Light,
        "dark" => ElementTheme.Dark,
        _ => ElementTheme.Default,
    };

    /// Theme resources resolve when an element loads. Flipping the theme makes every
    /// element resolve them again, so a new accent shows at once.
    public static void Reapply(FrameworkElement root)
    {
        var wanted = root.RequestedTheme;
        root.RequestedTheme = root.ActualTheme == ElementTheme.Dark ? ElementTheme.Light : ElementTheme.Dark;
        root.RequestedTheme = wanted;
    }

    private static Color Hex(uint rgb) => Color.FromArgb(255, (byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb);
}
