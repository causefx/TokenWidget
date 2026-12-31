using TokenWidget.Core.Activity;
using TokenWidget.Core.Usage;
using TokenWidget.Pages;
using TokenWidget.UI;
using Windows.Graphics.Imaging;
using Windows.Storage.Streams;

namespace TokenWidget;

/// Screenshot mode for agents.
///   $env:APP_STORE="$env:TEMP\test.db"; $env:APP_SNAPSHOT="$env:TEMP\shots"; TokenWidget.exe
/// writes <page>-light.png and <page>-dark.png for every SidebarPage and every Settings pane, and the pages again in
/// the smallest window (<page>-narrow-*.png), then quits.
/// Each PNG gets a <page>-<mode>-layout.json with the grid probes (tools/check-layout.ps1).
/// APP_SNAPSHOT_PAGES=usage,settings limits the pages: "settings" takes every pane, "settings-taskbar" one. APP_ACCENT=<id> shows another accent, APP_COLORS=<id> other usage colors.
public static class Snapshot
{
    public static async Task RunIfRequestedAsync(MainWindow window, AppModel model)
    {
        var dir = Environment.GetEnvironmentVariable("APP_SNAPSHOT");
        if (string.IsNullOrEmpty(dir)) return;
        // Snapshots never run against the real database.
        if (!AppPaths.IsTestStore)
        {
            AgentLog.Line("SNAPSHOT refused: set APP_STORE to a file in %TEMP%");
            AgentLog.Exit(1);
        }
        var only = Environment.GetEnvironmentVariable("APP_SNAPSHOT_PAGES")?.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        var pages = Enum.GetValues<SidebarPage>().Select(p => p.Id()).Concat(SettingsSections.All.Select(s => s.Id))
            .Where(p => only is null || only.Any(o => p == o || p.StartsWith(o + "-", StringComparison.Ordinal))).ToList();
        // The panes that run past the window: their expander again, opened and scrolled into view.
        var expanders = new Dictionary<string, (string Name, string File)>
        {
            ["settings-taskbar"] = ("LabelExpander", "settings-taskbar-label"),
            ["settings-watchers"] = ("WatcherExpander", "settings-watchers-open"),
            ["settings-colors"] = ("ColorsExpander", "settings-colors-open"),
            // The seeded second account (APP_SEED=accounts): its name, folder, and Remove.
            ["settings-accounts"] = ($"AccountExpander-{SeedData.WorkAccountId}", "settings-accounts-open"),
        };

        // A sleeping display renders nothing. Keep it on until the run quits.
        Win32.SetThreadExecutionState(Win32.ES_CONTINUOUS | Win32.ES_DISPLAY_REQUIRED | Win32.ES_SYSTEM_REQUIRED);
        Directory.CreateDirectory(dir);
        await Task.Delay(1500);
        foreach (var mode in new[] { "light", "dark" })
        {
            window.ApplyTheme(mode);
            foreach (var page in pages)
            {
                var size = window.AppWindow.Size;
                window.Show(page);
                await Task.Delay(800);
                window.DrawGridOverlay();
                await Task.Delay(100);
                await CaptureAsync(window, Path.Combine(dir, $"{page}-{mode}.png"));
                // The Activity page runs past the window: more captures, a window lower each time, to its end.
                if (page == SidebarPage.Activity.Id()
                    && SelfTest.Find<Microsoft.UI.Xaml.Controls.ScrollViewer>(window.RootElement).FirstOrDefault(s => s.ScrollableHeight > 0) is { } pageScroller)
                {
                    var parts = Math.Min(6, 1 + (int)Math.Ceiling(pageScroller.ScrollableHeight / (pageScroller.ViewportHeight * 0.9)));
                    for (var part = 2; part <= parts; part++)
                    {
                        pageScroller.ChangeView(null, Math.Floor(pageScroller.ViewportHeight * (part - 1) * 0.9), null, true);
                        await Task.Delay(400);
                        await CaptureAsync(window, Path.Combine(dir, $"{page}-{part}-{mode}.png"));
                    }
                    pageScroller.ChangeView(null, 0, null, true);
                    await Task.Delay(200);

                    // And with the sidebar as icons, which leaves room for four tiles in a row and the charts side by side.
                    window.SetWidth(900);
                    await Task.Delay(800);
                    await CaptureAsync(window, Path.Combine(dir, $"{page}-columns-{mode}.png"));
                    if (SelfTest.Find<Microsoft.UI.Xaml.Controls.Grid>(window.RootElement).FirstOrDefault(g => g.Name == "ChartsGrid") is { } charts)
                    {
                        charts.StartBringIntoView(new Microsoft.UI.Xaml.BringIntoViewOptions { AnimationDesired = false, VerticalAlignmentRatio = 0 });
                        await Task.Delay(400);
                        await CaptureAsync(window, Path.Combine(dir, $"{page}-columns-2-{mode}.png"));
                    }
                    pageScroller.ChangeView(null, 0, null, true);
                }
                // The pages in the smallest window. The Settings panes get the same width there.
                if (SidebarPages.FromId(page) is not null)
                {
                    window.SetWidth(MainWindow.SmallestWidth);
                    await Task.Delay(800);
                    await CaptureAsync(window, Path.Combine(dir, $"{page}-narrow-{mode}.png"));
                    window.AppWindow.Resize(size);
                    await Task.Delay(400);
                }
                if (!expanders.TryGetValue(page, out var open)) continue;
                var expander = SelfTest.Find<CommunityToolkit.WinUI.Controls.SettingsExpander>(window.RootElement).FirstOrDefault(x => x.Name == open.Name);
                if (expander is null) continue;
                expander.IsExpanded = true;
                await Task.Delay(400);
                expander.StartBringIntoView(new Microsoft.UI.Xaml.BringIntoViewOptions { AnimationDesired = false, VerticalAlignmentRatio = 0 });
                await Task.Delay(400);
                await CaptureAsync(window, Path.Combine(dir, $"{open.File}-{mode}.png"));
                // The color picker flyout, with "Pick from screen", on the first color.
                if (page == "settings-colors" && SelfTest.Find<Microsoft.UI.Xaml.Controls.Button>(window.RootElement).FirstOrDefault(b => b.Name == "NormalButton") is { } normal)
                {
                    new Microsoft.UI.Xaml.Automation.Peers.ButtonAutomationPeer(normal).Invoke();
                    await Task.Delay(600);
                    await CaptureAsync(window, Path.Combine(dir, $"settings-colors-picker-{mode}.png"));
                    ColorFlyout.Open?.Hide();
                    await Task.Delay(300);
                }
                expander.IsExpanded = false;
                // The pane keeps its scroll position: start the next theme's capture at the top.
                foreach (var scroller in SelfTest.Find<Microsoft.UI.Xaml.Controls.ScrollViewer>(window.RootElement)) scroller.ChangeView(null, 0, null, true);
                await Task.Delay(200);
            }
        }
        if (only is null || only.Contains("taskbar"))
        {
            foreach (var dark in new[] { false, true })
            {
                WriteTaskbarSheet(model, dark, Path.Combine(dir, $"taskbar-{(dark ? "dark" : "light")}.png"));
                WriteStyleSheet(model, dark, Path.Combine(dir, $"taskbar-styles-{(dark ? "dark" : "light")}.png"));
                WriteMascotSheet(model, dark, Path.Combine(dir, $"taskbar-mascot-{(dark ? "dark" : "light")}.png"));
                WriteClawdColorSheet(dark, Path.Combine(dir, $"taskbar-clawd-colors-{(dark ? "dark" : "light")}.png"));
                WriteTurnsSheet(model, dark, Path.Combine(dir, $"taskbar-turns-{(dark ? "dark" : "light")}.png"));
            }
        }
        if (only is null || only.Contains("watchers") || only.Contains("settings-watchers") || only.Contains("settings"))
        {
            foreach (var dark in new[] { false, true })
            {
                WriteWatcherSheet(dark, Path.Combine(dir, $"watchers-{(dark ? "dark" : "light")}.png"));
                WriteSubagentSheet(dark, Path.Combine(dir, $"watchers-subagents-{(dark ? "dark" : "light")}.png"));
            }
        }
        if (only is null || only.Any(o => o.StartsWith("settings", StringComparison.Ordinal)))
        {
            // The screen color picker draws over a frozen screen, outside the window: a sample sheet.
            var (rgba, w, h, sample, _) = Eyedropper.PreviewSheet();
            sample.Dispose();
            var sheet = Path.Combine(dir, "eyedropper.png");
            File.WriteAllBytes(sheet, Widgets.BarImage.Png(rgba, w, h));
            AgentLog.Line($"SNAPSHOT {sheet}");
        }
        AgentLog.Line($"SNAPSHOT done {dir}");
        AgentLog.Exit(0);
    }

    /// The tray icons and the taskbar label live outside the window, so they are drawn onto a
    /// taskbar-colored sheet: icons at 100-200 % scale for 42 / 68 / 91 / 100 %, the 16 px ones
    /// again at 4x, then the label on a horizontal and a vertical taskbar at 100 % and 150 %.
    private static void WriteTaskbarSheet(AppModel model, bool dark, string path)
    {
        // A fixed accent keeps "Windows" sheets comparable from PC to PC.
        var palette = UsageColors.IsWindows ? new TaskbarPalette(dark, dark ? 0xFF99C9FFu : 0xFF005FB8u) : TaskbarPalette.For(dark, UsageColors.Current);
        var bar = dark ? 0xFF1C1C1Cu : 0xFFEEEEEEu;
        using var sheet = new PixelCanvas(720, 520);
        sheet.Clear(dark ? 0xFF2B2B2Bu : 0xFFF9F9F9u);
        (int Percent, Severity Severity)[] values = [(42, Severity.Normal), (68, Severity.Warning), (91, Severity.Critical), (100, Severity.Critical)];

        var x = 16;
        foreach (var size in new[] { 16, 20, 24, 32 })
        {
            sheet.FillRoundRect(x - 4, 12, values.Length * (size + 8) + 4, size + 8, 4, bar);
            foreach (var (percent, severity) in values)
            {
                using var glyph = TaskbarArt.TrayGlyph(percent, percent, severity, palette, size);
                Blit(sheet, glyph, x, 16);
                x += size + 8;
            }
            x += 24;
        }
        x = 16;
        foreach (var (percent, severity) in values)
        {
            using var glyph = TaskbarArt.TrayGlyph(percent, percent, severity, palette, 16);
            sheet.FillRoundRect(x, 64, 64, 64, 4, bar);
            Blit(sheet, glyph, x, 64, zoom: 4);
            x += 80;
        }

        var items = TaskbarArt.Items(model.Summary);
        var y = 148;
        foreach (var scale in new[] { 1f, 1.5f })
        {
            var thickness = 48 * scale;
            sheet.FillRoundRect(16, y, 400, thickness, 0, bar);
            using var label = TaskbarArt.Label(items, palette, vertical: false, scale, thickness, hover: false);
            Blit(sheet, label, 400 - label.Width, y + (int)(thickness - label.Height) / 2);
            y += (int)thickness + 16;
        }
        x = 440;
        foreach (var scale in new[] { 1f, 1.5f })
        {
            var thickness = 48 * scale;
            sheet.FillRoundRect(x, 148, thickness, 340, 0, bar);
            using var label = TaskbarArt.Label(items, palette, vertical: true, scale, thickness, hover: scale > 1);
            Blit(sheet, label, x + (int)(thickness - label.Width) / 2, 148 + 340 - 16 - label.Height);
            x += (int)thickness + 32;
        }
        File.WriteAllBytes(path, Widgets.BarImage.Png(sheet.ToRgba(), sheet.Width, sheet.Height));
        AgentLog.Line($"SNAPSHOT {path}");
    }

    /// Every label style, one row each: on a bottom taskbar at 100 % and 150 %, then on a side
    /// one at 100 % and 150 %. Then the options on Rings: short names, no names, background,
    /// large text, session only, small text.
    private static void WriteStyleSheet(AppModel model, bool dark, string path)
    {
        var palette = UsageColors.IsWindows ? new TaskbarPalette(dark, dark ? 0xFF99C9FFu : 0xFF005FB8u) : TaskbarPalette.For(dark, UsageColors.Current);
        var bar = dark ? 0xFF1C1C1Cu : 0xFFEEEEEEu;
        List<(LabelLook Look, bool Two)> looks = Enum.GetValues<LabelStyle>().Select(s => LabelLook.Default with { Style = s }).Concat(
        [
            LabelLook.Default with { Names = LabelNames.Short },
            LabelLook.Default with { Names = LabelNames.None },
            LabelLook.Default with { Plate = true },
            LabelLook.Default with { TextScale = 1.15f },
            LabelLook.Default with { Show = LabelShow.Session, Style = LabelStyle.Compact },
            LabelLook.Default with { TextScale = 0.9f, Style = LabelStyle.Minimal, Plate = true },
            LabelLook.Default with { Mascot = true },
            LabelLook.Default with { Mascot = true, Style = LabelStyle.Compact, Plate = true },
        ]).Select(look => (Look: look, Two: false)).Concat(
        [
            // Two accounts side by side: with their Clawds (coral and blue), then with dots in their colors.
            (LabelLook.Default with { Mascot = true }, true),
            (LabelLook.Default with { Mascot = true, Style = LabelStyle.Compact, Plate = true }, true),
            (LabelLook.Default, true),
            (LabelLook.Default with { Style = LabelStyle.Minimal }, true),
        ]).ToList();
        var rows = looks.Select(row => (Look: row.Look, Groups: Groups(model, row.Look, row.Two))).ToList();
        // A row is as tall as its side-taskbar label at 150 %.
        int RowHeight(IReadOnlyList<LabelGroup> groups, LabelLook look)
        {
            using var side = TaskbarArt.Label(groups, palette, vertical: true, 1.5f, 72, hover: false, look, poses: null);
            return Math.Max(250, side.Height + 40);
        }
        var heights = rows.Select(r => RowHeight(r.Groups, r.Look)).ToList();
        const int strip = 360;
        using var sheet = new PixelCanvas(16 + strip * 2 + 32 + 48 + 24 + 72 + 16, heights.Sum() + 16);
        sheet.Clear(dark ? 0xFF2B2B2Bu : 0xFFF9F9F9u);
        var y = 16;
        for (var r = 0; r < rows.Count; r++)
        {
            var (look, groups) = rows[r];
            var rowHeight = heights[r];
            var x = 16;
            foreach (var scale in new[] { 1f, 1.5f })
            {
                var thickness = 48 * scale;
                sheet.FillRoundRect(x, y, strip, thickness, 0, bar);
                using var label = TaskbarArt.Label(groups, palette, vertical: false, scale, thickness, hover: false, look, poses: null);
                Blit(sheet, label, x + strip - 8 - label.Width, y + (int)(thickness - label.Height) / 2);
                x += strip + 16;
            }
            foreach (var scale in new[] { 1f, 1.5f })
            {
                var thickness = 48 * scale;
                sheet.FillRoundRect(x, y, thickness, rowHeight - 16, 0, bar);
                using var label = TaskbarArt.Label(groups, palette, vertical: true, scale, thickness, hover: false, look, poses: null);
                Blit(sheet, label, x + (int)(thickness - label.Width) / 2, y + rowHeight - 16 - 8 - label.Height);
                x += (int)thickness + 24;
            }
            y += rowHeight;
        }
        File.WriteAllBytes(path, Widgets.BarImage.Png(sheet.ToRgba(), sheet.Width, sheet.Height));
        AgentLog.Line($"SNAPSHOT {path}");
    }

    /// Clawd in every mood, on the Rings label: each row a mood, its still frame on a bottom taskbar
    /// at 100 % and 150 %, then four frames of its loop at 100 %, then on a side taskbar at 100 %.
    private static void WriteMascotSheet(AppModel model, bool dark, string path)
    {
        var palette = UsageColors.IsWindows ? new TaskbarPalette(dark, dark ? 0xFF99C9FFu : 0xFF005FB8u) : TaskbarPalette.For(dark, UsageColors.Current);
        var bar = dark ? 0xFF1C1C1Cu : 0xFFEEEEEEu;
        var look = LabelLook.Default with { Mascot = true };
        var items = TaskbarArt.Items(model.Summary, look);
        var moods = Enum.GetValues<MascotMood>();
        const int rowHeight = 150;
        using var sheet = new PixelCanvas(1180, moods.Length * rowHeight + 16);
        sheet.Clear(dark ? 0xFF2B2B2Bu : 0xFFF9F9F9u);
        var y = 16;
        foreach (var mood in moods)
        {
            var clip = MascotArt.Clip(mood);
            var x = 16;
            foreach (var scale in new[] { 1f, 1.5f })
            {
                var thickness = 48 * scale;
                sheet.FillRoundRect(x, y, 240, thickness, 0, bar);
                using var label = TaskbarArt.Label(items, palette, vertical: false, scale, thickness, hover: false, look, new MascotPose(mood, clip.Still));
                Blit(sheet, label, x + 240 - 8 - label.Width, y + (int)(thickness - label.Height) / 2);
                x += 256;
            }
            foreach (var frame in Enumerable.Range(0, 4).Select(i => i * clip.Frames / 4))
            {
                sheet.FillRoundRect(x, y, 112, 48, 0, bar);
                using var label = TaskbarArt.Label([], palette, vertical: false, 1, 48, hover: false, look, new MascotPose(mood, frame));
                Blit(sheet, label, x + (112 - label.Width) / 2, y + (48 - label.Height) / 2);
                x += 120;
            }
            sheet.FillRoundRect(x, y, 48, rowHeight - 16, 0, bar);
            using (var side = TaskbarArt.Label(items, palette, vertical: true, 1, 48, hover: false, look, new MascotPose(mood, clip.Still)))
                Blit(sheet, side, x + (48 - side.Width) / 2, y + rowHeight - 16 - 8 - side.Height);
            y += rowHeight;
        }
        File.WriteAllBytes(path, Widgets.BarImage.Png(sheet.ToRgba(), sheet.Width, sheet.Height));
        AgentLog.Line($"SNAPSHOT {path}");
    }

    /// The label's groups for a snapshot: the seeded account alone, or with a second account (other
    /// numbers, the blue Clawd at work, or a blue dot without Clawd) as two accounts show.
    private static IReadOnlyList<LabelGroup> Groups(AppModel model, LabelLook look, bool two)
    {
        var items = TaskbarArt.Items(model.Summary, look);
        var mine = new LabelGroup(items, look.Mascot ? new ClawdShown(MascotMood.Calm, null) : null, look.Mascot || !two ? null : ClawdColors.Coral);
        if (!two) return [mine];
        IReadOnlyList<TaskbarItem> theirs = [.. items.Select((i, k) => i with
        {
            Value = k == 0 ? "72%" : "46%", Fill = k == 0 ? 72 : 46, Percent = k == 0 ? 72 : 46, Severity = k == 0 ? Severity.Warning : Severity.Normal,
        })];
        return [mine, new LabelGroup(theirs, look.Mascot ? new ClawdShown(MascotMood.Working, ClawdColors.Others[0]) : null, look.Mascot ? null : ClawdColors.Others[0], "work")];
    }

    /// Two accounts taking turns: the slide from one to the next at 0, 25, 50, 75 and 100 %, on a bottom
    /// taskbar and a side one, each in the shared box (outlined) the label keeps.
    private static unsafe void WriteTurnsSheet(AppModel model, bool dark, string path)
    {
        var palette = UsageColors.IsWindows ? new TaskbarPalette(dark, dark ? 0xFF99C9FFu : 0xFF005FB8u) : TaskbarPalette.For(dark, UsageColors.Current);
        var bar = dark ? 0xFF1C1C1Cu : 0xFFEEEEEEu;
        var look = LabelLook.Default with { Mascot = true };
        var groups = Groups(model, look, two: true);
        double[] steps = [0, 0.25, 0.5, 0.75, 1];
        using var sheet = new PixelCanvas(16 + steps.Length * 260, 16 + 64 + 16 + 260 + 16);
        sheet.Clear(dark ? 0xFF2B2B2Bu : 0xFFF9F9F9u);
        foreach (var vertical in new[] { false, true })
        {
            var arts = groups.Select(g =>
            {
                var art = TaskbarArt.Label([g], palette, vertical, 1, 48, hover: false, look, out var places);
                return (Art: art, Places: places, Group: g);
            }).ToList();
            int boxWidth = arts.Max(a => a.Art.Width), boxHeight = arts.Max(a => a.Art.Height);
            for (var s = 0; s < steps.Length; s++)
            {
                using var frame = new PixelCanvas(boxWidth, boxHeight);
                frame.Clear(0x01000000u);
                frame.Flush();
                void Lay(int group, bool incoming)
                {
                    var (art, places, g) = arts[group];
                    var (dx, dy) = TaskbarArt.TurnOffset(boxWidth, boxHeight, art.Width, art.Height, steps[s], incoming, vertical);
                    PixelCanvas.Copy(frame.Pixels, boxWidth, boxHeight, art, dx, dy);
                    var pose = TaskbarArt.StillOf(g.Clawd);
                    if (places[0].Clawd is { } at && MascotArt.Frame(pose.Mood, pose.Frame, at.Height, pose.Tint) is { } clawd)
                        PixelCanvas.Blend(frame.Pixels, boxWidth, boxHeight, clawd, at.Width, at.Height, at.X + dx, at.Y + dy);
                }
                if (steps[s] < 1) Lay(0, incoming: false);
                if (steps[s] > 0) Lay(1, incoming: true);
                var x = 16 + s * 260;
                if (!vertical)
                {
                    sheet.FillRoundRect(x, 16, 240, 48, 0, bar);
                    sheet.FillRoundRect(x + 240 - 8 - boxWidth - 1, 16 + (48 - boxHeight) / 2 - 1, boxWidth + 2, boxHeight + 2, 0, 0xFF808080u);
                    sheet.FillRoundRect(x + 240 - 8 - boxWidth, 16 + (48 - boxHeight) / 2, boxWidth, boxHeight, 0, bar);
                    Blit(sheet, frame, x + 240 - 8 - boxWidth, 16 + (48 - boxHeight) / 2);
                }
                else
                {
                    var top = 16 + 64 + 16;
                    sheet.FillRoundRect(x, top, 48, 260, 0, bar);
                    sheet.FillRoundRect(x + (48 - boxWidth) / 2 - 1, top + 260 - 8 - boxHeight - 1, boxWidth + 2, boxHeight + 2, 0, 0xFF808080u);
                    sheet.FillRoundRect(x + (48 - boxWidth) / 2, top + 260 - 8 - boxHeight, boxWidth, boxHeight, 0, bar);
                    Blit(sheet, frame, x + (48 - boxWidth) / 2, top + 260 - 8 - boxHeight);
                }
            }
            foreach (var (art, _, _) in arts) art.Dispose();
        }
        File.WriteAllBytes(path, Widgets.BarImage.Png(sheet.ToRgba(), sheet.Width, sheet.Height));
        AgentLog.Line($"SNAPSHOT {path}");
    }

    /// Clawd recolored (ClawdColors): every frame of every mood's loop in the second account's blue, two
    /// rows a mood, so a piece of him left coral or a prop turned blue shows on any frame, not only the still.
    private static void WriteClawdColorSheet(bool dark, string path)
    {
        const int height = 64, perRow = 24;
        var width = MascotArt.WidthFor(height);
        var moods = Enum.GetValues<MascotMood>();
        using var sheet = new PixelCanvas(16 + perRow * (width + 4), 16 + moods.Length * 2 * (height + 4));
        sheet.Clear(dark ? 0xFF1C1C1Cu : 0xFFEEEEEEu);
        sheet.Flush();
        var y = 16;
        foreach (var mood in moods)
        {
            var frames = MascotArt.Clip(mood).Frames;
            for (var f = 0; f < frames; f++)
            {
                if (MascotArt.Frame(mood, f, height, ClawdColors.Others[0]) is not { } frame) continue;
                sheet.Blend(frame, width, height, 16 + f % perRow * (width + 4), y + f / perRow * (height + 4));
            }
            y += 2 * (height + 4);
        }
        File.WriteAllBytes(path, Widgets.BarImage.Png(sheet.ToRgba(), sheet.Width, sheet.Height));
        AgentLog.Line($"SNAPSHOT {path}");
    }

    /// The agent watchers float at the edge of the screen, outside the window: sample sessions, one in
    /// each state, on a desktop-colored sheet. Frost at rest, open, open with the pointer on the third
    /// card, and open in simple mode; Neon at rest and open; on the left edge with project and branch;
    /// with conversation titles and two accounts' dots; Frost open at 150 %; and one to six subagents,
    /// at rest and open, in both styles and on the left edge.
    private static void WriteWatcherSheet(bool dark, string path)
    {
        var frost = WatcherLook.Default;
        var neon = frost with { Style = WatcherStyle.Neon };
        var plain = WatcherArt.Samples();
        int[] counts = [1, 2, 3, 0, 6, 4];
        WatcherCard[] helped = [.. plain.Select((c, i) => c with { Session = c.Session with { Subagents = [.. Enumerable.Repeat(new WatchedSubagent("general-purpose", SessionState.ToolExec), counts[i])] } })];
        PixelCanvas[] strips =
        [
            WatcherArt.Still(plain, frost, 1, 0),
            WatcherArt.Still(plain, frost, 1, WatcherArt.OpenProximity),
            WatcherArt.Still(plain, frost, 1, WatcherArt.OpenProximity, under: 2),
            WatcherArt.Still(plain, frost with { Detailed = false }, 1, WatcherArt.OpenProximity),
            WatcherArt.Still(plain, neon, 1, 0),
            WatcherArt.Still(plain, neon, 1, WatcherArt.OpenProximity),
            WatcherArt.Still(plain, frost with { LeftSide = true, Titles = WatcherTitles.ProjectAndBranch }, 1, WatcherArt.OpenProximity),
            WatcherArt.Still(WatcherArt.Samples(accounts: true), frost with { Titles = WatcherTitles.SessionTitle }, 1, WatcherArt.OpenProximity),
            WatcherArt.Still(plain, frost, 1.5f, WatcherArt.OpenProximity),
            WatcherArt.Still(helped, frost, 1, 0),
            WatcherArt.Still(helped, frost, 1, WatcherArt.OpenProximity, under: 1),
            WatcherArt.Still(helped, neon, 1, 0),
            WatcherArt.Still(helped, neon, 1, WatcherArt.OpenProximity, under: 1),
            WatcherArt.Still(helped, frost with { LeftSide = true, Titles = WatcherTitles.ProjectAndBranch }, 1, WatcherArt.OpenProximity, under: 1),
            WatcherArt.Still(helped, frost, 2, 0),
        ];
        using var sheet = new PixelCanvas(16 + strips.Sum(s => s.Width + 16), 32 + strips.Max(s => s.Height));
        sheet.Clear(dark ? 0xFF202020u : 0xFFE4E4E4u);
        var x = 16;
        foreach (var strip in strips)
        {
            Blit(sheet, strip, x, 16);
            x += strip.Width + 16;
            strip.Dispose();
        }
        File.WriteAllBytes(path, Widgets.BarImage.Png(sheet.ToRgba(), sheet.Width, sheet.Height));
        AgentLog.Line($"SNAPSHOT {path}");
    }

    /// The list of a card's subagents beside the open strip, as the pointer on the card shows it. Neon:
    /// three tasks T3 Code handed out, one on another account and lit, as under the pointer. Frost:
    /// Claude Code's own, one of them with subagents, one with no task, one nothing is known about. The
    /// same on the left edge, in simple mode at 150 %, and with more of them than there is room for.
    private static void WriteSubagentSheet(bool dark, string path)
    {
        var frost = WatcherLook.Default;
        var neon = frost with { Style = WatcherStyle.Neon, Titles = WatcherTitles.ProjectAndBranch };
        var now = DateTimeOffset.Now;
        WatchedSubagent One(string kind, SessionState? state, string? task, string? model, double minutes, int level = 0, string? account = null) =>
            new(kind, state) { Task = task, Model = model, Since = minutes < 0 ? null : now.AddMinutes(-minutes), Level = level, Account = account };
        WatchedSubagent[] delegated =
        [
            One(T3CodeThreads.Kind, SessionState.ToolExec, "3D models: lighthouse and harbor crane", "claude-opus-5-6", 17),
            One(T3CodeThreads.Kind, SessionState.Thinking, "3D models: rowing boat", "claude-opus-5-6", 16, account: "") with { Thread = new T3Thread("t") },
            One(T3CodeThreads.Kind, null, "Texture pass", "gemini-4-hydrogen", 3),
        ];
        WatchedSubagent[] own =
        [
            One("general-purpose", SessionState.Subagent, "Compare the three checkout flows and list what differs between them", "claude-opus-5-6", 134),
            One("Explore", SessionState.ToolExec, "Find every checkout form", "claude-haiku-5-5", 12, level: 1),
            One("Explore", SessionState.Waiting, "Check how tax is rounded", "claude-haiku-5-5", 0.4, level: 1),
            One("web-fetch", SessionState.Thinking, null, null, -1),
            One("", null, null, null, 2),
        ];
        var many = Enumerable.Range(1, 14).Select(i => One("Workflow", i % 3 == 0 ? SessionState.ToolExec : SessionState.Thinking, $"review:part-{i}", "claude-sonnet-5-6", 30 - i)).ToArray();
        IReadOnlyList<WatcherCard> With(int index, WatchedSubagent[] subagents, bool accounts = false)
        {
            var colors = new Dictionary<string, uint> { [""] = ClawdColors.Coral, ["work"] = ClawdColors.Others[0] };
            return [.. WatcherArt.Samples(accounts).Take(4).Select((c, i) => c with { AccountColors = colors, Session = c.Session with { Subagents = i == index ? subagents : i == 2 ? c.Session.Subagents : [] } })];
        }
        PixelCanvas[] scenes =
        [
            Listed(With(1, delegated, accounts: true), 1, neon, 1, lit: 1),
            Listed(With(0, own), 0, frost, 1),
            Listed(With(3, own), 3, frost with { LeftSide = true }, 1),
            Listed(With(0, own), 0, neon with { Detailed = false }, 1.5f),
            Listed(With(1, many), 1, frost, 1, room: 330),
        ];
        using var sheet = new PixelCanvas(24 + scenes.Sum(c => c.Width + 24), 48 + scenes.Max(c => c.Height));
        sheet.Clear(dark ? 0xFF202020u : 0xFFE4E4E4u);
        var x = 24;
        foreach (var scene in scenes)
        {
            Blit(sheet, scene, x, 24);
            x += scene.Width + 24;
            scene.Dispose();
        }
        File.WriteAllBytes(path, Widgets.BarImage.Png(sheet.ToRgba(), sheet.Width, sheet.Height));
        AgentLog.Line($"SNAPSHOT {path}");

        PixelCanvas Listed(IReadOnlyList<WatcherCard> cards, int index, WatcherLook look, float dpi, float room = 2000, int? lit = null)
        {
            // As under a pointer that rests on the middle of the card, having come in on its bar.
            var (width, height) = WatcherArt.Box(cards.Count, look, dpi);
            using var strip = new PixelCanvas(width, height);
            var bar = WatcherArt.Rects([.. cards.Select(_ => new WatcherPose(0))], look, dpi, width, height)[index];
            WatcherPose[] poses = [.. WatcherArt.Proximities(cards.Count, index, look, dpi).Select(p => new WatcherPose(p))];
            var card = WatcherArt.Rects(poses, look, dpi, width, height)[index];
            var shift = bar.Y + bar.Height / 2 - card.Y - card.Height / 2;
            WatcherArt.Draw(strip, cards, poses, look, dpi, open: true, shift);
            var list = WatcherArt.List(cards[index], look, dpi, room, now);
            using var panel = new PixelCanvas(list.Width, list.Height);
            WatcherArt.DrawList(panel, cards[index], list, look, dpi, lit);
            var (left, top) = WatcherArt.ListAt(index, cards, poses, list, look, dpi, width, height, shift);
            int fromX = (int)Math.Min(0, MathF.Round(left)), fromY = (int)Math.Min(0, MathF.Round(top));
            var scene = new PixelCanvas(Math.Max(width, (int)left + list.Width) - fromX, Math.Max(height, (int)top + list.Height) - fromY);
            Blit(scene, strip, -fromX, -fromY);
            Blit(scene, panel, (int)MathF.Round(left) - fromX, (int)MathF.Round(top) - fromY);
            return scene;
        }
    }

    /// Draws one premultiplied canvas over another, optionally magnified (nearest pixel).
    private static unsafe void Blit(PixelCanvas target, PixelCanvas source, int left, int top, int zoom = 1)
    {
        target.Flush();
        source.Flush();
        for (var y = 0; y < source.Height * zoom; y++)
        for (var x = 0; x < source.Width * zoom; x++)
        {
            int tx = left + x, ty = top + y;
            if (tx < 0 || ty < 0 || tx >= target.Width || ty >= target.Height) continue;
            var s = source.Pixels[(y / zoom) * source.Width + x / zoom];
            var d = target.Pixels[ty * target.Width + tx];
            var inverse = 255 - (s >> 24);
            uint Channel(int shift) => Math.Min(255, ((s >> shift) & 0xFF) + (((d >> shift) & 0xFF) * inverse + 127) / 255);
            target.Pixels[ty * target.Width + tx] = (Channel(24) << 24) | (Channel(16) << 16) | (Channel(8) << 8) | Channel(0);
        }
    }

    /// Captures the real window with PrintWindow(PW_RENDERFULLCONTENT), so Mica, the title bar,
    /// and every control look as on screen, even when another window covers this one.
    /// Crops the invisible resize border with the DWM frame bounds.
    public static async Task CaptureAsync(MainWindow window, string path)
    {
        var hwnd = window.Handle();
        // An active window, like one someone is using: a bright title bar and full Mica.
        Win32.ForceForeground(hwnd);
        await Task.Delay(150);

        GridProbes.Write(window.RootElement, path.Replace(".png", "-layout.json"));

        Win32.GetWindowRect(hwnd, out var outer);
        Win32.DwmGetWindowAttribute(hwnd, Win32.DWMWA_EXTENDED_FRAME_BOUNDS, out var frame, System.Runtime.InteropServices.Marshal.SizeOf<Win32.RECT>());
        int width = outer.Width, height = outer.Height;
        var header = new Win32.BITMAPINFOHEADER
        {
            biSize = (uint)System.Runtime.InteropServices.Marshal.SizeOf<Win32.BITMAPINFOHEADER>(),
            biWidth = width,
            biHeight = -height, // top-down rows
            biPlanes = 1,
            biBitCount = 32,
        };
        var screen = Win32.GetDC(0);
        var dc = Win32.CreateCompatibleDC(screen);
        var bitmap = Win32.CreateDIBSection(dc, ref header, 0, out var bits, 0, 0);
        var old = Win32.SelectObject(dc, bitmap);
        byte[] pixels;
        int cropX = frame.Left - outer.Left, cropY = frame.Top - outer.Top;
        int cropW = Math.Min(frame.Width, width - cropX), cropH = Math.Min(frame.Height, height - cropY);
        try
        {
            if (!Win32.PrintWindow(hwnd, dc, Win32.PW_RENDERFULLCONTENT))
            {
                AgentLog.Line($"SNAPSHOT {path} failed: PrintWindow returned false");
                return;
            }
            pixels = new byte[cropW * cropH * 4];
            unsafe
            {
                var source = (byte*)bits;
                for (var y = 0; y < cropH; y++)
                    new ReadOnlySpan<byte>(source + ((y + cropY) * width + cropX) * 4, cropW * 4).CopyTo(pixels.AsSpan(y * cropW * 4));
            }
        }
        finally
        {
            Win32.SelectObject(dc, old);
            Win32.DeleteObject(bitmap);
            Win32.DeleteDC(dc);
            Win32.ReleaseDC(0, screen);
        }

        using var stream = new InMemoryRandomAccessStream();
        var encoder = await BitmapEncoder.CreateAsync(BitmapEncoder.PngEncoderId, stream);
        encoder.SetPixelData(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Ignore, (uint)cropW, (uint)cropH, 96, 96, pixels);
        await encoder.FlushAsync();
        var png = new byte[stream.Size];
        using var reader = new DataReader(stream.GetInputStreamAt(0));
        await reader.LoadAsync((uint)stream.Size);
        reader.ReadBytes(png);
        await File.WriteAllBytesAsync(path, png);
        AgentLog.Line($"SNAPSHOT {path}");
    }
}
