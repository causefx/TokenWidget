using TokenWidget.Core.Activity;
using TokenWidget.Core.Usage;
using TokenWidget.UI;
using Microsoft.UI.Xaml.Controls;

namespace TokenWidget;

public static partial class SelfTest
{
    /// The agent watchers: the seeded running sessions (never the real ones), the strip's drawing and
    /// where it takes the pointer, the jump's link, a card's menu, and the Settings pane.
    private static async Task WatcherChecksAsync(MainWindow window, AppModel model)
    {
        var temp = Path.GetTempPath();
        Check("a test run reads the seeded session registry, never the real one",
            AgentWatch.Roots is [{ SessionsFolder: var registry, ProjectsFolder: var logs, Account: ClaudeAccount.DefaultId }]
            && registry == AgentWatch.SeedSessionsFolder && registry.StartsWith(temp, StringComparison.OrdinalIgnoreCase) && logs == ActivityService.SeedProjectsFolder,
            string.Join(", ", AgentWatch.Roots.Select(r => r.SessionsFolder)));

        var found = App.Agents.Check();
        await Task.Delay(200);
        Check("the watchers find the running sessions, oldest first, and what each does",
            found is [{ Id: "today-infra", State: SessionState.Idle, Source: SessionSource.Terminal },
                      { Id: "today-web", State: SessionState.Thinking, Source: SessionSource.Editor, Title: "Rework the checkout flow", ProjectName: "web-app" } web,
                      { Id: "today-api", State: SessionState.Thinking, Pid: 4102 }]
            && web.ContextFraction is > 0 and <= 1 && web.TranscriptPath?.EndsWith("today-web.jsonl", StringComparison.Ordinal) == true
            && model.Sessions.Select(s => s.Id).SequenceEqual(found.Select(s => s.Id)),
            string.Join(", ", found.Select(s => $"{s.Id} {s.State} {s.Source}")));
        Check("a watcher names its branch or project, and with titles the conversation",
            found.Count == 3 && Watchers.Lines(found[1], WatcherTitles.BranchFirst) == ("web-app", null)
            && Watchers.Lines(found[1], WatcherTitles.SessionTitle) == ("Rework the checkout flow", "web-app"));

        // A subagent at work shows beside its session until Claude Code marks it finished.
        var helpers = Path.Combine(Path.ChangeExtension(found[1].TranscriptPath!, null), "subagents");
        Directory.CreateDirectory(helpers);
        var (helperLog, helperMeta) = (Path.Combine(helpers, "agent-1.jsonl"), Path.Combine(helpers, "agent-1.meta.json"));
        File.WriteAllText(helperLog, $"{{\"type\":\"user\",\"isSidechain\":true,\"timestamp\":\"{DateTime.UtcNow:O}\",\"message\":{{\"content\":\"x\"}}}}\n");
        File.WriteAllText(helperMeta, "{\"agentType\":\"Explore\"}");
        var helped = App.Agents.Check()[1];
        await Task.Delay(200);
        var shownHelpers = AgentWatch.Cards(model)[1].Session.Subagents;
        File.WriteAllText(helperMeta, "{\"agentType\":\"Explore\",\"finished\":true}");
        var alone = App.Agents.Check()[1];
        Directory.Delete(helpers, true);
        await Task.Delay(200);
        Check("a session's subagents show on its watcher while they run",
            helped.Subagents is [{ Kind: "Explore", State: SessionState.Thinking }] && helped.State == SessionState.Thinking && shownHelpers is [{ Kind: "Explore" }] && alone.Subagents.Count == 0,
            $"{string.Join(",", helped.Subagents)} -> {alone.Subagents.Count}");

        // T3 Code runs a delegated task as a session of its own: a mark on its parent, not another bar.
        var t3Entry = Path.Combine(AgentWatch.SeedSessionsFolder, "4103.json");
        var t3Saved = File.ReadAllText(t3Entry);
        File.WriteAllText(t3Entry, t3Saved.Replace("\"cli\"", "\"t3-code\""));
        using (var t3 = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={AppPaths.T3Code};Pooling=False"))
        {
            t3.Open();
            using var command = t3.CreateCommand();
            command.CommandText = """
                CREATE TABLE orchestration_v2_projection_provider_threads (thread_id TEXT, payload_json TEXT);
                CREATE TABLE orchestration_v2_projection_subagents (subagent_id TEXT, thread_id TEXT, child_thread_id TEXT, origin TEXT, status TEXT, completed_at TEXT);
                INSERT INTO orchestration_v2_projection_provider_threads VALUES ('p', '{"nativeThreadRef":{"nativeId":"today-infra"}}'), ('c', '{"nativeThreadRef":{"nativeId":"today-api"}}');
                INSERT INTO orchestration_v2_projection_subagents VALUES ('1', 'p', 'c', 'app_owned', 'running', NULL);
                """;
            command.ExecuteNonQuery();
        }
        var delegated = App.Agents.Check();
        File.Delete(AppPaths.T3Code);
        File.WriteAllText(t3Entry, t3Saved);
        var apart = App.Agents.Check();
        Check("a session T3 Code started for another is a mark on that one's bar",
            AppPaths.T3Code.StartsWith(temp, StringComparison.OrdinalIgnoreCase) && apart.Count == 3
            && delegated is [{ Id: "today-infra", State: SessionState.Subagent, Subagents: [{ Kind: T3CodeThreads.Kind, State: SessionState.Thinking }] }, { Id: "today-web", Subagents.Count: 0 }],
            string.Join(", ", delegated.Select(s => $"{s.Id} {s.State} {string.Join("+", s.Subagents)}")));

        // Hidden from its menu, a session stays off the strip until it ends; its folder's next one shows.
        var entry = Path.Combine(AgentWatch.SeedSessionsFolder, "4102.json");
        var saved = File.ReadAllText(entry);
        App.Agents.Hide("today-api");
        var hidden = App.Agents.Check();
        File.Delete(entry);
        var ended = App.Agents.Check();
        File.WriteAllText(entry, saved);
        var back = App.Agents.Check();
        Check("a hidden watcher stays away until its session ends",
            hidden.Select(s => s.Id).SequenceEqual(["today-infra", "today-web"]) && ended.Count == 2 && back.Count == 3, $"{hidden.Count}, {ended.Count}, {back.Count}");
        Check("a test run never keeps the PC awake", !KeepAwake.IsOn);

        // The strip: a small bar at rest, a card once open, and clicks only where it draws.
        foreach (var dpi in new[] { 1f, 1.5f })
        {
            var look = WatcherLook.Default;
            var cards = WatcherArt.Samples();
            var (width, height) = WatcherArt.Box(cards.Count, look, dpi);
            var s = look.Scale * dpi;
            var rest = WatcherArt.Rects([.. cards.Select(_ => new WatcherPose(0))], look, dpi, width, height);
            var open = WatcherArt.Rects([.. cards.Select(_ => new WatcherPose(1))], look, dpi, width, height);
            Check($"a watcher is a bar at rest and a card when open, inside its window ({dpi:P0})",
                rest.All(r => Near(r.Width, WatcherArt.BarWidth * s) && Near(r.Height, WatcherArt.BarHeight * s))
                && open.All(r => Near(r.Width, WatcherArt.CardWidth * s) && Near(r.Height, WatcherArt.CardHeight * s))
                && open[0].Y >= 0 && open[^1].Bottom <= height && open.All(r => r.X >= 0 && r.Right <= width)
                && WatcherArt.Fits(height, look, dpi) >= cards.Count,
                $"{rest[0].Width}x{rest[0].Height} -> {open[0].Width}x{open[0].Height} in {width}x{height}");

            using var canvas = new PixelCanvas(width, height);
            var drawn = WatcherArt.Draw(canvas, cards, [.. cards.Select(_ => new WatcherPose(0))], look, dpi, open: false);
            canvas.Flush();
            uint At(float x, float y) { unsafe { return canvas.Pixels[(int)y * width + (int)x]; } }
            var bar = At(drawn[0].X + drawn[0].Width / 2, drawn[0].Y + drawn[0].Height / 2);
            var gap = At(width - 2, drawn[0].Bottom + (drawn[1].Y - drawn[0].Bottom) / 2);
            Check($"at rest the strip takes the pointer at its bars and lets clicks through beside them ({dpi:P0})",
                bar >> 24 > 150 && gap >> 24 == 1 && At(2, height / 2f) == 0 && At(width - 2, 1) == 0, $"bar {bar:X8}, gap {gap:X8}, far {At(2, height / 2f):X8}");

            // Subagents: a mark each beside the bar, up to four, clear of it and level with it.
            var marksFit = new[] { 0f, WatcherArt.OpenProximity, 1f }.All(p => new[] { look, look with { LeftSide = true }, look with { Scale = 1.6f }, look with { Scale = 0.8f } }.All(l =>
            {
                var (w, h) = WatcherArt.Box(1, l, dpi);
                var r = WatcherArt.Rects([new WatcherPose(p)], l, dpi, w, h)[0];
                var marks = WatcherArt.Marks(r, p, 9, l, dpi);
                return marks.Length == WatcherArt.MaxMarks && WatcherArt.Marks(r, p, 1, l, dpi).Length == 1
                    && marks.All(m => m.X >= dpi && m.Right <= w - dpi && m.Y >= r.Y && m.Bottom <= r.Bottom && (l.LeftSide ? m.X > r.Right : m.Right < r.X));
            }));
            var beside = WatcherArt.Marks(drawn[0], 0, cards[0].Session.Subagents.Count, look, dpi);
            var markInk = At(beside[0].X + beside[0].Width / 2, beside[0].Y + beside[0].Height / 2);
            Check($"each subagent has a mark beside its session's bar, in its own color ({dpi:P0})",
                marksFit && beside.Length == 2 && markInk >> 24 > 200 && (markInk & 0xFF) > ((markInk >> 16) & 0xFF) + 80, $"fit {marksFit}, mark {markInk:X8}");

            var mid = (drawn[0].Y + drawn[^1].Bottom) / 2;
            var wide = look with { Zone = WatcherZone.Wide };
            Check($"the cards open at the edge only, and stay open over a wider area ({dpi:P0})",
                WatcherArt.Takes(width - 5 * dpi, mid, false, drawn, look, dpi, width) && !WatcherArt.Takes(width - 60 * dpi, mid, false, drawn, look, dpi, width)
                && WatcherArt.Takes(width - 60 * dpi, mid, true, drawn, look, dpi, width) && WatcherArt.Takes(width - 100 * dpi, mid, false, drawn, wide, dpi, width)
                && !WatcherArt.Takes(width - 5 * dpi, drawn[0].Y - 40 * dpi, false, drawn, look, dpi, width));

            var pointed = WatcherArt.Proximities(cards.Count, width - 20 * dpi, open[2].Y + open[2].Height / 2, true, look, dpi, width, height);
            var flat = WatcherArt.Proximities(cards.Count, width - 20 * dpi, open[2].Y + open[2].Height / 2, true, look with { Dock = false }, dpi, width, height);
            var away = WatcherArt.Proximities(cards.Count, width - 160 * dpi, height / 2f, true, look, dpi, width, height);
            Check($"under the pointer every card opens, the nearest a little more ({dpi:P0})",
                pointed.All(p => p >= WatcherArt.OpenProximity - 0.001f) && pointed.Max() > WatcherArt.OpenProximity + 0.05f
                && Array.IndexOf(pointed, pointed.Max()) is >= 1 and <= 3
                && flat.All(p => Near(p, WatcherArt.OpenProximity)) && away.All(p => p == 0), string.Join(" ", pointed.Select(p => p.ToString("0.00"))));
        }
        Check("every state has its own color in both styles, and simple mode has three",
            Enum.GetValues<WatcherStyle>().All(style => Watchers.Legend(true).Select(st => WatcherArt.Color(st, style)).Distinct().Count() == 6)
            && Watchers.Legend(false).Count == 3
            && Enum.GetValues<SessionState>().Where(st => st.IsWorking()).All(st => Watchers.Status(st, false) == WatcherStatus.Working));

        // The jump: an extension's session by its editor's link, any other to its console's window.
        var inEditor = new WatchedSession("0b7c9d1e-2f3a-4b5c-8d6e-7f8091a2b3c4", @"C:\code\web-app", SessionState.Idle, DateTimeOffset.Now, DateTimeOffset.Now) { Entrypoint = SessionJump.EditorEntrypoint, Pid = 1 };
        Check("a click on an editor's session opens its panel in that editor",
            SessionJump.EditorLink(inEditor, ["node.exe", "Cursor.exe", "explorer.exe"]) == $"cursor://anthropic.claude-code/open?session={inEditor.Id}"
            && SessionJump.EditorLink(inEditor, ["node.exe"]) == $"vscode://anthropic.claude-code/open?session={inEditor.Id}"
            && SessionJump.EditorLink(inEditor with { Entrypoint = "cli" }, ["Code.exe"]) is null
            && SessionJump.EditorLink(inEditor with { Id = "x&calc" }, ["Code.exe"]) is null);
        var chain = Processes.Chain(Environment.ProcessId, Processes.All());
        Check("a session's process leads up to what started it",
            chain.Count >= 2 && chain[0] == Environment.ProcessId && Processes.Started(Environment.ProcessId) is { } started
            && (started - System.Diagnostics.Process.GetCurrentProcess().StartTime).Duration() < TimeSpan.FromSeconds(2) && Processes.Started(0x7FFFFFF0) is null,
            string.Join(" > ", chain));

        var menu = AgentWatch.MenuFor(found[1], () => { }, () => { });
        Check("a watcher's menu jumps, opens the folder, copies, shows the log, and hides",
            menu.Select(i => i.Label).SequenceEqual(["Jump to session", "-", "Open folder", "Copy path", "Copy session ID", "Show session log", "-", "Hide until it ends"])
            && menu[0].Enabled, string.Join(" | ", menu.Select(i => i.Label)));

        // Settings > Agent watchers.
        window.Show("settings-watchers");
        await Task.Delay(300);
        Find<CommunityToolkit.WinUI.Controls.SettingsExpander>(window.RootElement).First(x => x.Name == "WatcherExpander").IsExpanded = true;
        await Task.Delay(300);
        var boxes = Find<ComboBox>(window.RootElement).ToList();
        Check("Settings has the watchers' choices", new[] { "StyleBox", "TitlesBox", "SideBox", "SizeBox", "ZoneBox", "SecondsBox" }.All(n => boxes.Any(b => b.Name == n && b.SelectedIndex >= 0))
            && boxes.First(b => b.Name == "SizeBox").SelectedIndex == 1 && boxes.First(b => b.Name == "SecondsBox").SelectedIndex == 0);
        var legend = Find<StackPanel>(window.RootElement).First(p => p.Name == "LegendPanel");
        var preview = Find<Image>(window.RootElement).First(i => i.Name == "PreviewOpenImage");
        var detailed = Find<ToggleSwitch>(window.RootElement).First(t => t.Name == "DetailedSwitch");
        var (rows, mediumWidth) = (legend.Children.Count, preview.Width);
        detailed.IsOn = false;
        boxes.First(b => b.Name == "StyleBox").SelectedIndex = 1;
        boxes.First(b => b.Name == "SizeBox").SelectedIndex = 3;
        boxes.First(b => b.Name == "SideBox").SelectedIndex = 1;
        boxes.First(b => b.Name == "ZoneBox").SelectedIndex = 2;
        boxes.First(b => b.Name == "SecondsBox").SelectedIndex = 1;
        await Task.Delay(300);
        var picked = WatcherLook.Current;
        Check("the watchers' choices save, and the preview and legend follow",
            picked is { Style: WatcherStyle.Neon, Detailed: false, LeftSide: true, Zone: WatcherZone.Medium } && Near(picked.Scale, 1.5f) && Prefs.Current.WatcherSeconds == 5
            && rows == 7 && legend.Children.Count == 4 && preview.Width > mediumWidth, $"{picked}, legend {rows} -> {legend.Children.Count}, preview {mediumWidth} -> {preview.Width}");
        detailed.IsOn = true;
        boxes.First(b => b.Name == "StyleBox").SelectedIndex = 0;
        boxes.First(b => b.Name == "SizeBox").SelectedIndex = 1;
        boxes.First(b => b.Name == "SideBox").SelectedIndex = 0;
        boxes.First(b => b.Name == "ZoneBox").SelectedIndex = 0;
        boxes.First(b => b.Name == "SecondsBox").SelectedIndex = 0;
        var onSwitch = Find<ToggleSwitch>(window.RootElement).First(t => t.Name == "WatchersSwitch");
        onSwitch.IsOn = false;
        await Task.Delay(200);
        var off = App.Agents.Check();
        await Task.Delay(200);
        var shownOff = model.Sessions.Count;
        onSwitch.IsOn = true;
        await Task.Delay(200);
        var on = App.Agents.Check();
        await Task.Delay(200);
        Check("turning the watchers off stops looking at the sessions, and on looks again",
            off.Count == 0 && shownOff == 0 && on.Count == 3 && model.Sessions.Count == 3 && WatcherLook.Current == WatcherLook.Default,
            $"off {off.Count}/{shownOff}, on {on.Count}/{model.Sessions.Count}");

        static bool Near(float a, float b) => MathF.Abs(a - b) < 0.01f;
    }
}
