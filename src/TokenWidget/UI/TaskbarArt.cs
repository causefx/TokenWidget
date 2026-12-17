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
    /// The empty part of rings and bars: the color picked in Settings > Usage colors, or a translucent gray.
    /// Read once here, so the label's own thread never reads the settings.
    public uint Track { get; init; } = UsageColors.Track is { } picked ? 0xFF000000u | picked : Dark ? 0x40FFFFFFu : 0x29000000u;
    public uint Hover => Dark ? 0x15FFFFFFu : 0x0F000000u;
    /// The soft rounded background behind the label, when Settings turns it on.
    public uint Plate => Dark ? 0x1FFFFFFFu : 0x14000000u;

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

/// One number on the taskbar: "Session" over "42%" over a bar. Short is the one-letter name for tight spots.
internal sealed record TaskbarItem(string Caption, string Value, double Fill, Severity Severity)
{
    public int Percent { get; init; } = (int)Math.Round(Fill);
    public string Short { get; init; } = Caption.Length > 0 ? Caption[..1] : "";
}

internal enum LabelStyle { Rings, Minimal, Compact, Capsule, Classic }
internal enum LabelShow { Both, Session, Week }
internal enum LabelNames { Full, Short, None }

/// How the taskbar label looks (Settings > Taskbar). TextScale: 0.9 small, 1 medium, 1.15 large.
internal sealed record LabelLook(LabelStyle Style, float TextScale, LabelShow Show, LabelNames Names, bool Plate)
{
    public static readonly LabelLook Default = new(LabelStyle.Rings, 1f, LabelShow.Both, LabelNames.Full, false);

    /// Clawd, Claude Code's mascot, before the numbers (MascotArt), in a mood that follows the usage.
    public bool Mascot { get; init; }

    public static LabelLook Current => new(
        Enum.TryParse<LabelStyle>(Prefs.Current.LabelStyle, true, out var style) ? style : Default.Style,
        Prefs.Current.LabelSize switch { "small" => 0.9f, "large" => 1.15f, _ => 1f },
        Enum.TryParse<LabelShow>(Prefs.Current.LabelShow, true, out var show) ? show : LabelShow.Both,
        Enum.TryParse<LabelNames>(Prefs.Current.LabelNames, true, out var names) ? names : LabelNames.Full,
        Prefs.Current.LabelPlate) { Mascot = Prefs.Current.LabelMascot };
}

/// Which of Clawd's frames to draw, in his own coral or in Tint (0xRRGGBB, ClawdColors).
internal readonly record struct MascotPose(MascotMood Mood, int Frame, uint? Tint = null);

/// One Clawd on the taskbar label: his mood and his color (null: his own coral).
internal readonly record struct ClawdShown(MascotMood Mood, uint? Tint);

/// Where Clawd goes in a label, in its pixels. The taskbar label draws his frames there as he moves.
internal readonly record struct MascotSlot(int X, int Y, int Width, int Height);

/// Which accounts the label shows (Settings > Taskbar, with several accounts): the one shown in the
/// window, each side by side (two at most), or each in turn, sliding from one to the next.
internal enum LabelAccounts { Shown, Side, Turns }

/// One account on the label: its numbers, its Clawd (mood and color, when the look has him), and
/// without Clawd a dot in its color (Marker, 0xRRGGBB) so two accounts' numbers tell apart.
/// Account: its id, so a click on it can show that account. Asking (Claude Code waits on an approval,
/// Clawd rings) and Resting (an hour without use) decide who takes turns (LabelTurns).
internal sealed record LabelGroup(IReadOnlyList<TaskbarItem> Items, ClawdShown? Clawd = null, uint? Marker = null, string Account = "", bool Asking = false, bool Resting = false)
{
    /// Equal when they draw and turn the same: the same numbers, Clawd, marker and turn (Items compare by value).
    public string Key => $"{Account}|{Clawd}|{Marker}|{Asking}|{Resting}|{string.Join(";", Items.Select(i => $"{i.Caption},{i.Value},{i.Fill:0.#},{i.Severity}"))}";

    public TurnMember Member => new(Account, Asking, Resting);
}

/// Where one account's part of the label lies along it (x on a bottom taskbar, y on a side one), in
/// its pixels, and where its Clawd's frames go.
internal readonly record struct GroupPlace(int From, int To, MascotSlot? Clawd);

/// Draws the tray icon numbers and the taskbar label. Sizes are in physical pixels; the label
/// takes the taskbar's scale (dpi / 96) and keeps to the 4 epx grid at 100 %.
internal static class TaskbarArt
{
    /// The numbers to show, named as Settings says: "Session" / "Week", "5h" / "7d", or no names.
    public static IReadOnlyList<TaskbarItem> Items(UsageSummary? summary, LabelLook? look = null)
    {
        look ??= LabelLook.Default;
        if (summary is null) return [];
        var shown = summary.Main.Where(m => look.Show switch { LabelShow.Session => m.Id == "session", LabelShow.Week => m.Id != "session", _ => true }).ToList();
        // A plan without that window (Claude Ultra has no session) shows what it has, not nothing.
        if (shown.Count == 0) shown = [.. summary.Main];
        return [.. shown
            .Select(m =>
            {
                var session = m.Id == "session";
                var caption = look.Names switch
                {
                    LabelNames.Short => session ? "5h" : "7d",
                    LabelNames.None => "",
                    _ => session ? "Session" : "Week",
                };
                return new TaskbarItem(caption, $"{m.Percent}%", m.Fill, UsageColors.Of(m)) { Percent = m.Percent, Short = caption.Length == 0 ? "" : session ? "S" : "W" };
            })];
    }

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

    // Every size below is in epx at 100 %; S() turns it into physical pixels at the taskbar's scale and the text size.
    private const float BlockGap = 4, Inset = 4;

    /// One piece of the label: a size, and how to draw it in a box at least that wide.
    private sealed record Block(float Width, float Height, Action<PixelCanvas, float, float, float> Draw);

    /// The label: one block per item (Compact: one for all), side by side on a horizontal taskbar,
    /// stacked on a vertical one. thickness: the taskbar's short side in physical pixels; the label
    /// stays inside it, shrinking its text when the size chosen in Settings would not fit.
    public static PixelCanvas Label(IReadOnlyList<TaskbarItem> items, TaskbarPalette palette, bool vertical, float scale, float thickness, bool hover, LabelLook? look = null, MascotPose? mascot = null) =>
        Label([new LabelGroup(items)], palette, vertical, scale, thickness, hover, look, mascot is { } one ? [one] : null);

    /// The label with room left for Clawd, when the look has him: slot says where his frames go.
    public static PixelCanvas Label(IReadOnlyList<TaskbarItem> items, TaskbarPalette palette, bool vertical, float scale, float thickness, bool hover, LabelLook? look, out MascotSlot? slot)
    {
        var label = Label([new LabelGroup(items)], palette, vertical, scale, thickness, hover, look, out var places);
        slot = places[0].Clawd;
        return label;
    }

    /// Several accounts' labels in one, each Clawd drawn in a pose: poses[i] for group i, or his
    /// mood's telling frame from the group (calm without one). For previews and snapshots.
    public static PixelCanvas Label(IReadOnlyList<LabelGroup> groups, TaskbarPalette palette, bool vertical, float scale, float thickness, bool hover, LabelLook? look, IReadOnlyList<MascotPose>? poses)
    {
        var label = Label(groups, palette, vertical, scale, thickness, hover, look, out var places);
        for (var i = 0; i < places.Count; i++)
        {
            if (places[i].Clawd is not { } at) continue;
            var pose = poses is not null && i < poses.Count ? poses[i] : StillOf(groups[i].Clawd);
            if (MascotArt.Frame(pose.Mood, pose.Frame, at.Height, pose.Tint) is { } frame) label.Blend(frame, at.Width, at.Height, at.X, at.Y);
        }
        return label;
    }

    /// A Clawd's telling frame, in his color: calm in coral without one.
    public static MascotPose StillOf(ClawdShown? clawd)
    {
        var mood = clawd?.Mood ?? MascotMood.Calm;
        return new MascotPose(mood, MascotArt.Clip(mood).Still, clawd?.Tint);
    }

    /// Where a group's own label sits in the box the turns share (box: the largest group's size) at
    /// progress p of the slide: the one shown moves out (left, or up on a side taskbar) as the next
    /// moves in. Each lies on the tray's side of the box (right, or bottom), like the label itself.
    public static (int X, int Y) TurnOffset(int boxWidth, int boxHeight, int width, int height, double progress, bool incoming, bool vertical)
    {
        var shift = (int)Math.Round((vertical ? boxHeight : boxWidth) * (incoming ? 1 - progress : -progress));
        return vertical ? ((boxWidth - width) / 2, boxHeight - height + shift) : (boxWidth - width + shift, (boxHeight - height) / 2);
    }

    /// The label for one or more accounts, side by side (stacked on a side taskbar) with a wider gap
    /// between accounts; places say where each lies and where its Clawd's frames go.
    public static PixelCanvas Label(IReadOnlyList<LabelGroup> groups, TaskbarPalette palette, bool vertical, float scale, float thickness, bool hover, LabelLook? look, out IReadOnlyList<GroupPlace> places)
    {
        look ??= LabelLook.Default;
        var size = look.TextScale;
        for (var attempt = 0; ; attempt++)
        {
            var (width, height, parts, pad) = Arrange(groups, palette, vertical, scale * size, thickness, look);
            var room = thickness - MathF.Round(4 * scale);
            var tooBig = vertical ? width > thickness : height > room;
            if (tooBig && attempt < 6 && size > 0.7f)
            {
                size *= vertical ? thickness / width : room / height;
                size = MathF.Floor(size * 100) / 100 - 0.01f;
                continue;
            }

            var canvas = new PixelCanvas((int)MathF.Ceiling(MathF.Min(width, vertical ? thickness : width)), (int)MathF.Ceiling(height));
            // Alpha 1 everywhere: invisible, but the whole label takes clicks, not only its ink.
            canvas.Clear(0x01000000u);
            var corner = MathF.Round(6 * scale);
            if (look.Plate) canvas.FillRoundRect(0, 0, canvas.Width, canvas.Height, corner, palette.Plate);
            if (hover) canvas.FillRoundRect(0, 0, canvas.Width, canvas.Height, corner, palette.Hover);

            var found = groups.Select(_ => (From: int.MaxValue, To: 0, Clawd: (MascotSlot?)null)).ToArray();
            float x = pad, y = pad;
            for (var b = 0; b < parts.Count; b++)
            {
                var (block, group, clawd) = parts[b];
                var (bx, by, bw) = vertical ? (pad, y, canvas.Width - pad * 2) : (x, (canvas.Height - block.Height) / 2, block.Width);
                if (clawd)
                {
                    // Clawd's frame is centered in his block, on whole pixels so it copies 1:1.
                    var h = (int)MathF.Round(block.Height);
                    var w = MascotArt.WidthFor(h);
                    found[group].Clawd = new MascotSlot((int)MathF.Round(bx + (bw - w) / 2), (int)MathF.Round(by + (block.Height - h) / 2), w, h);
                }
                else block.Draw(canvas, bx, by, bw);
                var start = (int)MathF.Round(vertical ? y : x);
                var end = (int)MathF.Round(vertical ? y + block.Height : x + block.Width);
                found[group].From = Math.Min(found[group].From, start);
                found[group].To = Math.Max(found[group].To, end);
                var gap = b + 1 < parts.Count ? MathF.Round((parts[b + 1].Group == group ? BlockGap : GroupGap) * scale * size) : 0;
                if (vertical) y += block.Height + gap;
                else x += block.Width + gap;
            }
            canvas.Flush();
            places = [.. found.Select(f => new GroupPlace(f.From == int.MaxValue ? 0 : f.From, f.To, f.Clawd))];
            return canvas;
        }
    }

    /// The gap between two accounts' parts of the label: wider than between their own blocks.
    private const float GroupGap = 12;

    /// Every group's blocks in order, each with its Clawd (or its marker) first, and the label's size.
    /// Every Clawd is as tall as the tallest block, so he never makes the label taller, and on a side
    /// taskbar no wider than it.
    private static (float Width, float Height, List<(Block Block, int Group, bool Clawd)> Parts, float Pad) Arrange(
        IReadOnlyList<LabelGroup> groups, TaskbarPalette palette, bool vertical, float scale, float thickness, LabelLook look)
    {
        float S(float v) => MathF.Round(v * scale);
        var pad = look.Plate ? S(Inset) : 0;
        var blocks = groups.Select(g => Layout(g.Items, palette, vertical, scale, thickness, look)).ToList();
        var tallest = blocks.SelectMany(b => b).Select(b => b.Height).DefaultIfEmpty(S(36)).Max();
        var parts = new List<(Block, int, bool)>();
        for (var g = 0; g < groups.Count; g++)
        {
            if (look.Mascot && MascotArt.Available)
            {
                var h = tallest;
                if (vertical) h = MathF.Min(h, MathF.Floor((thickness - pad * 2 - S(4)) / MascotArt.Aspect));
                h = MathF.Round(h);
                parts.Add((new Block(MascotArt.WidthFor((int)h), h, (_, _, _, _) => { }), g, true));
            }
            else if (groups[g].Marker is { } color)
            {
                // A dot in the account's color, centered in its block.
                var d = S(8);
                parts.Add((new Block(d, tallest, (c, bx, by, bw) => c.FillRoundRect(bx + (bw - d) / 2, by + (tallest - d) / 2, d, d, d / 2, 0xFF000000u | color)), g, false));
            }
            foreach (var block in blocks[g]) parts.Add((block, g, false));
        }

        var gaps = 0f;
        for (var b = 0; b + 1 < parts.Count; b++) gaps += S(parts[b].Item2 == parts[b + 1].Item2 ? BlockGap : GroupGap);
        float width, height;
        if (vertical)
        {
            width = MathF.Max(parts.Select(p => p.Item1.Width).DefaultIfEmpty(0).Max() + pad * 2, thickness - S(8));
            height = parts.Sum(p => p.Item1.Height) + gaps + pad * 2;
        }
        else
        {
            width = parts.Sum(p => p.Item1.Width) + gaps + pad * 2;
            height = parts.Select(p => p.Item1.Height).DefaultIfEmpty(0).Max() + pad * 2;
        }
        return (width, height, parts, pad);
    }

    /// One account's numbers as blocks, in the look's style.
    private static List<Block> Layout(IReadOnlyList<TaskbarItem> items, TaskbarPalette palette, bool vertical, float scale, float thickness, LabelLook look)
    {
        float S(float v) => MathF.Round(v * scale);
        using var probe = new PixelCanvas(1, 1);
        float W(string text, float px, TextWeight weight) => text.Length == 0 ? 0 : probe.Measure(text, S(px), weight).Width;
        var pad = look.Plate ? S(Inset) : 0;
        // A vertical taskbar is only as wide as an icon button: blocks take a small inset there.
        var side = vertical ? S(Inset) : S(8);
        uint Soft(uint argb) => (argb & 0x00FFFFFFu) | 0x5C000000u;
        // On a side taskbar a long name gets smaller before the whole label does.
        var limit = vertical ? thickness - pad * 2 - S(4) : float.MaxValue;
        float Fit(string text, float px, TextWeight weight)
        {
            while (px > 7 && W(text, px, weight) > limit) px -= 0.5f;
            return px;
        }
        float Part(double fill) => (float)Math.Clamp(fill / 100, 0, 1);

        var blocks = new List<Block>();
        switch (look.Style)
        {
            case LabelStyle.Rings:
                foreach (var item in items)
                {
                    var d = S(28);
                    var stroke = S(3);
                    var caption = item.Caption.Length > 0 ? S(13) : 0;
                    var number = item.Percent.ToString(System.Globalization.CultureInfo.InvariantCulture);
                    var numberPx = 10.5f;
                    while (numberPx > 7 && W(number, numberPx, TextWeight.Semibold) > d - stroke * 2 - S(2)) numberPx -= 0.5f;
                    var captionPx = Fit(item.Caption, 10, TextWeight.Regular);
                    var w = MathF.Max(d, W(item.Caption, captionPx, TextWeight.Regular)) + S(4);
                    blocks.Add(new(w, d + caption, (c, x, y, bw) =>
                    {
                        var cx = x + bw / 2;
                        var cy = y + d / 2;
                        var r = (d - stroke) / 2;
                        c.Arc(cx, cy, r, stroke, 0, 360, palette.Track);
                        c.Arc(cx, cy, r, stroke, -90, 360 * Part(item.Fill), palette.Fill(item.Severity));
                        c.Text(number, x, y, bw, d, S(numberPx), TextWeight.Semibold, palette.Value(item.Severity));
                        if (caption > 0) c.Text(item.Caption, x, y + d, bw, caption, S(captionPx), TextWeight.Regular, palette.Secondary);
                    }));
                }
                break;

            case LabelStyle.Minimal:
                foreach (var item in items)
                {
                    var caption = item.Caption.ToUpperInvariant();
                    var line = caption.Length > 0 ? S(13) : 0;
                    var dot = S(4);
                    var captionPx = 9f;
                    while (captionPx > 7 && caption.Length > 0 && dot + S(3) + W(caption, captionPx, TextWeight.Bold) > limit) captionPx -= 0.5f;
                    var w = MathF.Max(caption.Length > 0 ? dot + S(3) + W(caption, captionPx, TextWeight.Bold) : 0, W(item.Value, 17, TextWeight.Semibold)) + S(4);
                    blocks.Add(new(w, line + S(20), (c, x, y, bw) =>
                    {
                        if (line > 0)
                        {
                            var textW = W(caption, captionPx, TextWeight.Bold);
                            var left = x + (bw - (dot + S(3) + textW)) / 2;
                            c.FillRoundRect(left, y + (line - dot) / 2, dot, dot, dot / 2, palette.Fill(item.Severity));
                            c.Text(caption, left + dot + S(3), y, textW + S(2), line, S(captionPx), TextWeight.Bold, palette.Secondary, align: 0);
                        }
                        c.Text(item.Value, x, y + line, bw, S(20), S(17), TextWeight.Semibold, palette.Value(item.Severity));
                    }));
                }
                break;

            case LabelStyle.Compact:
            {
                // One block of rows: name left, number right, a thin bar under them.
                var rowWidth = (bool shortNames) => items.Select(i =>
                    W(shortNames ? i.Short : i.Caption, 11, TextWeight.Regular) + W(i.Value, 11, TextWeight.Semibold) + (i.Caption.Length > 0 ? S(6) : 0)).DefaultIfEmpty(0).Max();
                var shorten = vertical && rowWidth(false) + S(4) > thickness;
                var w = MathF.Max(rowWidth(shorten), S(36)) + (vertical ? S(4) : S(8));
                var row = S(13) + S(2) + S(3);
                var h = items.Count * row + Math.Max(0, items.Count - 1) * S(4);
                blocks.Add(new(w, h, (c, x, y, bw) =>
                {
                    var inset = vertical ? S(2) : S(4);
                    foreach (var item in items)
                    {
                        var name = shorten ? item.Short : item.Caption;
                        if (name.Length > 0)
                        {
                            c.Text(name, x + inset, y, bw - inset * 2, S(13), S(11), TextWeight.Regular, palette.Secondary, align: 0);
                            c.Text(item.Value, x + inset, y, bw - inset * 2, S(13), S(11), TextWeight.Semibold, palette.Value(item.Severity), align: 2);
                        }
                        else c.Text(item.Value, x + inset, y, bw - inset * 2, S(13), S(11), TextWeight.Semibold, palette.Value(item.Severity));
                        var barY = y + S(13) + S(2) + S(3) / 2f;
                        var l = x + inset;
                        var r = x + bw - inset;
                        c.Line(l, barY, r, barY, S(3), palette.Track);
                        if (item.Fill > 0) c.Line(l, barY, l + (r - l) * Part(item.Fill), barY, S(3), palette.Fill(item.Severity));
                        y += row + S(4);
                    }
                }));
                break;
            }

            case LabelStyle.Capsule:
                foreach (var item in items)
                {
                    var caption = item.Caption.Length > 0 ? S(13) : 0;
                    var pill = S(20);
                    var captionPx = Fit(item.Caption, 10, TextWeight.Regular);
                    var w = MathF.Max(MathF.Max(W(item.Caption, captionPx, TextWeight.Regular), W(item.Value, 12, TextWeight.Semibold) + S(14)), S(38));
                    blocks.Add(new(w, caption + (caption > 0 ? S(2) : 0) + pill, (c, x, y, bw) =>
                    {
                        if (caption > 0) c.Text(item.Caption, x, y, bw, caption, S(captionPx), TextWeight.Regular, palette.Secondary);
                        var top = y + caption + (caption > 0 ? S(2) : 0);
                        var px = x + (bw - w) / 2;
                        c.FillRoundRect(px, top, w, pill, pill / 2, palette.Track);
                        var filled = w * Part(item.Fill);
                        if (filled > 0) c.FillRoundRect(px, top, MathF.Max(filled, pill), pill, pill / 2, Soft(palette.Fill(item.Severity)));
                        c.Text(item.Value, px, top, w, pill, S(12), TextWeight.Semibold, palette.Text);
                    }));
                }
                break;

            default:
                // Classic: name, number, bar.
                foreach (var item in items)
                {
                    var caption = item.Caption.Length > 0 ? S(13) : 0;
                    var captionPx = Fit(item.Caption, 11, TextWeight.Regular);
                    var w = MathF.Max(W(item.Caption, captionPx, TextWeight.Regular), W(item.Value, 14, TextWeight.Semibold)) + side * 2;
                    blocks.Add(new(w, S(3) + caption + S(17) + S(4) + S(3), (c, x, y, bw) =>
                    {
                        var top = y + S(3);
                        if (caption > 0) c.Text(item.Caption, x, top, bw, caption, S(captionPx), TextWeight.Regular, palette.Secondary);
                        c.Text(item.Value, x, top + caption, bw, S(17), S(14), TextWeight.Semibold, palette.Value(item.Severity));
                        var barY = top + caption + S(17) + S(4) + S(3) / 2f;
                        var l = x + side;
                        var r = x + bw - side;
                        c.Line(l, barY, r, barY, S(3), palette.Track);
                        if (item.Fill > 0) c.Line(l, barY, l + (r - l) * Part(item.Fill), barY, S(3), palette.Fill(item.Severity));
                    }));
                }
                break;
        }

        return blocks;
    }
}
