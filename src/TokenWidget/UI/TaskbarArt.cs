using Microsoft.Win32;
using TokenWidget.Core.Usage;

namespace TokenWidget.UI;

/// The colors of the taskbar, not of the app: Windows can pair a dark taskbar with light apps.
/// Text colors are Windows' own for that surface (0xAARRGGBB). The usage colors come from
/// Settings > Usage colors, shaded for the taskbar. Built on the UI thread, then handed as an
/// immutable value to whoever draws.
internal sealed record TaskbarPalette(bool Dark, uint Accent, uint Caution, uint Critical, uint CautionText, uint CriticalText)
{
    /// The "Windows" colors: the accent, then Windows' caution and critical text colors, which also fill.
    public TaskbarPalette(bool dark, uint accent)
        : this(dark, accent, Opaque(UsageColors.WindowsColor(Severity.Warning, dark)), Opaque(UsageColors.WindowsColor(Severity.Critical, dark)),
               Opaque(UsageColors.WindowsColor(Severity.Warning, dark)), Opaque(UsageColors.WindowsColor(Severity.Critical, dark)))
    {
    }

    public uint Text => Dark ? 0xFFFFFFFFu : 0xE4000000u;
    public uint Secondary => Dark ? 0xC5FFFFFFu : 0x9E000000u;
    public uint Track => Dark ? 0x40FFFFFFu : 0x29000000u;
    public uint Hover => Dark ? 0x15FFFFFFu : 0x0F000000u;

    /// The fill of a bar or ring at this severity.
    public uint Fill(Severity severity) => severity switch
    {
        Severity.Critical => Critical,
        Severity.Warning => Caution,
        _ => Accent,
    };

    /// The number's color: plain text until it needs attention.
    public uint Value(Severity severity) => severity switch
    {
        Severity.Critical => CriticalText,
        Severity.Warning => CautionText,
        _ => Text,
    };

    /// The taskbar's theme (Settings > Personalization > Colors > "Choose your default Windows mode")
    /// with the usage colors in use.
    public static TaskbarPalette Current()
    {
        var light = Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", "SystemUsesLightTheme", 0) is 1;
        return For(!light, UsageColors.Current);
    }

    /// A preset on a dark or light taskbar: fills stand out 3:1 from the taskbar, numbers 4.5:1.
    public static TaskbarPalette For(bool dark, UsageColorPreset preset)
    {
        if (preset.Dark is null) return new TaskbarPalette(dark, Opaque(UsageColors.AccentShade(dark)));
        var surface = dark ? UsageColors.TaskbarDark : UsageColors.TaskbarLight;
        uint Fill(Severity s) => Opaque(UsageColors.Resolve(preset, s, surface));
        uint Text(Severity s) => Opaque(UsageColors.Resolve(preset, s, surface, UsageColors.TextContrast));
        return new TaskbarPalette(dark, Fill(Severity.Normal), Fill(Severity.Warning), Fill(Severity.Critical), Text(Severity.Warning), Text(Severity.Critical));
    }

    private static uint Opaque(uint rgb) => 0xFF000000u | rgb;
}

/// One number on the taskbar: "Session" over "42%" over a bar.
internal sealed record TaskbarItem(string Caption, string Value, double Fill, Severity Severity);

/// Draws the tray icon numbers and the taskbar label. Sizes are in physical pixels; the label
/// takes the taskbar's scale (dpi / 96) and keeps to the 4 epx grid at 100 %.
internal static class TaskbarArt
{
    public static IReadOnlyList<TaskbarItem> Items(UsageSummary? summary) =>
        summary is null ? [] :
        [.. summary.Main.Select(m => new TaskbarItem(m.Id == "session" ? "Session" : "Week", $"{m.Percent}%", m.Fill, UsageColors.Of(m)))];

    /// The tray icon: the percent as large as it fits, over a bar that fills with it.
    /// At 16 px a ring leaves the digits too small to read, so the bar sits under them instead.
    public static PixelCanvas TrayGlyph(int percent, double fill, Severity severity, TaskbarPalette palette, int size)
    {
        var canvas = new PixelCanvas(size, size);
        var text = Math.Min(percent, 999).ToString(System.Globalization.CultureInfo.InvariantCulture);
        var stroke = MathF.Max(2, MathF.Round(size / 8f));
        var barY = size - stroke / 2 - MathF.Max(0.5f, size / 32f);

        // The digits fill the width above the bar; three digits shrink to fit.
        var px = size * 0.78f;
        while (px > 6 && canvas.Measure(text, px, TextWeight.Bold).Width > size - 1) px -= 0.5f;
        var textHeight = barY - stroke / 2 - 1;
        canvas.Text(text, 0, -size * 0.04f, size, textHeight, px, TextWeight.Bold, palette.Value(severity));

        var left = stroke / 2 + 0.5f;
        var right = size - stroke / 2 - 0.5f;
        canvas.Line(left, barY, right, barY, stroke, palette.Track);
        var end = left + (right - left) * (float)Math.Clamp(fill / 100, 0, 1);
        if (fill > 0) canvas.Line(left, barY, MathF.Max(left + 0.01f, end), barY, stroke, palette.Fill(severity));
        return canvas;
    }

    // The label's block in epx at 100 %: caption, value, bar.
    private const float BlockHeight = 40, CaptionTop = 3, CaptionSize = 11, CaptionLine = 13;
    private const float ValueSize = 14, ValueLine = 17, BarGap = 4, BarStroke = 3, BlockPad = 8, BlockGap = 4;

    /// The label: one block per item, side by side on a horizontal taskbar, stacked on a vertical one.
    /// thickness: the taskbar's short side in physical pixels (a vertical label fits inside it).
    public static PixelCanvas Label(IReadOnlyList<TaskbarItem> items, TaskbarPalette palette, bool vertical, float scale, float thickness, bool hover)
    {
        float S(float v) => MathF.Round(v * scale);
        using var probe = new PixelCanvas(1, 1);
        // A vertical taskbar is only as wide as an icon button: the blocks fit inside it with a small inset.
        var pad = vertical ? S(BlockPad / 2) : S(BlockPad);
        var widths = items.Select(i => MathF.Max(
            probe.Measure(i.Caption, S(CaptionSize), TextWeight.Regular).Width,
            probe.Measure(i.Value, S(ValueSize), TextWeight.Semibold).Width) + pad * 2).ToList();

        float width, height;
        if (vertical)
        {
            width = MathF.Max(widths.DefaultIfEmpty(0).Max(), thickness - S(8));
            width = MathF.Min(width, thickness);
            height = items.Count * S(BlockHeight) + Math.Max(0, items.Count - 1) * S(BlockGap);
        }
        else
        {
            width = widths.Sum() + Math.Max(0, items.Count - 1) * S(BlockGap);
            height = S(BlockHeight);
        }

        var canvas = new PixelCanvas((int)MathF.Ceiling(width), (int)MathF.Ceiling(height));
        // Alpha 1 everywhere: invisible, but the whole label takes clicks, not only its ink.
        canvas.Clear(0x01000000u);
        if (hover) canvas.FillRoundRect(0, 0, canvas.Width, canvas.Height, S(4), palette.Hover);

        float x = 0, y = 0;
        for (var i = 0; i < items.Count; i++)
        {
            var item = items[i];
            var w = vertical ? canvas.Width : widths[i];
            canvas.Text(item.Caption, x, y + S(CaptionTop), w, S(CaptionLine), S(CaptionSize), TextWeight.Regular, palette.Secondary);
            canvas.Text(item.Value, x, y + S(CaptionTop + CaptionLine), w, S(ValueLine), S(ValueSize), TextWeight.Semibold, palette.Value(item.Severity));

            var barY = y + S(CaptionTop + CaptionLine + ValueLine + BarGap) + S(BarStroke) / 2;
            var left = x + pad;
            var right = x + w - pad;
            canvas.Line(left, barY, right, barY, S(BarStroke), palette.Track);
            if (item.Fill > 0) canvas.Line(left, barY, left + (right - left) * (float)Math.Clamp(item.Fill / 100, 0, 1), barY, S(BarStroke), palette.Fill(item.Severity));

            if (vertical) y += S(BlockHeight) + S(BlockGap);
            else x += w + S(BlockGap);
        }
        canvas.Flush();
        return canvas;
    }
}
