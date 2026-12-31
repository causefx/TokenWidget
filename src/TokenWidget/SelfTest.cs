using TokenWidget.Core.Activity;
using System.Text.Json;
using TokenWidget.Controls;
using TokenWidget.Core.Usage;
using TokenWidget.Pages;
using TokenWidget.UI;
using TokenWidget.Widgets;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace TokenWidget;

/// Self-test for agents: runs the app's real functions on a test store,
/// prints PASS or FAIL per check, and exits with code 0 or 1.
///   $env:APP_STORE="$env:TEMP\TokenWidget-self.db"; $env:APP_SEED="1"; TokenWidget.exe --selftest
/// (tools/selftest.ps1 does this.) Add a check for every story with logic.
public static partial class SelfTest
{
    public static bool Requested => Environment.GetCommandLineArgs().Contains("--selftest");

    private static int _failures, _count;

    public static async Task RunIfRequestedAsync(MainWindow window, AppModel model)
    {
        if (!Requested) return;
        if (!AppPaths.IsTestStore)
        {
            AgentLog.Line("SELFTEST refused: set APP_STORE to a file in %TEMP%");
            AgentLog.Exit(1);
        }
        await Task.Delay(500);

        // A test run never calls the API: it shows what the store holds.
        Check("a test run is offline", model.Poller.IsOffline);
        Check("the stored usage shows at launch", model.Summary is { Main.Count: 2 }, $"{model.Summary?.Main.Count ?? 0} windows");
        Check("the tray line names session and week", model.Summary?.TrayLine() == "Session 42% · Week 45%", model.Summary?.TrayLine() ?? "none");

        // Claude Code's own copy of the answer, read from a sample next to the test store (never the real .claude.json):
        // its time and numbers are kept, another account's copy is not.
        var copyFile = AppPaths.Store + ".claude.json";
        var copyAt = DateTimeOffset.UtcNow.AddMinutes(-3);
        string CopyConfig(string account) => $$"""
            {"oauthAccount":{"accountUuid":"{{account}}"},"cachedUsageUtilization":{"fetchedAtMs":{{copyAt.ToUnixTimeMilliseconds()}},"accountUuid":"a1",
             "utilization":{"five_hour":{"utilization":12,"resets_at":null},"seven_day":{"utilization":34,"resets_at":null} } } }
            """;
        File.WriteAllText(copyFile, CopyConfig("a1"));
        var claudeCopy = new ClaudeCodeUsageCache(copyFile).Read();
        File.WriteAllText(copyFile, CopyConfig("a2"));
        Core.UsageSample? otherAccount;
        using (var stream = File.OpenRead(copyFile)) otherAccount = ClaudeCodeUsageCache.Parse(stream);
        File.Delete(copyFile);
        Check("Claude Code's copy of the usage is read with its own time, and only for the signed-in account",
            claudeCopy is { } c && c.FetchedAt.ToUnixTimeMilliseconds() == copyAt.ToUnixTimeMilliseconds()
            && UsageSummary.From(UsageParser.Parse(c.Json)).TrayLine() == "Session 12% · Week 34%" && otherAccount is null);

        window.Show(SidebarPage.Usage.Id());
        await Task.Delay(300);
        var texts = Find<TextBlock>(window.RootElement).Select(t => t.Text).ToList();
        Check("the usage page shows the session ring", texts.Contains("42%") && texts.Contains("Session"));
        Check("the usage page shows the weekly ring", texts.Contains("45%") && texts.Contains("Weekly"));
        Check("the session reset counts down", texts.Any(t => t.StartsWith("Resets in 1h2", StringComparison.Ordinal)), string.Join(" | ", texts.Where(t => t.StartsWith("Resets", StringComparison.Ordinal))));
        Check("the week's shares are listed", texts.Contains("Claude Code") && texts.Contains("68%"));
        var shareBar = Find<Grid>(window.RootElement).FirstOrDefault(g => g.Name == "ShareBar");
        var shareSegments = shareBar is null ? [] : Find<Microsoft.UI.Xaml.Shapes.Rectangle>(shareBar).Where(r => r.Tag is string).ToList();
        var breakdown = model.Summary?.Breakdown ?? [];
        Check("the week's shares split one bar, the largest first and darkest",
            breakdown.Count > 1 && shareSegments.Count == breakdown.Count(b => b.Percent > 0)
            && (string)shareSegments[0].Tag == breakdown.MaxBy(b => b.Percent)!.Key && shareSegments[0].Opacity > shareSegments[^1].Opacity,
            $"{shareSegments.Count} segments");
        // The steady pace: the ring's mark turned to where usage would be by now.
        var firstCard = Find<MetricCard>(window.RootElement).First();
        var paceLayer = Find<Grid>(firstCard).FirstOrDefault(g => g.Name == "PaceLayer");
        var expected = model.Summary?.Main[0].Pacing(model.Now)?.ExpectedUsage;
        Check("the session ring marks the steady pace", expected is { } ex && paceLayer is { Visibility: Visibility.Visible, RenderTransform: RotateTransform paceTurn }
            && Math.Abs(paceTurn.Angle - 3.6 * ex) < 0.01, $"{expected:0.#}% expected");
        Check("extra usage says why it is off", texts.Any(t => t.Contains("no credits left", StringComparison.Ordinal)));
        Check("the status line says when it was checked", texts.Any(t => t.Contains("Updated 2 min ago", StringComparison.Ordinal)), model.StatusLine);

        // An error keeps the last good numbers on screen and says what to do.
        var good = model.State;
        model.State = good with { Error = UsageErrorKind.TokenExpired, ErrorMessage = "expired" };
        await Task.Delay(200);
        var bar = Find<InfoBar>(window.RootElement).FirstOrDefault();
        Check("an expired sign-in opens the warning", bar is { IsOpen: true, Title: "Sign-in expired" });
        Check("the warning says how to fix it", bar?.Message?.Contains("Open Claude Code", StringComparison.Ordinal) == true);
        Check("the numbers stay during an error", Find<TextBlock>(window.RootElement).Any(t => t.Text == "42%"));
        // Paused by Anthropic with Claude Code's copy on screen: the bar keeps the retry time and says whose numbers they are.
        model.State = good with { Error = UsageErrorKind.RateLimited, ErrorMessage = "slow down", RetryAt = DateTimeOffset.Now.AddMinutes(30), FromClaudeCode = true };
        await Task.Delay(200);
        Check("a pause shows Claude Code's numbers as Claude Code's, with the next try",
            bar is { IsOpen: true, Title: "Paused" } && bar.Message.Contains("Next try", StringComparison.Ordinal)
            && bar.Message.Contains("Claude Code's own check", StringComparison.Ordinal), bar?.Message ?? "");
        model.State = good;
        await Task.Delay(200);
        Check("the warning closes when usage is back", bar?.IsOpen == false);

        // Limits used too fast say when they run out, the same everywhere; calm ones say nothing.
        List<string> Shown(string name) => Find<MetricCard>(window.RootElement).SelectMany(Find<TextBlock>)
            .Where(t => t.Name == name && t.Parent is FrameworkElement { Visibility: Visibility.Visible }).Select(t => t.Text).ToList();
        Check("a calm limit says nothing about running out", Shown("RunOutText").Count == 0
            && ActivityPage.Pace(model.Summary!.Session!, model.Now) == "At this pace you stay under the limit");
        model.State = good with { Usage = UsageParser.Parse(SeedData.Json("hot", DateTimeOffset.UtcNow)) };
        await Task.Delay(200);
        var hot = model.Summary!;
        var runOuts = hot.Main.Select(m => m.RunOut(model.Now, UsageColors.Of(m))).ToList();
        Check("a limit used too fast says when it runs out and what a pause does, by its ring", runOuts.All(r => r is not null)
            && Shown("RunOutText").SequenceEqual(runOuts.Select(r => r!.Text(model.Now)))
            && Shown("PauseText").SequenceEqual(runOuts.Select(r => r!.PauseText(model.Now))), string.Join(" | ", Shown("RunOutText").Concat(Shown("PauseText"))));
        var hotRows = Find<MetricRow>(window.RootElement).SelectMany(Find<TextBlock>).Where(t => t.Name == "DetailText" && t.Text.Contains("\nRuns out around", StringComparison.Ordinal)).ToList();
        Check("so does a model's weekly limit, and only the one that runs out", hotRows.Count == 1, $"{hotRows.Count}: {hotRows.FirstOrDefault()?.Text.Replace('\n', '/')}");
        Check("Activity says the same time", ActivityPage.Pace(hot.Session!, model.Now) == $"{runOuts[0]!.Text(model.Now)} at this pace", ActivityPage.Pace(hot.Session!, model.Now));
        var hotTip = hot.TrayTip("Claude", model.Now, UsageColors.Of);
        Check("the tray tip says it, in the length Windows shows", hotTip.Contains($"Session runs out {runOuts[0]!.When(model.Now)}", StringComparison.Ordinal)
            && hotTip.Contains($"Week runs out {runOuts[1]!.When(model.Now)}", StringComparison.Ordinal) && hotTip.Length <= UsageSummary.TrayTipLength, hotTip.Replace("\n", " / ", StringComparison.Ordinal));
        Check("the widget says it at every size", Enum.GetValues<CardSize>().All(size =>
            WidgetCards.Build(model.State, size, model.Now).Split("Runs out around").Length == 3 && !WidgetCards.Build(good, size, model.Now).Contains("Runs out around", StringComparison.Ordinal)));
        model.State = good;
        await Task.Delay(200);

        // The widget card the board would get, for every size.
        foreach (var size in Enum.GetValues<CardSize>())
        {
            var json = WidgetCards.Build(model.State, size, DateTimeOffset.Now);
            var ok = false;
            try
            {
                using var doc = JsonDocument.Parse(json);
                ok = doc.RootElement.GetProperty("type").GetString() == "AdaptiveCard" && json.Contains("42%") && json.Contains("data:image/png;base64,");
            }
            catch (JsonException) { }
            Check($"the {size.ToString().ToLowerInvariant()} widget card shows the session", ok, $"{json.Length} chars");
        }
        Check("the large card has refresh and open actions",
            WidgetCards.Build(model.State, CardSize.Large, DateTimeOffset.Now) is var large && large.Contains("\"verb\":\"refresh\"") && large.Contains("\"verb\":\"open\""));
        var empty = WidgetCards.Build(UsageState.Empty with { Error = UsageErrorKind.NoCredentials }, CardSize.Medium, DateTimeOffset.Now);
        Check("a widget with no sign-in says how to sign in", empty.Contains("/login"));

        await CheckAccountsAsync(window, model);

        // The taskbar: the numbers it shows, the tray icon drawn from them, and a label that fits.
        var items = TaskbarArt.Items(model.Summary);
        Check("the taskbar shows session and week", items.Select(i => $"{i.Caption} {i.Value}").SequenceEqual(["Session 42%", "Week 45%"]),
            string.Join(", ", items.Select(i => $"{i.Caption} {i.Value}")));
        var palette = new TaskbarPalette(true, 0xFF99C9FF);
        Check("a high number turns the critical color", palette.Value(Severity.Critical) == palette.Critical && palette.Value(Severity.Normal) == palette.Text);
        unsafe
        {
            using var glyph = TaskbarArt.TrayGlyph(42, 42, Severity.Normal, palette, 16);
            var ink = 0;
            for (var i = 0; i < 16 * 16; i++) if (glyph.Pixels[i] >> 24 > 128) ink++;
            var icon = glyph.ToIcon();
            Check("the tray icon draws the session number", ink > 30 && icon != 0, $"{ink} pixels");
            if (icon != 0) DestroyIcon(icon);
        }
        using (var flat = TaskbarArt.Label(items, palette, vertical: false, 1, 48, hover: false))
        using (var side = TaskbarArt.Label(items, palette, vertical: true, 1, 48, hover: false))
        {
            Check("the label fits a horizontal taskbar", flat.Height <= 44 && flat.Width > flat.Height, $"{flat.Width}x{flat.Height}");
            Check("the label stacks inside a vertical taskbar", side.Width <= 48 && side.Height > flat.Height, $"{side.Width}x{side.Height}");
        }
        {
            // Explorer raises the taskbar without its owned windows now and then: the label would stay under it.
            var (fell, back) = TaskbarLabel.OrderCheck();
            Check("a label left under the taskbar lifts itself back over it", fell && back, $"fell {fell}, back {back}");
        }

        // Every label style, at every text size, fits the taskbar at 100 % and 150 %.
        var misfits = new List<string>();
        foreach (var style in Enum.GetValues<LabelStyle>())
            foreach (var size in new[] { 0.9f, 1f, 1.15f })
                foreach (var scale in new[] { 1f, 1.5f })
                foreach (var plate in new[] { false, true })
                foreach (var names in new[] { LabelNames.Full, LabelNames.None })
                foreach (var mascot in new[] { false, true })
                foreach (var accounts in new[] { 1, 2 })
                {
                    // Two accounts side by side: each with his Clawd, or a dot without.
                    var look = new LabelLook(style, size, LabelShow.Both, names, plate) { Mascot = mascot };
                    var styled = TaskbarArt.Items(model.Summary, look);
                    IReadOnlyList<LabelGroup> groups = accounts == 1 ? [new LabelGroup(styled, mascot ? new ClawdShown(MascotMood.Calm, null) : null)]
                        : [new LabelGroup(styled, mascot ? new ClawdShown(MascotMood.Calm, null) : null, mascot ? null : ClawdColors.Coral),
                           new LabelGroup(styled, mascot ? new ClawdShown(MascotMood.Working, ClawdColors.Others[0]) : null, mascot ? null : ClawdColors.Others[0], "work")];
                    using var flatLabel = TaskbarArt.Label(groups, palette, vertical: false, scale, 48 * scale, hover: false, look, poses: null);
                    using var sideLabel = TaskbarArt.Label(groups, palette, vertical: true, scale, 48 * scale, hover: false, look, poses: null);
                    if (flatLabel.Height > 44 * scale || sideLabel.Width > 48 * scale)
                        misfits.Add($"{style} {size} @{scale} {names}{(plate ? " plate" : "")}{(mascot ? " Clawd" : "")} x{accounts}: {flatLabel.Width}x{flatLabel.Height}, {sideLabel.Width}x{sideLabel.Height}");
                }
        Check("every label style fits the taskbar", misfits.Count == 0, string.Join("; ", misfits));
        var sessionOnly = TaskbarArt.Items(model.Summary, LabelLook.Default with { Show = LabelShow.Session, Names = LabelNames.Short });
        var unnamed = TaskbarArt.Items(model.Summary, LabelLook.Default with { Names = LabelNames.None });
        Check("the label shows what Settings asks for", sessionOnly is [{ Caption: "5h", Value: "42%" }] && unnamed.Count == 2 && unnamed.All(i => i.Caption == ""),
            string.Join(", ", sessionOnly.Select(i => $"{i.Caption} {i.Value}")));
        Check("rings are the default label style", LabelLook.Current.Style == LabelStyle.Rings);

        // Clawd: every mood's loop loads, starts on the shared pose, and lands in the label's slot.
        var clips = Enum.GetValues<MascotMood>().Select(m => (Mood: m, Clip: MascotArt.Clip(m))).ToList();
        Check("Clawd's sprite sheets load for every mood", MascotArt.Available && clips.All(c => c.Clip.Frames >= 24 && c.Clip.Still < c.Clip.Frames),
            string.Join(", ", clips.Select(c => $"{c.Mood} {c.Clip.Frames}/{c.Clip.Still}")));
        {
            using var withClawd = TaskbarArt.Label(items, palette, vertical: false, 1, 48, hover: false, LabelLook.Default with { Mascot = true }, out MascotSlot? slot);
            using var without = TaskbarArt.Label(items, palette, vertical: false, 1, 48, hover: false);
            var frame = slot is { } at ? MascotArt.Frame(MascotMood.Panic, MascotArt.Clip(MascotMood.Panic).Still, at.Height) : null;
            var ink = frame?.Count(p => p >> 24 > 200) ?? 0;
            Check("Clawd gets a slot before the numbers without making the label taller",
                slot is { X: >= 0, Y: >= 0 } s && s.X + s.Width <= withClawd.Width && s.Y + s.Height <= withClawd.Height
                && withClawd.Height == without.Height && withClawd.Width > without.Width && ink > 100,
                $"{slot} in {withClawd.Width}x{withClawd.Height}, {ink} pixels of ink");
        }
        {
            // Two accounts side by side: each group his Clawd before his own numbers, one after the other.
            var two = LabelLook.Default with { Mascot = true };
            IReadOnlyList<LabelGroup> groups = [new LabelGroup(items, new ClawdShown(MascotMood.Calm, null)), new LabelGroup(items, new ClawdShown(MascotMood.Working, ClawdColors.Others[0]), Account: "work")];
            using var flatTwo = TaskbarArt.Label(groups, palette, vertical: false, 1, 48, hover: false, two, out IReadOnlyList<GroupPlace> flatPlaces);
            using var sideTwo = TaskbarArt.Label(groups, palette, vertical: true, 1, 48, hover: false, two, out IReadOnlyList<GroupPlace> sidePlaces);
            using var one = TaskbarArt.Label(items, palette, vertical: false, 1, 48, hover: false, two);
            Check("two accounts stand side by side on a bottom taskbar and stack on a side one, each Clawd before his numbers, the label no taller",
                flatPlaces is [{ Clawd: { } a } p1, { Clawd: { } b } q] && q.From >= p1.To && a.X >= p1.From && a.X + a.Width <= p1.To && b.X >= q.From && b.X + b.Width <= q.To
                && a.Y == b.Y && flatTwo.Height == one.Height && flatTwo.Width > one.Width * 3 / 2
                && sidePlaces is [{ Clawd: { } c1 } v, { Clawd: { } dd } w1] && w1.From >= v.To && c1.Y >= v.From && dd.Y >= w1.From && sideTwo.Width <= 48,
                $"{string.Join(" ", flatPlaces)} | {string.Join(" ", sidePlaces)}, {flatTwo.Width} against {one.Width}");
            // Without Clawd, a dot in each account's color tells them apart.
            static int Dots(PixelCanvas art, uint color) => art.ToRgba().Chunk(4).Count(px => px[3] > 200 && Math.Abs(px[0] - (int)(color >> 16 & 0xFF)) < 12 && Math.Abs(px[1] - (int)(color >> 8 & 0xFF)) < 12 && Math.Abs(px[2] - (int)(color & 0xFF)) < 12);
            using var dotted = TaskbarArt.Label([new LabelGroup(items, Marker: ClawdColors.Coral), new LabelGroup(items, Marker: ClawdColors.Others[0], Account: "work")],
                palette, vertical: false, 1, 48, hover: false, LabelLook.Default, poses: null);
            Check("without Clawd, each account's numbers start with a dot in its color",
                Dots(dotted, ClawdColors.Coral) >= 20 && Dots(dotted, ClawdColors.Others[0]) >= 20, $"{Dots(dotted, ClawdColors.Coral)} coral, {Dots(dotted, ClawdColors.Others[0])} blue");
        }
        {
            // Taking turns: the outgoing account slides out as the next slides in, each aligned to the
            // taskbar's end, and a finished slide leaves the next one where the first was.
            var (startX, startY) = TaskbarArt.TurnOffset(120, 40, 100, 40, 0, incoming: false, vertical: false);
            var (halfOutX, _) = TaskbarArt.TurnOffset(120, 40, 100, 40, 0.5, incoming: false, vertical: false);
            var (halfInX, _) = TaskbarArt.TurnOffset(120, 40, 80, 40, 0.5, incoming: true, vertical: false);
            var (endX, _) = TaskbarArt.TurnOffset(120, 40, 80, 40, 1, incoming: true, vertical: false);
            var (_, sideEndY) = TaskbarArt.TurnOffset(40, 120, 40, 90, 1, incoming: true, vertical: true);
            var (_, sideHalfY) = TaskbarArt.TurnOffset(40, 120, 40, 90, 0.5, incoming: true, vertical: true);
            Check("taking turns slides the next account in from the far side, each ending flush with the taskbar's end",
                startX == 20 && startY == 0 && halfOutX < startX && halfInX > endX && endX == 40 && sideEndY == 30 && sideHalfY > sideEndY,
                $"{startX},{halfOutX} in {halfInX},{endX}; side {sideHalfY},{sideEndY}");
        }
        {
            // Recolored: his coral body takes the color; the eyes, the red "!" and the bell keep theirs.
            static (int Coral, int Blue, int Red, int Yellow, int Dark) Count(uint[]? frame)
            {
                int coral = 0, blue = 0, red = 0, yellow = 0, dark = 0;
                foreach (var p in frame ?? [])
                {
                    if (p >> 24 < 200) continue;
                    var (h, s, l) = MascotArt.HslOf(p);
                    if (l < 0.2f) dark++;
                    else if (s > 0.85f && (h < 8 || h > 352)) red++;
                    else if (s > 0.85f && h is > 40 and < 60) yellow++;
                    else if (s > 0.3f && MascotArt.CoralDistance(h) <= 20) coral++;
                    else if (s > 0.3f && h is > 200 and < 230) blue++;
                }
                return (coral, blue, red, yellow, dark);
            }
            var blue = ClawdColors.Others[0];
            var (calm, calmBlue) = (Count(MascotArt.Frame(MascotMood.Calm, 0, 96)), Count(MascotArt.Frame(MascotMood.Calm, 0, 96, blue)));
            var panicStill = MascotArt.Clip(MascotMood.Panic).Still;
            var (panic, panicBlue) = (Count(MascotArt.Frame(MascotMood.Panic, panicStill, 96)), Count(MascotArt.Frame(MascotMood.Panic, panicStill, 96, blue)));
            var bellStill = MascotArt.Clip(MascotMood.Approval).Still;
            var (bell, bellBlue) = (Count(MascotArt.Frame(MascotMood.Approval, bellStill, 96)), Count(MascotArt.Frame(MascotMood.Approval, bellStill, 96, blue)));
            // Any pick stays readable: the body never gets as dark as his eyes nor as light as his bubbles.
            var original = MascotArt.Frame(MascotMood.Calm, 0, 96)!;
            var unreadable = new List<string>();
            foreach (var pick in new uint[] { 0x000000, 0x14213D, 0xFFFFFF, 0xFFFF00 })
            {
                var tinted = MascotArt.Frame(MascotMood.Calm, 0, 96, pick)!;
                float body = 0, eyes = 0;
                int bodyCount = 0, eyeCount = 0;
                for (var i = 0; i < original.Length; i++)
                {
                    if (original[i] >> 24 < 200) continue;
                    var (h, s, l) = MascotArt.HslOf(original[i]);
                    if (l < 0.2f) { eyes += MascotArt.HslOf(tinted[i]).L; eyeCount++; }
                    else if (s > 0.3f && MascotArt.CoralDistance(h) <= 20) { body += MascotArt.HslOf(tinted[i]).L; bodyCount++; }
                }
                body /= Math.Max(1, bodyCount);
                eyes /= Math.Max(1, eyeCount);
                if (body - eyes < 0.2f || body > 0.8f) unreadable.Add($"{UsageColors.Hex(pick)}: body {body:0.00}, eyes {eyes:0.00}");
            }
            Check("Clawd in black, navy, white or yellow keeps his eyes and bubbles readable", unreadable.Count == 0, string.Join("; ", unreadable));
            Check("Clawd in another color: his body changes, his eyes, the red '!' and the bell stay",
                calm.Coral > 1000 && calmBlue.Coral < calm.Coral / 50 && calmBlue.Blue > calm.Coral * 9 / 10 && calmBlue.Dark == calm.Dark
                && panic.Red > 20 && panicBlue.Red == panic.Red && bell.Yellow > 20 && bellBlue.Yellow == bell.Yellow,
                $"calm {calm} -> {calmBlue}; panic {panic} -> {panicBlue}; bell {bell} -> {bellBlue}");
        }
        Check("Clawd's mood follows the usage", App.MoodOf(model) is MascotMood.Calm or MascotMood.Working
            && MascotRules.Mood(false, 100, Severity.Critical, ClaudeCodeState.Working) == MascotMood.Sleeping
            && MascotRules.Mood(false, 90, Severity.Critical, ClaudeCodeState.Idle) == MascotMood.Panic, App.MoodOf(model).ToString());
        Check("Clawd still shows Claude Code at work or waiting for you near a limit",
            MascotRules.Mood(false, 70, Severity.Warning, ClaudeCodeState.Working) == MascotMood.WorkingSweating
            && MascotRules.Mood(false, 90, Severity.Critical, ClaudeCodeState.Working) == MascotMood.WorkingPanic
            && MascotRules.Mood(false, 70, Severity.Warning, ClaudeCodeState.YourTurn) == MascotMood.YourTurnSweating
            && MascotRules.Mood(false, 90, Severity.Critical, ClaudeCodeState.YourTurn) == MascotMood.YourTurnPanic);
        {
            var was = model.ClaudeCode;
            model.ClaudeCode = ClaudeCodeState.YourTurn;
            var turn = App.MoodOf(model);
            model.ClaudeCode = ClaudeCodeState.NeedsApproval;
            var asking = App.MoodOf(model);
            model.ClaudeCode = was;
            Check("Clawd waves when it's your turn and rings when Claude Code needs approval",
                turn == MascotMood.YourTurn && asking == MascotMood.Approval, $"{turn}, {asking}");
        }
        var weekOnlyPlan = model.Summary! with { Main = [.. model.Summary!.Main.Where(m => m.Id != "session")] };
        Check("session only on a plan without a session still shows the week",
            TaskbarArt.Items(weekOnlyPlan, LabelLook.Default with { Show = LabelShow.Session }) is [{ Caption: "Week" }]);

        // Usage colors: the levels move every severity together, presets reach the taskbar and the
        // window's brushes, pale colors darken on light surfaces, and custom colors are saved.
        Prefs.Current.WarningPercent = 40;
        var lowered = TaskbarArt.Items(model.Summary);
        Check("a lower warning level warns sooner everywhere",
            lowered[0].Severity == Severity.Warning && WidgetCards.ColorFor(42) == BarImage.Amber && UsageColors.Of(model.Summary!.Main[0]) == Severity.Warning,
            $"{lowered[0].Severity}, widget {WidgetCards.ColorFor(42)}");
        Prefs.Current.WarningPercent = 60;
        Check("the default levels are 60 and 85", UsageColors.Thresholds == UsageThresholds.Default);

        var neon = UsageColors.Presets.First(p => p.Id == "neon");
        var mono = UsageColors.Presets.First(p => p.Id == "monochrome");
        var neonBar = TaskbarPalette.For(false, neon);
        Check("a preset colors the taskbar", neonBar.Fill(Severity.Normal) != TaskbarPalette.For(false, UsageColors.Presets[0]).Fill(Severity.Normal)
            && UsageColors.Contrast(neonBar.Value(Severity.Warning) & 0xFFFFFF, UsageColors.TaskbarLight) >= UsageColors.TextContrast);
        var monoWarning = UsageColors.Resolve(mono, Severity.Warning, UsageColors.CardLight);
        var monoCritical = UsageColors.Resolve(mono, Severity.Critical, UsageColors.CardLight);
        Check("pale colors darken on a light surface", UsageColors.Contrast(monoCritical, UsageColors.CardLight) >= 3
            && UsageColors.Contrast(monoCritical, UsageColors.CardLight) > UsageColors.Contrast(monoWarning, UsageColors.CardLight)
            && UsageColors.Contrast(UsageColors.Resolve(neon, Severity.Warning, UsageColors.CardLight), UsageColors.CardLight) >= 3);

        var lightTheme = (ResourceDictionary)Application.Current.Resources.ThemeDictionaries["Light"];
        var windowsBrush = lightTheme["UsageNormalBrush"];
        Prefs.Current.UsageColors = "neon";
        UsageColors.Apply();
        var neonBrush = lightTheme["UsageNormalBrush"] as SolidColorBrush;
        Prefs.Current.UsageColors = UsageColors.WindowsId;
        UsageColors.Apply();
        Check("a preset swaps the window's brushes and Windows brings them back",
            neonBrush?.Color == UsageColors.ToColor(UsageColors.Resolve(neon, Severity.Normal, UsageColors.CardLight)) && ReferenceEquals(lightTheme["UsageNormalBrush"], windowsBrush));

        Prefs.Current.CustomColors = ["#112233", "#445566", "#778899"];
        var saved = JsonSerializer.Deserialize(JsonSerializer.Serialize(Prefs.Current, AppJson.Default.Prefs), AppJson.Default.Prefs);
        Check("custom colors are saved", saved?.CustomColors?.SequenceEqual(["#112233", "#445566", "#778899"]) == true
            && UsageColors.Custom == new UsageColorSet(0x112233, 0x445566, 0x778899));
        Prefs.Current.CustomColors = null;

        // The background of rings and bars: one picked color for the window, the taskbar, the tray and
        // the widget, kept across presets, and Windows' gray back after a reset. Activity keeps its own.
        var windowsTrack = lightTheme["UsageTrackBrush"];
        string[] trackKeys = ["UsageTrackBrush", "UsageBarTrackBrush"];
        string[] activityKeys = ["ActivityTrackBrush", "ActivityCellTrackBrush", "ActivityBarBrush"];
        var windowsTracks = trackKeys.Select(k => lightTheme[k]).ToArray();
        var windowsActivity = activityKeys.Select(k => lightTheme[k]).ToArray();
        var grayTrack = TaskbarPalette.For(true, neon).Track;
        Prefs.Current.TrackColor = "#3A2B1C";
        Prefs.Current.UsageColors = "neon";
        UsageColors.Apply();
        var trackBrush = lightTheme["UsageTrackBrush"] as SolidColorBrush;
        var allTracks = trackKeys.All(k => (lightTheme[k] as SolidColorBrush)?.Color == UsageColors.ToColor(0x3A2B1C));
        var activityApart = activityKeys.Take(2).Select(k => lightTheme[k]).SequenceEqual(windowsActivity.Take(2));
        var savedTrack = JsonSerializer.Deserialize(JsonSerializer.Serialize(Prefs.Current, AppJson.Default.Prefs), AppJson.Default.Prefs)?.TrackColor;
        Check("a picked background reaches the window, the taskbar, the tray and the widget",
            trackBrush?.Color == UsageColors.ToColor(0x3A2B1C) && allTracks && TaskbarPalette.For(true, neon).Track == 0xFF3A2B1Cu
            && TaskbarPalette.For(false, UsageColors.Presets[0]).Track == 0xFF3A2B1Cu && WidgetCards.TrackColor() == new BarImage.Rgba(0x3A, 0x2B, 0x1C, 255)
            && savedTrack == "#3A2B1C" && grayTrack == 0x40FFFFFFu,
            $"brush {trackBrush?.Color}, taskbar {TaskbarPalette.For(true, neon).Track:X8}, saved {savedTrack}");
        Check("the ring and bar background leaves the Activity charts alone", activityApart);
        Check("Activity's bars follow the normal usage color until one is picked",
            ReferenceEquals(lightTheme["ActivityBarBrush"], lightTheme["UsageNormalBrush"]));
        Prefs.Current.TrackColor = null;
        Prefs.Current.UsageColors = UsageColors.WindowsId;
        UsageColors.Apply();
        Check("resetting the background brings back Windows' gray",
            ReferenceEquals(lightTheme["UsageTrackBrush"], windowsTrack) && trackKeys.Select(k => lightTheme[k]).SequenceEqual(windowsTracks) && TaskbarPalette.For(true, neon).Track == grayTrack && WidgetCards.TrackColor() == BarImage.Track);

        // Activity colors: their own bars and background, which move nothing else, and a reset each.
        var ringsBefore = trackKeys.Concat(["UsageNormalBrush"]).Select(k => lightTheme[k]).ToArray();
        Prefs.Current.ActivityColor = "#FFE066";
        Prefs.Current.ActivityTrackColor = "#1C2B3A";
        UsageColors.Apply();
        var barsBrush = lightTheme["ActivityBarBrush"] as SolidColorBrush;
        var darkTheme = (ResourceDictionary)Application.Current.Resources.ThemeDictionaries["Dark"];
        var savedActivity = JsonSerializer.Deserialize(JsonSerializer.Serialize(Prefs.Current, AppJson.Default.Prefs), AppJson.Default.Prefs);
        Check("picked Activity colors reach the charts and stand out on each theme",
            barsBrush?.Color == UsageColors.ToColor(UsageColors.ActivityOn(UsageColors.CardLight))
            && UsageColors.Contrast(UsageColors.ActivityOn(UsageColors.CardLight), UsageColors.CardLight) >= UsageColors.GraphicContrast
            && (darkTheme["ActivityBarBrush"] as SolidColorBrush)?.Color == UsageColors.ToColor(0xFFE066)
            && activityKeys.Take(2).All(k => (lightTheme[k] as SolidColorBrush)?.Color == UsageColors.ToColor(0x1C2B3A))
            && savedActivity?.ActivityColor == "#FFE066" && savedActivity.ActivityTrackColor == "#1C2B3A",
            $"bars {barsBrush?.Color}");
        Check("Activity colors leave the rings, the bars and the usage colors alone",
            trackKeys.Concat(["UsageNormalBrush"]).Select(k => lightTheme[k]).SequenceEqual(ringsBefore) && TaskbarPalette.For(true, neon).Track == grayTrack);
        Prefs.Current.ActivityColor = null;
        Prefs.Current.ActivityTrackColor = null;
        UsageColors.Apply();
        Check("resetting Activity colors brings back the usage color and Windows' gray",
            activityKeys.Take(2).Select(k => lightTheme[k]).SequenceEqual(windowsActivity.Take(2)) && ReferenceEquals(lightTheme["ActivityBarBrush"], lightTheme["UsageNormalBrush"]));

        // A picked accent: shades text can sit on, the same color everywhere, and saved.
        var presetsKept = Theme.All.Where(a => a.Base is not null).All(a =>
        {
            var c = UsageColors.Rgb(a.Base!.Value.R, a.Base.Value.G, a.Base.Value.B);
            var shades = Theme.Shades(a.Base.Value);
            return shades.Dark1 == UsageColors.ToColor(UsageColors.Mix(c, 0x000000, 0.15)) && shades.Dark2 == UsageColors.ToColor(UsageColors.Mix(c, 0x000000, 0.35))
                && shades.Light2 == UsageColors.ToColor(UsageColors.Mix(c, 0xFFFFFF, 0.5)) && shades.Light3 == UsageColors.ToColor(UsageColors.Mix(c, 0xFFFFFF, 0.7));
        });
        Check("the accent presets keep their shades", presetsKept);
        uint Rgb(Windows.UI.Color c) => UsageColors.Rgb(c.R, c.G, c.B);
        var readable = new[] { 0xFFFF00u, 0xFFFFFFu, 0x000040u, 0x7FFFD4u }.All(pick =>
        {
            var shades = Theme.Shades(UsageColors.ToColor(pick));
            return UsageColors.Contrast(Rgb(shades.Dark1), 0xFFFFFF) >= UsageColors.TextContrast
                && UsageColors.Contrast(Rgb(shades.Dark2), Theme.WindowLight) >= UsageColors.TextContrast
                && UsageColors.Contrast(Rgb(shades.Light2), 0x000000) >= UsageColors.TextContrast
                && UsageColors.Contrast(Rgb(shades.Light3), Theme.WindowDark) >= UsageColors.TextContrast;
        });
        Check("a picked accent keeps text readable on buttons and as links, even yellow, white or navy", readable);
        var accentWas = Prefs.Current.Accent;
        Prefs.Current.AccentColor = "#E8C547";
        Prefs.Current.Accent = Theme.CustomId;
        Theme.ApplyAccent(Theme.CustomId);
        var dark1 = Application.Current.Resources["SystemAccentColorDark1"] is Windows.UI.Color d1 ? Rgb(d1) : 0u;
        var light2 = Application.Current.Resources["SystemAccentColorLight2"] is Windows.UI.Color l2 ? Rgb(l2) : 0u;
        var savedAccent = JsonSerializer.Deserialize(JsonSerializer.Serialize(Prefs.Current, AppJson.Default.Prefs), AppJson.Default.Prefs);
        Check("a picked accent reaches the window and the Windows usage colors, and is saved",
            Environment.GetEnvironmentVariable("APP_ACCENT") is not null
            || (dark1 == UsageColors.AccentShade(false) && light2 == UsageColors.AccentShade(true) && dark1 != 0
                && Theme.Choices.Any(a => a.Id == Theme.CustomId) && savedAccent?.AccentColor == "#E8C547" && savedAccent.Accent == Theme.CustomId),
            $"dark1 {UsageColors.Hex(dark1)} vs {UsageColors.Hex(UsageColors.AccentShade(false))}, light2 {UsageColors.Hex(light2)} vs {UsageColors.Hex(UsageColors.AccentShade(true))}");
        Prefs.Current.Accent = accentWas;
        Prefs.Current.AccentColor = null;
        Theme.ApplyAccent(Theme.CurrentId);
        Check("'Custom' accent shows only once a color is picked", Theme.Choices.All(a => a.Id != Theme.CustomId));

        // Every page opens, and every command in a command bar has a label and a shortcut.
        foreach (var page in Enum.GetValues<SidebarPage>())
        {
            window.Show(page.Id());
            await Task.Delay(200);
            Check($"page {page.Id()} shows its title", Find<TextBlock>(window.RootElement).Any(t => t.Text == page.Title()));
        }
        foreach (var button in Find<AppBarButton>(window.RootElement))
        {
            var shortcut = button.KeyboardAccelerators.Count > 0 || !string.IsNullOrEmpty(button.KeyboardAcceleratorTextOverride);
            Check($"command '{button.Label}' has a label and a shortcut", !string.IsNullOrEmpty(button.Label) && shortcut);
        }
        // Activity: the seeded Claude Code logs, never the real ones, read once per answer.
        await App.Activity.ScanAsync();
        window.Show(SidebarPage.Activity.Id());
        await Task.Delay(500);
        var activity = model.Activity;
        Check("a test run reads the seeded session logs, not the real ones",
            ActivityService.Folders is [var (seeded, seededFor)] && seededFor == ClaudeAccount.DefaultId
            && seeded == ActivityService.SeedProjectsFolder && seeded.StartsWith(Path.GetTempPath(), StringComparison.OrdinalIgnoreCase));
        Check("each answer counts once though the log writes it twice", activity?.Answers == SeedData.SeededAnswers && SeedData.SeededAnswers > 0,
            $"{activity?.Answers} of {SeedData.SeededAnswers}");
        Check("two sessions are running, the web app's the longest",
            activity?.Active.Count == 2 && activity.Active[0].Project.EndsWith("web-app", StringComparison.Ordinal), $"{activity?.Active.Count}");
        var costText = Find<TextBlock>(window.RootElement).FirstOrDefault(x => x.Name == "CostText")?.Text;
        Check("Activity shows today's cost at API prices", activity is { TodayCost: > 0 } && costText == Core.Activity.ActivityReport.Money(activity.TodayCost), costText ?? "none");
        // The seeded sessions reach back 280 minutes: in the first hours after midnight, some of the
        // three projects' answers are yesterday's.
        Check("today's projects rank by cost", activity?.TodayProjects is { Count: <= 3 } p
            && (p.Count == 3 || DateTime.Now.TimeOfDay < TimeSpan.FromMinutes(285))
            && Enumerable.Range(1, Math.Max(0, p.Count - 1)).All(i => p[i - 1].Cost >= p[i].Cost), $"{activity?.TodayProjects.Count} project(s)");
        var yearChart = Find<ActivityChart>(window.RootElement).FirstOrDefault(c => c.Name == "YearChart");
        var days = activity?.Year.Count(v => v is not null) ?? -1;
        var cells = yearChart is null ? 0 : Find<Microsoft.UI.Xaml.Shapes.Rectangle>(yearChart).Count(r => r.Tag as string != ActivityChart.LegendTag);
        Check("the year chart has a cell for every day up to today", cells == days, $"{cells} cells, {days} days");
        var yearLabels = yearChart is null ? [] : Find<TextBlock>(yearChart).Select(t => t.Text).ToList();
        var months = System.Globalization.CultureInfo.CurrentCulture.DateTimeFormat.AbbreviatedMonthNames;
        Check("the year chart names its months and weekdays, with a Less / More legend",
            yearLabels.Count(t => months.Contains(t)) >= 10 && yearLabels.Contains("Less") && yearLabels.Contains("More")
            && yearChart is not null && Find<Microsoft.UI.Xaml.Shapes.Rectangle>(yearChart).Count(r => r.Tag as string == ActivityChart.LegendTag) == 5,
            string.Join(" ", yearLabels));
        var streak = activity?.Streak;
        var streakText = Find<TextBlock>(window.RootElement).FirstOrDefault(x => x.Name == "StreakText")?.Text ?? "";
        Check("Activity shows the streak of days with answers", streak is { Current: > 0 } && streakText.Contains($"{streak.Current} days", StringComparison.Ordinal), streakText);
        var answersText = Find<TextBlock>(window.RootElement).FirstOrDefault(x => x.Name == "AnswersText")?.Text;
        Check("Activity counts today's answers", activity is { TodayAnswers: > 0 } && answersText == activity.TodayAnswers.ToString("N0", System.Globalization.CultureInfo.CurrentCulture), answersText ?? "none");
        var costBars = Find<Grid>(window.RootElement).Count(g => g.Name == "CostBar");
        Check("each priced model today has a cost bar", activity is not null && costBars == activity.TodayModels.Count(m => m.Cost > 0), $"{costBars} bars");
        var limits = Find<LimitStat>(window.RootElement).Where(l => l.Visibility == Visibility.Visible).ToList();
        Check("Activity shows the session and weekly limits in short", model.Summary?.Session is null || limits.Count == 2, $"{limits.Count}");
        Check("the limits in short mark the steady pace", limits.Count > 0 && limits.All(l =>
            Find<Microsoft.UI.Xaml.Shapes.Rectangle>(l).Any(r => r.Name == "PaceTick" && r.Visibility == Visibility.Visible && r.ActualWidth > 0)), $"{limits.Count}");
        Check("Activity has tips and the week in a line", activity?.Tips.Count > 0 && activity.WeekStory?.Contains("this week", StringComparison.Ordinal) == true);

        // Settings sits under the pages with one pane per group, not in the footer.
        var nav = Find<NavigationView>(window.RootElement).First();
        var settingsItem = nav.MenuItems.OfType<NavigationViewItem>().FirstOrDefault(i => i.Tag as string == SettingsSections.ParentId);
        Check("Settings is in the menu under the pages, with a pane for each group",
            !nav.IsSettingsVisible && settingsItem is not null && nav.MenuItems.IndexOf(settingsItem) == Enum.GetValues<SidebarPage>().Length
            && settingsItem.MenuItems.OfType<NavigationViewItem>().Select(i => i.Tag as string).SequenceEqual(SettingsSections.All.Select(s => s.Id)));
        foreach (var section in SettingsSections.All)
        {
            window.Show(section.Id);
            await Task.Delay(300);
            Check($"Settings pane {section.Id} opens with its title", window.ShownSettings == section
                && Find<SettingsTitle>(window.RootElement).Any(t => t.Section == section.Title) && settingsItem?.IsExpanded == true,
                window.ShownSettings?.Id ?? "no pane");
        }
        window.Show("settings");
        await Task.Delay(300);
        Check("Settings opens on its first pane", window.ShownSettings == SettingsSections.All[0]);
        window.Show("settings-colors");
        await Task.Delay(300);
        Check("Settings has the usage colors and levels", Find<ComboBox>(window.RootElement).Any(b => b.Name == "ColorsBox" && b.Items.Count == UsageColors.Presets.Length)
            && Find<NumberBox>(window.RootElement).Any(b => b.Name == "WarningBox" && b.Value == 60)
            && Find<NumberBox>(window.RootElement).Any(b => b.Name == "CriticalBox" && b.Value == 85));

        // The same change through Settings, as a person makes it: the list keeps the choice through the
        // repaint, and the swatch and the usage page's ring take the new color.
        var expander = Find<CommunityToolkit.WinUI.Controls.SettingsExpander>(window.RootElement).First(x => x.Name == "ColorsExpander");
        expander.IsExpanded = true;
        await Task.Delay(300);
        var colorsBox = Find<ComboBox>(window.RootElement).First(b => b.Name == "ColorsBox");
        colorsBox.SelectedIndex = Array.FindIndex(UsageColors.Presets, p => p.Id == "neon");
        await Task.Delay(500);
        var cards = window.RootElement.ActualTheme == ElementTheme.Dark ? UsageColors.CardDark : UsageColors.CardLight;
        var neonColor = UsageColors.ToColor(UsageColors.Resolve(neon, Severity.Normal, cards));
        var swatch = (Find<Button>(window.RootElement).FirstOrDefault(b => b.Name == "NormalButton")?.Content as Border)?.Background as SolidColorBrush;
        Check("picking a preset in Settings keeps it and repaints the swatch",
            (colorsBox.SelectedItem as ComboBoxItem)?.Tag as string == "neon" && Prefs.Current.UsageColors == "neon" && swatch?.Color == neonColor,
            $"{(colorsBox.SelectedItem as ComboBoxItem)?.Tag}, swatch {swatch?.Color}, want {neonColor}");
        Check("Settings has a background color, with no reset until one is picked",
            Find<Button>(window.RootElement).Any(b => b.Name == "TrackButton") && Find<Button>(window.RootElement).FirstOrDefault(b => b.Name == "TrackResetButton")?.Visibility == Visibility.Collapsed);
        // The screen color picker reads what is on screen: the swatch, through a real screen copy.
        // One check for the channel order (the copy is B, G, R) and for the window's scale.
        var normalSwatch = Find<Button>(window.RootElement).First(b => b.Name == "NormalButton").Content as Border;
        Win32.ForceForeground(window.Handle());
        await Task.Delay(300);
        var swatchAt = normalSwatch!.TransformToVisual(null).TransformPoint(new Windows.Foundation.Point(normalSwatch.ActualWidth / 2, normalSwatch.ActualHeight / 2));
        var rasterScale = normalSwatch.XamlRoot.RasterizationScale;
        var origin = new Win32.POINT();
        Win32.ClientToScreen(window.Handle(), ref origin);
        int sx = origin.X + (int)Math.Round(swatchAt.X * rasterScale), sy = origin.Y + (int)Math.Round(swatchAt.Y * rasterScale);
        uint? read;
        using (var copy = Eyedropper.Frozen.Screen(sx, sy, 1, 1)) read = copy.ColorAt(sx, sy);
        var want = UsageColors.Rgb(neonColor.R, neonColor.G, neonColor.B);
        bool Near(uint a, uint b) => Math.Abs((int)(a >> 16) - (int)(b >> 16)) <= 2 && Math.Abs((int)((a >> 8) & 0xFF) - (int)((b >> 8) & 0xFF)) <= 2 && Math.Abs((int)(a & 0xFF) - (int)(b & 0xFF)) <= 2;
        Check("the screen color picker reads the color on screen", read is { } got && Near(got, want), $"read {(read is { } r ? UsageColors.Hex(r) : "nothing")} at {sx},{sy}, want {UsageColors.Hex(want)}");

        // The real overlay, driven through its own window: Enter picks the pixel under the pointer (the
        // swatch), Escape cancels, and each time the overlay is gone afterwards.
        Win32.GetCursorPos(out var pointerWas);
        Win32.SetCursorPos(sx, sy);
        var picked = await DriveEyedropperAsync(0x0D);
        Check("the screen color picker opens in front and Enter picks the color under the pointer",
            picked.Front && picked.Closed && picked.Result is { } dropped && Near(dropped, want),
            $"front {picked.Front}, closed {picked.Closed}, picked {(picked.Result is { } pr ? UsageColors.Hex(pr) : "nothing")}, want {UsageColors.Hex(want)}");
        var cancelled = await DriveEyedropperAsync(0x1B);
        Check("Escape cancels the screen color picker", cancelled.Front && cancelled.Closed && cancelled.Result is null);
        Win32.SetCursorPos(pointerWas.X, pointerWas.Y);
        Win32.ForceForeground(window.Handle());
        await Task.Delay(300);

        // Every color button's flyout offers "Pick from screen", with a name and a shortcut.
        new Microsoft.UI.Xaml.Automation.Peers.ButtonAutomationPeer(Find<Button>(window.RootElement).First(b => b.Name == "TrackButton")).Invoke();
        for (var i = 0; i < 40 && ColorFlyout.Open is null; i++) await Task.Delay(50);
        await Task.Delay(300);
        var dropButton = (ColorFlyout.Open?.Content as StackPanel)?.Children.OfType<Button>().FirstOrDefault(b => b.Name == "PickFromScreenButton");
        Check("the color picker has 'Pick from screen' with a name and a shortcut",
            dropButton is not null && dropButton.KeyboardAccelerators.Count == 1 && !string.IsNullOrEmpty(Microsoft.UI.Xaml.Automation.AutomationProperties.GetName(dropButton)));
        // From the flyout: it hides, the overlay opens, Escape brings the flyout back with the window in front.
        if (dropButton is not null) new Microsoft.UI.Xaml.Automation.Peers.ButtonAutomationPeer(dropButton).Invoke();
        nint fromFlyout = 0;
        for (var i = 0; i < 60 && fromFlyout == 0; i++) { await Task.Delay(50); fromFlyout = Win32.FindWindowW("TokenWidgetEyedropper", null); }
        var hidWhilePicking = ColorFlyout.Open is null;
        if (fromFlyout != 0) Win32.PostMessageW(fromFlyout, 0x0100, 0x1B, 0);
        for (var i = 0; i < 60 && ColorFlyout.Open is null; i++) await Task.Delay(50);
        await Task.Delay(300);
        Check("'Pick from screen' hides the flyout and brings it back with the window in front",
            fromFlyout != 0 && hidWhilePicking && ColorFlyout.Open is not null && Win32.GetForegroundWindow() == window.Handle(),
            $"overlay {fromFlyout != 0}, hid {hidWhilePicking}, back {ColorFlyout.Open is not null}, front {Win32.GetForegroundWindow() == window.Handle()}");
        ColorFlyout.Open?.Hide();
        await Task.Delay(300);
        Check("closing the picker unchanged keeps Windows' background", Prefs.Current.TrackColor is null);

        // The other color buttons open the same flyout: Activity's two, and the accent's.
        window.Show("settings-activity-colors");
        await Task.Delay(400);
        Check("Settings has Activity colors, with no reset until one is picked",
            new[] { "BarsButton", "BackgroundButton" }.All(n => Find<Button>(window.RootElement).Any(b => b.Name == n))
            && new[] { "BarsResetButton", "BackgroundResetButton" }.All(n => Find<Button>(window.RootElement).FirstOrDefault(b => b.Name == n)?.Visibility == Visibility.Collapsed));
        async Task<bool> OpensFlyout(string name)
        {
            if (Find<Button>(window.RootElement).FirstOrDefault(b => b.Name == name) is not { } button) return false;
            new Microsoft.UI.Xaml.Automation.Peers.ButtonAutomationPeer(button).Invoke();
            for (var i = 0; i < 40 && ColorFlyout.Open is null; i++) await Task.Delay(50);
            await Task.Delay(200);
            var has = (ColorFlyout.Open?.Content as StackPanel)?.Children.OfType<Button>().Any(b => b.Name == "PickFromScreenButton") == true;
            ColorFlyout.Open?.Hide();
            await Task.Delay(300);
            return has;
        }
        var barsFlyout = await OpensFlyout("BarsButton");
        var backgroundFlyout = await OpensFlyout("BackgroundButton");
        Check("Activity's colors open the picker with 'Pick from screen', and closing it unchanged keeps the defaults",
            barsFlyout && backgroundFlyout && Prefs.Current.ActivityColor is null && Prefs.Current.ActivityTrackColor is null);
        window.Show("settings-appearance");
        await Task.Delay(400);
        var accentFlyout = await OpensFlyout("AccentButton");
        Check("the accent has its own color picker with 'Pick from screen', and closing it unchanged keeps the accent",
            accentFlyout && Prefs.Current.Accent == Theme.DefaultId && Prefs.Current.AccentColor is null
            && Find<ComboBox>(window.RootElement).FirstOrDefault(b => b.Name == "AccentBox")?.Items.Count == Theme.All.Length);

        // The loupe shows the pixel it will pick, in its middle cell and its swatch, and stays on the display.
        var (sheetRgba, sheetW, sheetH, sample, pointers) = Eyedropper.PreviewSheet();
        using (sample)
        {
            var bounds = new Win32.RECT { Right = sheetW, Bottom = sheetH };
            var loupeOk = pointers.All(p =>
            {
                var panel = Eyedropper.PanelAt(p.X, p.Y, p.Scale, bounds);
                var cell = (int)MathF.Round(16 * p.Scale);
                var middle = Eyedropper.At(sheetRgba, sheetW, panel.Left + 5 * cell + cell / 2, panel.Top + 5 * cell + cell / 2);
                return panel.Left >= 0 && panel.Top >= 0 && panel.Right <= sheetW && panel.Bottom <= sheetH && middle == sample.ColorAt(p.X, p.Y);
            });
            Check("the loupe shows the pixel it picks and stays on the display", loupeOk);
        }

        window.Show(SidebarPage.Usage.Id());
        await Task.Delay(500);
        var ring = Find<ProgressRing>(window.RootElement).FirstOrDefault()?.Foreground as SolidColorBrush;
        Check("the usage rings take the preset", ring?.Color == neonColor, $"{ring?.Color}, want {neonColor}");
        window.Show("settings-colors");
        await Task.Delay(300);
        Find<ComboBox>(window.RootElement).First(b => b.Name == "ColorsBox").SelectedIndex = 0;
        await Task.Delay(300);
        var warningBox = Find<NumberBox>(window.RootElement).First(b => b.Name == "WarningBox");
        var criticalBox = Find<NumberBox>(window.RootElement).First(b => b.Name == "CriticalBox");
        warningBox.Value = 90;
        Check("a warning level past the critical one pushes it up", criticalBox.Value == 91 && UsageColors.Thresholds == new UsageThresholds(90, 91),
            $"{warningBox.Value}/{criticalBox.Value}");
        warningBox.Value = 60;
        criticalBox.Value = 85;
        Check("the colors and levels go back to Windows, 60 and 85", Prefs.Current.UsageColors == UsageColors.WindowsId && UsageColors.Thresholds == UsageThresholds.Default);
        window.Show("settings-taskbar");
        await Task.Delay(300);
        Find<CommunityToolkit.WinUI.Controls.SettingsExpander>(window.RootElement).First(x => x.Name == "LabelExpander").IsExpanded = true;
        await Task.Delay(300);
        Check("Settings has the label look choices", new[] { "LabelStyleBox", "LabelShowBox", "LabelNamesBox", "LabelSizeBox" }
            .All(n => Find<ComboBox>(window.RootElement).Any(b => b.Name == n && b.SelectedIndex >= 0)));
        var styleBox = Find<ComboBox>(window.RootElement).First(b => b.Name == "LabelStyleBox");
        var preview = Find<Image>(window.RootElement).First(i => i.Name == "PreviewFlatImage");
        var ringsWidth = preview.Width;
        styleBox.SelectedIndex = 2;  // Compact
        await Task.Delay(300);
        Check("picking a label style saves it and redraws the preview", Prefs.Current.LabelStyle == "compact" && preview.Width != ringsWidth,
            $"{Prefs.Current.LabelStyle}, preview {ringsWidth} -> {preview.Width}");
        styleBox.SelectedIndex = 0;
        await Task.Delay(200);
        var mascotSwitch = Find<ToggleSwitch>(window.RootElement).First(s => s.Name == "LabelMascotSwitch");
        var plainWidth = preview.Width;
        mascotSwitch.IsOn = true;
        await Task.Delay(300);
        Check("turning Clawd on saves it and puts him in the preview", Prefs.Current.LabelMascot && preview.Width > plainWidth,
            $"preview {plainWidth} -> {preview.Width}");
        Check("the label's account choices show only with several accounts",
            Find<CommunityToolkit.WinUI.Controls.SettingsCard>(window.RootElement).Where(c => c.Name is "LabelAccountsCard" or "LabelTurnsCard")
                .All(c => c.Visibility == (model.HasSeveralAccounts ? Visibility.Visible : Visibility.Collapsed)));
        {
            var hookSwitch = Find<ToggleSwitch>(window.RootElement).First(s => s.Name == "ApprovalHookSwitch");
            var settingsFile = AppPaths.ClaudeSettings[0];
            File.WriteAllText(settingsFile, "{\n  \"model\": \"opus\"\n}\n");
            hookSwitch.IsOn = true;
            await Task.Delay(200);
            var added = File.ReadAllText(settingsFile);
            hookSwitch.IsOn = false;
            await Task.Delay(200);
            var removed = File.ReadAllText(settingsFile);
            Check("the approval switch adds the hook to Claude Code's settings and takes it out again",
                ApprovalHook.IsIn(added) && added.Contains("\"model\": \"opus\"") && !ApprovalHook.IsIn(removed) && removed.Contains("\"model\": \"opus\""),
                $"{added.Length} -> {removed.Length} chars");
            File.Delete(settingsFile);
            File.Delete(settingsFile + ".tokenwidget-backup");
        }
        mascotSwitch.IsOn = false;
        await Task.Delay(200);
        Check("Settings has the taskbar switches", Find<TextBlock>(window.RootElement).Any(t => t.Text == "Usage on the taskbar")
            && Find<TextBlock>(window.RootElement).Any(t => t.Text == "Week in its own tray icon"));
        await WatcherChecksAsync(window, model);
        window.Show("settings-about");
        await Task.Delay(300);
        var updates = Find<CommunityToolkit.WinUI.Controls.SettingsCard>(window.RootElement).FirstOrDefault(c => c.Name == "UpdatesCard");
        Check("Settings shows the version and whether it updates", updates?.Description is string d && d.StartsWith("Version ", StringComparison.Ordinal) && d.Contains("test runs", StringComparison.Ordinal),
            updates?.Description?.ToString() ?? "no card");
        window.Show("settings-widgets");
        await Task.Delay(300);
        var widgetCard = Find<CommunityToolkit.WinUI.Controls.SettingsCard>(window.RootElement).FirstOrDefault(c => c.Name == "WidgetCard");
        Check("Settings says how to get the widget", widgetCard?.Description is string w && w.Length > 0, widgetCard?.Description?.ToString() ?? "no card");
        window.Show("settings-usage");
        await Task.Delay(300);
        Check("Settings shows the Claude Code folder", Find<TextBlock>(window.RootElement).Any(t => t.Text.Contains(".claude", StringComparison.OrdinalIgnoreCase) || t.Text.Contains("CLAUDE_CONFIG_DIR", StringComparison.Ordinal)));
        await CheckWidthsAsync(window, model);

        AgentLog.Line(_failures == 0 ? $"SELFTEST PASS {_count} checks" : $"SELFTEST FAIL {_failures} of {_count} checks");
        AgentLog.Exit(_failures == 0 ? 0 : 1);
    }

    [System.Runtime.InteropServices.LibraryImport("user32.dll")]
    [return: System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.Bool)]
    private static partial bool DestroyIcon(nint icon);

    /// A second Claude Code account (a folder next to the test store, never a real one): added from
    /// Settings > Accounts, kept apart in the store, picked on the Usage page, followed by the tray, the
    /// widget and Activity (or every account there), renamed, and removed again.
    private static async Task CheckAccountsAsync(MainWindow window, AppModel model)
    {
        var usageBar = Find<AccountBar>(window.RootElement).First();
        var accountBar = usageBar.Selector;
        Check("one account shows no account picker", !model.HasSeveralAccounts && usageBar.Visibility == Visibility.Collapsed);

        var folder = Path.Combine(AppPaths.Store + ".accounts", ".claude_selftest");
        Directory.CreateDirectory(folder);
        var now = DateTimeOffset.UtcNow;
        model.Store.Add(new Core.UsageSample(now.AddMinutes(-1), SeedData.Json("max-models", now)), "selftest");
        Check("each account keeps its own answers in the store",
            model.Store.Latest("selftest") is { } theirs && UsageSummary.From(UsageParser.Parse(theirs.Json)).TrayLine() == "Session 72% · Week 46%"
            && model.Store.Latest() is { } ours && UsageSummary.From(UsageParser.Parse(ours.Json)).TrayLine() == "Session 42% · Week 45%");

        window.Show("settings-accounts");
        await Task.Delay(300);
        var pane = Find<AccountsSettingsPage>(window.RootElement).FirstOrDefault();
        pane?.Add(folder);
        await Task.Delay(300);
        var info = pane is null ? null : Find<InfoBar>(pane).FirstOrDefault(b => b.Name == "AddInfo");
        var work = model.Accounts.FirstOrDefault(a => a.Account.Id == "selftest");
        Check("Settings > Accounts adds a Claude Code folder, named after it, and says it has no sign-in yet",
            work is { Name: "Selftest" } && info is { IsOpen: true, Severity: InfoBarSeverity.Warning } && info.Message.Contains("CLAUDE_CONFIG_DIR", StringComparison.Ordinal),
            $"{work?.Name}, {info?.Title}");
        var cards = pane is null ? [] : Find<CommunityToolkit.WinUI.Controls.SettingsExpander>(pane).ToList();
        Check("Settings > Accounts lists every account with its numbers", cards.Count == 2
            && cards[1].Description is string d && d.Contains("Session 72%", StringComparison.Ordinal), string.Join(" | ", cards.Select(c => c.Description)));
        pane?.Add(folder);
        Check("a folder is added only once", model.Accounts.Count == 2 && info is { Title: "Already added" });
        if (cards.Count == 2)
        {
            cards[1].IsExpanded = true;
            await Task.Delay(400);
        }
        var clawdButton = pane is null ? null : Find<Button>(pane).FirstOrDefault(b => b.Name == "ClawdColorButton-selftest");
        var clawdPicker = false;
        if (clawdButton is not null)
        {
            new Microsoft.UI.Xaml.Automation.Peers.ButtonAutomationPeer(clawdButton).Invoke();
            for (var i = 0; i < 40 && ColorFlyout.Open is null; i++) await Task.Delay(50);
            await Task.Delay(200);
            clawdPicker = (ColorFlyout.Open?.Content as StackPanel)?.Children.OfType<Button>().Any(b => b.Name == "PickFromScreenButton") == true;
            ColorFlyout.Open?.Hide();
            await Task.Delay(300);
        }
        Check("each account's Clawd color opens the picker with 'Pick from screen', and closing it unchanged keeps the default",
            clawdButton?.Content is Image { Source: not null } && clawdPicker && ClawdColors.Picked("selftest") is null,
            $"button {clawdButton is not null}, picker {clawdPicker}");
        Check("the new account shows its own answer", work?.State.Summary?.TrayLine() == "Session 72% · Week 46%", work?.State.Summary?.TrayLine() ?? "none");

        window.Show(SidebarPage.Usage.Id());
        await Task.Delay(300);
        var items = accountBar.Items.ToList();
        Check("several accounts show a picker on the Usage page, the shown one selected",
            usageBar.Visibility == Visibility.Visible && items.Count == 2 && items[0].IsSelected
            && items[0].Text == $"{model.Accounts[0].Name} · 45%" && items[1].Text == "Selftest · 72%",
            string.Join(", ", items.Select(i => i.Text)));
        var menu = App.TrayMenu();
        Check("the tray menu lists every account with its numbers, the shown one checked",
            menu.Count > 2 && menu[0].Checked && !menu[1].Checked && menu[1].Label == "Selftest: Session 72% · Week 46%" && menu[1].Enabled,
            string.Join(" | ", menu.Take(3).Select(m => $"{m.Label}{(m.Checked ? " ✓" : "")}")));

        items[1].IsSelected = true;
        await Task.Delay(300);
        var texts = Find<TextBlock>(window.RootElement).Select(t => t.Text).ToList();
        Check("picking an account shows its numbers and remembers it",
            ReferenceEquals(model.Selected, work) && model.Summary?.TrayLine() == "Session 72% · Week 46%" && texts.Contains("72%")
            && Prefs.Current.SelectedAccount == "selftest", model.Summary?.TrayLine() ?? "none");
        Check("the widget names the account it shows",
            WidgetCards.Build(model.State, CardSize.Medium, DateTimeOffset.Now, model.Selected.Account).Contains("Claude: Selftest", StringComparison.Ordinal));

        // Plain `claude` only refreshes the default folder: another account's warning names its own folder,
        // and its last numbers say they are stuck.
        var shown = model.State;
        model.State = shown with { Error = UsageErrorKind.TokenExpired, ErrorMessage = "expired" };
        await Task.Delay(200);
        var bar = Find<InfoBar>(window.RootElement).FirstOrDefault(b => b.Name == "ErrorBar");
        var expiredCard = WidgetCards.Build(model.State, CardSize.Medium, DateTimeOffset.Now, model.Selected.Account);
        Check("another account's expired sign-in says to run Claude Code with its folder",
            bar is { IsOpen: true } && bar.Message.Contains($"CLAUDE_CONFIG_DIR={folder}", StringComparison.Ordinal) && expiredCard.Contains("CLAUDE_CONFIG_DIR", StringComparison.Ordinal),
            bar?.Message ?? "no bar");
        model.State = shown;
        await Task.Delay(200);
        Check("the tray menu moves its check to the picked account", App.TrayMenu() is [{ Checked: false }, { Checked: true }, ..]);

        // Activity: the picked account's own session logs, or every account's together.
        var theirAnswers = SeedData.WriteSessionLogs(Path.Combine(folder, "projects"), DateTimeOffset.UtcNow, idPrefix: "st-", days: 10, seed: 3,
            projectNames: ["client-portal"], runningNow: false);
        await App.Activity.ScanAsync();
        window.Show(SidebarPage.Activity.Id());
        await Task.Delay(400);
        var activityBar = Find<AccountBar>(window.RootElement).First().Selector;
        Check("Activity shows the picked account's answers only, and offers 'All accounts'",
            model.Activity?.Answers == theirAnswers && theirAnswers > 0 && activityBar.Items.Count == 3 && activityBar.Items[1].IsSelected
            && activityBar.Items[2].Text == "All accounts", $"{model.Activity?.Answers} of {theirAnswers}");
        activityBar.Items[2].IsSelected = true;
        await App.Activity.RebuildAsync();
        await Task.Delay(300);
        var limitsCard = Find<Border>(window.RootElement).FirstOrDefault(b => b.Name == "LimitsCard");
        Check("'All accounts' adds every account's answers and hides the one plan's limits",
            model.Activity?.Answers == SeedData.SeededAnswers + theirAnswers && limitsCard?.Visibility == Visibility.Collapsed
            && Prefs.Current.ActivityAllAccounts && ReferenceEquals(model.Selected, work), $"{model.Activity?.Answers}");
        activityBar.Items[0].IsSelected = true;
        await App.Activity.RebuildAsync();
        await Task.Delay(300);
        Check("picking an account on Activity leaves 'All accounts' and shows that account everywhere",
            !Prefs.Current.ActivityAllAccounts && model.Selected.Account.IsDefault && model.Activity?.Answers == SeedData.SeededAnswers
            && limitsCard?.Visibility == Visibility.Visible, $"{model.Activity?.Answers}");
        model.Select("selftest");
        await App.Activity.RebuildAsync();
        window.Show(SidebarPage.Usage.Id());
        await Task.Delay(300);

        // With several accounts, Settings > Taskbar puts them side by side or in turns.
        {
            window.Show("settings-taskbar");
            await Task.Delay(300);
            Find<CommunityToolkit.WinUI.Controls.SettingsExpander>(window.RootElement).First(x => x.Name == "LabelExpander").IsExpanded = true;
            await Task.Delay(300);
            var mascotSwitch = Find<ToggleSwitch>(window.RootElement).First(s => s.Name == "LabelMascotSwitch");
            var accountsBox = Find<ComboBox>(window.RootElement).First(b => b.Name == "LabelAccountsBox");
            var turnsBox = Find<ComboBox>(window.RootElement).First(b => b.Name == "LabelTurnsBox");
            var accountsCard = Find<CommunityToolkit.WinUI.Controls.SettingsCard>(window.RootElement).First(c => c.Name == "LabelAccountsCard");
            var turnsCard = Find<CommunityToolkit.WinUI.Controls.SettingsCard>(window.RootElement).First(c => c.Name == "LabelTurnsCard");
            var preview = Find<Image>(window.RootElement).First(i => i.Name == "PreviewFlatImage");
            var wasMascot = mascotSwitch.IsOn;
            var wasAccounts = (Prefs.Current.LabelAccounts, Prefs.Current.LabelTurnSeconds);
            mascotSwitch.IsOn = true;
            await Task.Delay(300);
            var oneWidth = preview.Width;
            var shownTurnsOff = accountsCard.Visibility == Visibility.Visible && !turnsCard.IsEnabled;
            accountsBox.SelectedIndex = 1;
            await Task.Delay(300);
            var sideWidth = preview.Width;
            Check("with several accounts, 'Side by side' saves and puts both accounts in the preview",
                shownTurnsOff && Prefs.Current.LabelAccounts == "side" && App.LabelMode() == LabelAccounts.Side && !Prefs.Current.LabelMascotEach
                && sideWidth > oneWidth * 3 / 2 && !turnsCard.IsEnabled, $"preview {oneWidth} -> {sideWidth}");
            accountsBox.SelectedIndex = 2;
            await Task.Delay(300);
            turnsBox.SelectedIndex = 0;
            await Task.Delay(300);
            Check("'Take turns' saves with its interval and shows one account at a time in the preview",
                Prefs.Current.LabelAccounts == "turns" && App.LabelMode() == LabelAccounts.Turns && Prefs.Current.LabelTurnSeconds == LabelTurns.Choices[0]
                && turnsCard.IsEnabled && preview.Width < sideWidth, $"preview {preview.Width}, every {Prefs.Current.LabelTurnSeconds} s");
            accountsBox.SelectedIndex = 0;
            await Task.Delay(200);
            (Prefs.Current.LabelAccounts, Prefs.Current.LabelTurnSeconds) = wasAccounts;
            mascotSwitch.IsOn = wasMascot;
            await Task.Delay(200);
            window.Show(SidebarPage.Usage.Id());
            await Task.Delay(300);
        }

        // Clawd's watch tells each account's Claude Code apart: each account's state from its own logs.
        {
            var was = (Prefs.Current.TaskbarLabel, Prefs.Current.LabelMascot);
            (Prefs.Current.TaskbarLabel, Prefs.Current.LabelMascot) = (true, true);
            // The other account's logs were written just now: an hour old, they are a finished day's work.
            foreach (var log in Directory.EnumerateFiles(Path.Combine(folder, "projects"), "*.jsonl", SearchOption.AllDirectories))
                File.SetLastWriteTimeUtc(log, DateTime.UtcNow.AddHours(-1));
            new ClaudeWatch(model, window.DispatcherQueue).Check();
            await Task.Delay(300);
            var at = DateTimeOffset.Now;
            var mine = new SessionWatch(ActivityService.SeedProjectsFolder, AppPaths.Asking).Check(at);
            var other = new SessionWatch(Path.Combine(folder, "projects"), AppPaths.Asking).Check(at);
            var states = model.ClaudeCodeByAccount;
            Check("Clawd's watch reads each account's Claude Code sessions on their own",
                states is not null && states.GetValueOrDefault(ClaudeAccount.DefaultId) == mine && states.GetValueOrDefault("selftest") == other
                && mine != other && model.ClaudeCode == (mine > other ? mine : other),
                $"default {states?.GetValueOrDefault(ClaudeAccount.DefaultId)} ({mine}), selftest {states?.GetValueOrDefault("selftest")} ({other}), merged {model.ClaudeCode}");
            (Prefs.Current.TaskbarLabel, Prefs.Current.LabelMascot) = was;
        }

        // A Clawd for each account: each in his own account's mood (its numbers, its Claude Code
        // sessions) and color; one Clawd wears the shown account's color.
        {
            var look = LabelLook.Default with { Mascot = true };
            var was = (Prefs.Current.LabelAccounts, Prefs.Current.LabelMascotEach);
            var wasStates = model.ClaudeCodeByAccount;
            Check("one Clawd wears the shown account's color, with its numbers",
                App.LabelGroups(look, LabelAccounts.Shown) is [{ Clawd.Tint: var tint, Account: "selftest" } shownGroup] && tint == ClawdColors.Others[0]
                && shownGroup.Items.SequenceEqual(TaskbarArt.Items(work!.State.Summary, look)));
            (Prefs.Current.LabelAccounts, Prefs.Current.LabelMascotEach) = (null, true);
            Check("'A Clawd for each account' from before becomes 'Side by side'", App.LabelMode() == LabelAccounts.Side);
            model.ClaudeCodeByAccount = new Dictionary<string, ClaudeCodeState> { [ClaudeAccount.DefaultId] = ClaudeCodeState.Working, ["selftest"] = ClaudeCodeState.Idle };
            var both = App.LabelGroups(look, LabelAccounts.Side);
            Check("side by side, each account shows its own numbers, Clawd mood and color",
                both is [{ Clawd: { } mine } m, { Clawd: { } other } o] && m.Account == ClaudeAccount.DefaultId && o.Account == "selftest"
                && mine.Tint is null && other.Tint == ClawdColors.Others[0]
                && m.Items.SequenceEqual(TaskbarArt.Items(model.Accounts[0].State.Summary, look)) && o.Items.SequenceEqual(TaskbarArt.Items(work!.State.Summary, look))
                && !m.Items.SequenceEqual(o.Items)
                && mine.Mood == App.MoodOf(model, model.Accounts[0], ClaudeCodeState.Working) && other.Mood == App.MoodOf(model, work, ClaudeCodeState.Idle)
                && mine.Mood != other.Mood, string.Join(" / ", both.Select(g => g.Key)));
            var dots = App.LabelGroups(LabelLook.Default, LabelAccounts.Side);
            Check("without Clawd, each account gets a dot in its Clawd color",
                dots is [{ Clawd: null, Marker: ClawdColors.Coral }, { Clawd: null, Marker: var blue }] && blue == ClawdColors.Others[0]);
            Check("taking turns goes through every account",
                App.LabelGroups(look, LabelAccounts.Turns).Select(g => g.Account).SequenceEqual(model.Accounts.Select(a => a.Account.Id)));
            model.ClaudeCodeByAccount = new Dictionary<string, ClaudeCodeState> { [ClaudeAccount.DefaultId] = ClaudeCodeState.Working, ["selftest"] = ClaudeCodeState.NeedsApproval };
            var ringing = App.LabelGroups(look, LabelAccounts.Turns);
            Check("taking turns, the account Clawd rings for holds the label",
                ringing is [{ Asking: false }, { Asking: true, Account: "selftest" }] && LabelTurns.InTurn([.. ringing.Select(g => g.Member)]) is [1]
                && App.LabelGroups(LabelLook.Default, LabelAccounts.Turns).All(g => !g.Asking), string.Join(" / ", ringing.Select(g => g.Key)));
            {
                var (wasWrites, wasRose) = (model.ClaudeCodeLastWrite, work!.LastRose);
                var at = model.Now;
                model.ClaudeCodeByAccount = new Dictionary<string, ClaudeCodeState> { [ClaudeAccount.DefaultId] = ClaudeCodeState.Working, ["selftest"] = ClaudeCodeState.Idle };
                model.ClaudeCodeLastWrite = new Dictionary<string, DateTimeOffset> { [ClaudeAccount.DefaultId] = at.AddMinutes(-2), ["selftest"] = at.AddHours(-3) };
                work.LastRose = at.AddHours(-2);
                var resting = App.LabelGroups(look, LabelAccounts.Turns);
                work.LastRose = at.AddMinutes(-10);
                var used = App.LabelGroups(look, LabelAccounts.Turns);
                Check("an account with no Claude Code and no rise in its numbers for an hour sits out of the turns, and comes back when its numbers rise",
                    resting is [{ Resting: false }, { Resting: true }] && LabelTurns.InTurn([.. resting.Select(g => g.Member)]) is [0]
                    && used is [{ Resting: false }, { Resting: false }], $"{string.Join(" / ", resting.Select(g => g.Key))} then {string.Join(" / ", used.Select(g => g.Key))}");
                work.Saw(at.AddMinutes(1), model.Accounts[0].State.Summary);
                work.Saw(at.AddMinutes(2), work.State.Summary);
                var rose = work.LastRose;
                work.Saw(at.AddMinutes(3), model.Accounts[0].State.Summary);
                Check("an account's numbers rising is use, a drop is not", rose == at.AddMinutes(2) && work.LastRose == at.AddMinutes(2), $"{rose} then {work.LastRose}");
                (model.ClaudeCodeLastWrite, work.LastRose) = (wasWrites, wasRose);
            }
            {
                // Without Clawd, taking turns still needs to know which accounts Claude Code is busy on.
                var wasLabel = (Prefs.Current.TaskbarLabel, Prefs.Current.LabelMascot, Prefs.Current.LabelAccounts);
                (Prefs.Current.TaskbarLabel, Prefs.Current.LabelMascot, Prefs.Current.LabelAccounts) = (true, false, "turns");
                model.ClaudeCodeLastWrite = null;
                new ClaudeWatch(model, window.DispatcherQueue).Check();
                await Task.Delay(300);
                var writes = model.ClaudeCodeLastWrite;
                Check("taking turns without Clawd, the watch still reads when each account's Claude Code last wrote",
                    writes is not null && writes.ContainsKey(ClaudeAccount.DefaultId) && writes.ContainsKey("selftest"), string.Join(", ", writes?.Select(p => $"{p.Key}={p.Value:t}") ?? []));
                (Prefs.Current.TaskbarLabel, Prefs.Current.LabelMascot, Prefs.Current.LabelAccounts) = wasLabel;
            }
            model.SetMascotColor("selftest", "#3FB97A");
            Check("a picked Clawd color reaches his Clawd and is saved",
                App.LabelGroups(look, LabelAccounts.Side) is [_, { Clawd.Tint: 0x3FB97A }] && Prefs.Current.Accounts?.Any(a => a.Id == "selftest" && a.MascotColor == "#3FB97A") == true);
            (Prefs.Current.LabelAccounts, Prefs.Current.LabelMascotEach) = was;
            model.ClaudeCodeByAccount = wasStates;
        }

        model.RenameAccount("selftest", "Client");
        await Task.Delay(200);
        Check("renaming an account renames it on the Usage page and saves it",
            accountBar.Items[1].Text == "Client · 72%" && Prefs.Current.Accounts?.Any(a => a.Id == "selftest" && a.Name == "Client") == true, accountBar.Items[1].Text);
        Check("renaming keeps the Clawd color picked", ClawdColors.Picked("selftest") == 0x3FB97A);
        model.SetMascotColor("selftest", null);
        Check("resetting the Clawd color goes back to the account's default", ClawdColors.Of(model, work!) == ClawdColors.Others[0] && ClawdColors.Picked("selftest") is null);

        model.RemoveAccount("selftest");
        await Task.Delay(300);
        Check("removing the shown account goes back to the first one and hides the picker",
            model.Accounts.Count == 1 && model.Selected.Account.IsDefault && model.Summary?.TrayLine() == "Session 42% · Week 45%"
            && usageBar.Visibility == Visibility.Collapsed && Prefs.Current.RemovedAccountFolders?.Contains(folder) == true);
        await App.Activity.RebuildAsync();
        Check("Activity goes back to the remaining account's answers", model.Activity?.Answers == SeedData.SeededAnswers, $"{model.Activity?.Answers}");
        model.RemoveAccount(ClaudeAccount.DefaultId);
        Check("the default account can't be removed", model.Accounts.Count == 1);
        Directory.Delete(AppPaths.Store + ".accounts", true);
    }

    private static void Check(string name, bool ok, string detail = "")
    {
        _count++;
        if (!ok) _failures++;
        AgentLog.Line(ok ? $"PASS {name}" : $"FAIL {name}{(detail.Length > 0 ? ": " + detail : "")}");
    }

    /// Starts the screen color picker, presses a key in its window, and waits for it to end. A picker
    /// that does not end in 3 s is closed, so a failing run never leaves the screen covered.
    private static async Task<(uint? Result, bool Front, bool Closed)> DriveEyedropperAsync(int key)
    {
        var pick = Eyedropper.PickAsync();
        nint overlay = 0;
        for (var i = 0; i < 40 && overlay == 0; i++)
        {
            await Task.Delay(50);
            overlay = Win32.FindWindowW("TokenWidgetEyedropper", null);
        }
        await Task.Delay(150);
        var front = overlay != 0 && Win32.GetForegroundWindow() == overlay;
        if (overlay != 0) Win32.PostMessageW(overlay, 0x0100 /* WM_KEYDOWN */, key, 0);
        var ended = await Task.WhenAny(pick, Task.Delay(3000)) == pick;
        if (!ended && overlay != 0) Win32.PostMessageW(overlay, 0x0010 /* WM_CLOSE */, 0, 0);
        return (ended ? pick.Result : null, front, ended && !Win32.IsWindow(overlay));
    }

    public static IEnumerable<T> Find<T>(DependencyObject parent) where T : DependencyObject
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
        {
            var child = VisualTreeHelper.GetChild(parent, i);
            if (child is T match) yield return match;
            foreach (var d in Find<T>(child)) yield return d;
        }
    }
}
