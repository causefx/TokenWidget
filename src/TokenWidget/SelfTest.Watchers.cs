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
        File.WriteAllText(helperMeta, "{\"agentType\":\"Explore\",\"description\":\"Find the login page\"}");
        var helped = App.Agents.Check()[1];
        await Task.Delay(200);
        var shownHelpers = AgentWatch.Cards(model)[1].Session.Subagents;
        File.WriteAllText(helperMeta, "{\"agentType\":\"Explore\",\"finished\":true}");
        var alone = App.Agents.Check()[1];
        Directory.Delete(helpers, true);
        await Task.Delay(200);
        Check("a session's subagents show on its watcher while they run",
            helped.Subagents is [{ Kind: "Explore", State: SessionState.Thinking, Task: "Find the login page", Since: not null } finds] && helped.State == SessionState.Thinking && shownHelpers is [{ Kind: "Explore" }] && alone.Subagents.Count == 0
            && Watchers.Row(finds, detailed: true, DateTimeOffset.Now) == new SubagentRow("Find the login page", WatcherStatus.Thinking, "Thinking", "Explore", "<1 min"),
            $"{string.Join(",", helped.Subagents)} -> {alone.Subagents.Count}");

        // T3 Code runs a delegated task as a session of its own: a mark on its parent, not another bar.
        string[] t3Entries = [Path.Combine(AgentWatch.SeedSessionsFolder, "4103.json"), Path.Combine(AgentWatch.SeedSessionsFolder, "4102.json")];
        var t3Saved = t3Entries.Select(File.ReadAllText).ToArray();
        for (var i = 0; i < t3Entries.Length; i++) File.WriteAllText(t3Entries[i], t3Saved[i].Replace("\"cli\"", "\"t3-code\""));
        using (var t3 = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={AppPaths.T3Code};Pooling=False"))
        {
            t3.Open();
            using var command = t3.CreateCommand();
            command.CommandText = """
                CREATE TABLE orchestration_v2_projection_threads (thread_id TEXT, active_provider_thread_id TEXT);
                CREATE TABLE orchestration_v2_projection_provider_threads (provider_thread_id TEXT, thread_id TEXT, payload_json TEXT);
                CREATE TABLE orchestration_v2_projection_subagents (subagent_id TEXT, thread_id TEXT, child_thread_id TEXT, origin TEXT, status TEXT, completed_at TEXT, payload_json TEXT);
                INSERT INTO orchestration_v2_projection_threads VALUES ('p', 'p1'), ('c', 'c1');
                INSERT INTO orchestration_v2_projection_provider_threads VALUES ('p1', 'p', '{"nativeThreadRef":{"nativeId":"today-infra"}}'), ('c1', 'c', '{"nativeThreadRef":{"nativeId":"today-api"}}');
                INSERT INTO orchestration_v2_projection_subagents VALUES ('1', 'p', 'c', 'app_owned', 'running', NULL, '{"title":"Draw a lighthouse","model":"claude-opus-5-6"}');
                """;
            command.ExecuteNonQuery();
        }
        File.WriteAllText(AppPaths.T3Environment!, "env\n");
        var delegated = App.Agents.Check();
        string? LinkOf(string id, bool row) => delegated.FirstOrDefault(s => s.Id == id) is { } session ? AgentWatch.ThreadLink(session, row ? session.Subagents[0] : null) : "gone";
        var (rowLink, cardLink, noLink) = (LinkOf("today-infra", true), LinkOf("today-infra", false), LinkOf("today-web", false));
        // T3 Code stops the process of a thread that has waited for a while.
        File.Delete(t3Entries[0]);
        var rests = App.Agents.Check();
        File.Delete(AppPaths.T3Code);
        File.Delete(AppPaths.T3Environment!);
        for (var i = 0; i < t3Entries.Length; i++) File.WriteAllText(t3Entries[i], t3Saved[i]);
        var apart = App.Agents.Check();
        bool OnItsBar(IReadOnlyList<WatchedSession> sessions, int pid) => sessions.Count == 2 && sessions.Any(s => s is { Id: "today-web", Subagents.Count: 0 })
            && sessions.Any(s => s is { Id: "today-infra", State: SessionState.Subagent, Subagents: [{ Kind: T3CodeThreads.Kind, State: SessionState.Thinking, Task: "Draw a lighthouse" }] } && s.Pid == pid);
        Check("a session T3 Code started for another is a mark on that one's bar, also once that one's process is stopped",
            AppPaths.T3Code.StartsWith(temp, StringComparison.OrdinalIgnoreCase) && apart.Count == 3 && OnItsBar(delegated, 4103) && OnItsBar(rests, 4102),
            string.Join(", ", delegated.Concat(rests).Select(s => $"{s.Id} {s.Pid} {s.State} {string.Join("+", s.Subagents)}")));
        bool CanJump(string entrypoint) => AgentWatch.MenuFor(apart[0] with { Entrypoint = entrypoint, Pid = 0 }, () => { }, () => { })[0].Enabled;
        Check("a subagent T3 Code runs leads to its own thread there, its card to the session's, also without a process",
            (rowLink, cardLink, noLink) == ("t3code://threads/env/c", "t3code://threads/env/p", null) && CanJump(T3CodeThreads.Entrypoint) && !CanJump("cli"), $"{rowLink}, {cardLink}, {noLink ?? "-"}");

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
            bool On(float fromEdge, float y, bool open, WatcherLook l) => WatcherArt.Under(width - fromEdge * dpi, y, open, cards, drawn, l, dpi, width) is not null;
            Check($"the cards open at the edge only, and stay open for a pointer anywhere on them ({dpi:P0})",
                On(5, mid, false, look) && !On(60, mid, false, look) && On(60, mid, true, look) && On(150, mid, true, look) && !On(205, mid, true, look)
                && On(100, mid, false, wide) && !On(5, drawn[0].Y - 40 * dpi, false, look));

            var pointed = WatcherArt.Proximities(cards.Count, 2, look, dpi);
            var flat = WatcherArt.Proximities(cards.Count, 2, look with { Dock = false }, dpi);
            Check($"under the pointer every card opens, the nearest a little more ({dpi:P0})",
                pointed.All(p => p >= WatcherArt.OpenProximity - 0.001f) && pointed.Max() > WatcherArt.OpenProximity + 0.05f
                && Array.IndexOf(pointed, pointed.Max()) == 2 && Near(pointed[1], pointed[3])
                && flat.All(p => Near(p, WatcherArt.OpenProximity)), string.Join(" ", pointed.Select(p => p.ToString("0.00"))));
        }
        // Four cards, with subagents or not: every mix of neighbors, in the looks that change what is where.
        var plain = WatcherLook.Default;
        var shaking = new[] { plain, plain with { Dock = false }, plain with { LeftSide = true, Scale = 1.6f, Zone = WatcherZone.Wide } }
            .SelectMany(l => new[] { 0b0001, 0b0101, 0b0110 }.Select(mix => Shaking(mix, l, l.LeftSide ? 1.5f : 1)))
            .FirstOrDefault(at => at is not null);
        Check("wherever on the strip the pointer rests, the cards come to rest too", shaking is null, shaking ?? "");
        var astray = new[] { plain, plain with { LeftSide = true, Dock = false }, plain with { Scale = 0.8f, Zone = WatcherZone.Wide }, plain with { LeftSide = true, Scale = 0.8f }, plain with { Scale = 0.9f }, plain with { Scale = 1.6f } }
            .SelectMany(l => new[] { 1, 2, 4, 6, 9 }.Select(count => Astray(count, l, l.Scale > 1.5f ? 1.5f : 1)))
            .FirstOrDefault(at => at is not null);
        Check("a bar or its marks pointed at opens that session's card there, inside the window, also while the strip still closes", astray is null, astray ?? "");
        var drifting = Drifting(true, false, plain, 1) ?? Drifting(true, true, plain with { Dock = false }, 1) ?? Drifting(false, false, plain with { LeftSide = true, Scale = 1.6f }, 1.5f);
        Check("the card being read stays under the pointer while other sessions begin and end, and the bars find back to their places", drifting is null, drifting ?? "");
        var astrayRow = new[] { (plain, 1f), (plain with { Style = WatcherStyle.Neon, LeftSide = true, Scale = 1.6f }, 1.5f), (plain with { Scale = 0.8f }, 1.25f) }.Select(t => Rows(t.Item1, t.Item2)).FirstOrDefault(at => at is not null);
        Check("every row of the list takes the pointer as far as the next one, the rest of the list for none of them, and the lit one shows", astrayRow is null, astrayRow ?? "");
        await WatcherListChecksAsync();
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

    /// Rests a pointer on spots all over the strip, having come in at the edge, and says where the cards
    /// or the list still change a second later. mix: which of the four cards have subagents.
    private static string? Shaking(int mix, WatcherLook look, float dpi)
    {
        var strip = new PlayedStrip([.. WatcherArt.Samples().Take(4).Select((c, i) => c with { Session = c.Session with { Subagents = (mix >> i & 1) == 1 ? [new("Explore", SessionState.Thinking)] : [] } })], look, dpi);
        var step = (int)(4 * look.Scale * dpi);
        for (var y = 0; y < strip.Height; y += step)
            for (var x = 0; x < strip.Width; x += 2 * step)
            {
                strip.Restart();
                (bool, string?, float) settled = default;
                for (var frame = 0; frame < 110; frame++)
                {
                    strip.Frame(new Win32.POINT { X = frame < 6 ? strip.Edge : x, Y = y });
                    var now = (strip.Over.Open, strip.Over.Listed, strip.Rects.Sum(r => r.Y * r.Width));
                    if (frame <= 65) settled = now;
                    else if (now.Open != settled.Item1 || now.Listed != settled.Item2 || MathF.Abs(now.Item3 - settled.Item3) > 1) return $"mix {mix:b4}, {x},{y} in {strip.Width}x{strip.Height}: {settled} -> {now}";
                }
            }
        return null;
    }

    /// Points at every bar and its marks, all with subagents, and says where another session's are listed
    /// than the one pointed at, or a card reaches past the window. Then the same for a pointer that comes
    /// back at another card while the strip still closes.
    private static string? Astray(int count, WatcherLook look, float dpi)
    {
        WatchedSubagent[] helpers = [.. Enumerable.Repeat(new WatchedSubagent("Explore", SessionState.Thinking), 4)];
        var strip = new PlayedStrip([.. Enumerable.Range(0, count).Select(i => new WatcherCard(new WatchedSession($"s{i}", @"C:\code\web-app", SessionState.Thinking, default, default) { Subagents = helpers }))], look, dpi);
        for (var bar = 0; bar < count; bar++)
        {
            var (at, marks) = (strip.AtRest[bar], WatcherArt.Marks(strip.AtRest[bar], 0, 4, look, dpi));
            var far = look.LeftSide ? marks[0].Right - 1 : marks[0].X + 1;
            foreach (var (x, y) in new[] { (at.X + at.Width / 2, at.Y + 1), (at.X + at.Width / 2, at.Bottom - 1), (far, marks[0].Y), (far, marks[3].Bottom) })
            {
                strip.Restart();
                for (var frame = 0; frame < 40; frame++) strip.Frame(new Win32.POINT { X = (int)x, Y = (int)y });
                if (strip.Over.Listed != $"s{bar}") return $"bar {bar + 1} of {count} at {x},{y}: {strip.Over.Listed ?? "none"}";
                if (strip.Cut) return $"bar {bar + 1} of {count}: {strip.Rects[0].Y} to {strip.Rects[^1].Bottom} of {strip.Height}";
                strip.Take(strip.Cards);
                if (strip.Top != 0) return $"bar {bar + 1} of {count}: the window goes from {strip.Height + 2 * strip.Top} to {strip.Height}";
            }
            for (var other = 0; other < count; other++)
                for (var gone = 1; gone < 20; gone += 6)
                {
                    strip.Restart();
                    for (var frame = 0; frame < 40; frame++) strip.Frame(new Win32.POINT { X = strip.Edge, Y = (int)(at.Y + at.Height / 2) });
                    for (var frame = 0; frame < 20 + gone; frame++) strip.Frame(null);
                    var back = strip.Rects[other];
                    for (var frame = 0; frame < 40; frame++) strip.Frame(new Win32.POINT { X = strip.Edge, Y = (int)(back.Y + back.Height / 2) });
                    if (strip.Over.Listed != $"s{other}") return $"bar {bar + 1}, then {other + 1} of {count}, {gone} frames into closing: {strip.Over.Listed ?? "none"}";
                }
        }
        return null;
    }

    /// Comes in on one of five bars, goes on to a card and rests there while other sessions begin and end,
    /// and says when that card moves, changes its size, closes or gives way to another one's subagents, when
    /// a card is cut, or a bar does not find back to its place. helped: whether they have subagents, so that
    /// a list is open. over: whether the pointer is on that list by then.
    private static string? Drifting(bool helped, bool over, WatcherLook look, float dpi)
    {
        WatcherCard One(string id) => new(new WatchedSession(id, @"C:\code\web-app", SessionState.Thinking, default, default) { Subagents = helped ? [new("Explore", SessionState.Thinking)] : [] });
        WatcherCard[] five = [.. Enumerable.Range(0, 5).Select(i => One($"s{i}"))];
        var strip = new PlayedStrip(five, look, dpi);
        for (var bar = 0; bar < 5; bar++)
            for (var card = 0; card < 5; card++)
                foreach (var (what, then) in new (string, WatcherCard[])[]
                {
                    ("the others end", [five[card]]),
                    ("the first ends", five[1..]),
                    ("the last ends", five[..4]),
                    ("the one it opened around ends", [.. five.Where((_, i) => i != bar)]),
                    ("one comes first", [One("n1"), .. five]),
                    ("three come last", [.. five, One("n1"), One("n2"), One("n3")]),
                    ("one is replaced", [.. five.Select((c, i) => i == (card + 1) % 5 ? One("n1") : c)]),
                })
                {
                    strip.Restart();
                    void Rest(int frames, float x, float y) { for (var i = 0; i < frames; i++) strip.Frame(new Win32.POINT { X = (int)x, Y = (int)y }); }
                    Rest(40, strip.Edge, strip.AtRest[bar].Y + 2);
                    // Its lower end, well past the zone that opened it.
                    var (x, y) = (look.LeftSide ? 120 * dpi : strip.Width - 120 * dpi, strip.Rects[card].Bottom - 2 * dpi);
                    Rest(40, x, y);
                    if (over) strip.Frame(null, onList: true);
                    var (at, tall) = (strip.Middle(card), strip.Rects[card].Height);
                    // Unless its own session is what ended: then another card takes its place.
                    var stays = then.Contains(five[card]);
                    foreach (var cards in new[] { then, five })
                    {
                        strip.Take(cards);
                        for (var i = 0; i < 40; i++)
                        {
                            if (over) strip.Frame(null, onList: true); else Rest(1, x, y);
                            var (open, list, index) = (strip.Over.Open, strip.Over.Listed, stays ? Array.IndexOf(cards, five[card]) : 0);
                            var (now, high) = (strip.Middle(index), strip.Rects[index].Height);
                            if (strip.Cut || stays && (!open || list != (helped ? $"s{card}" : null) || MathF.Abs(now - at) > 1 || MathF.Abs(high - tall) > 1))
                                return $"in on {bar + 1}, on {card + 1}, {what}{(cards == five ? ", then back" : "")}: open {open}, list {list ?? "-"}, {at} -> {now}, {tall} -> {high} tall, {strip.Rects[0].Y} to {strip.Rects[^1].Bottom} of {strip.Height}";
                        }
                    }
                    // Gone: a moment later every bar is where it was, in a window as tall as before.
                    for (var i = 0; i < 70; i++) strip.Frame(null);
                    strip.Take(five);
                    if (strip.Over.Open || strip.Top != 0 || !strip.Rects.Zip(strip.AtRest).All(r => MathF.Abs(r.First.Y - r.Second.Y) < 0.1f && r.First.Height == r.Second.Height))
                        return $"in on {bar + 1}, on {card + 1}, {what}, then off: the first bar at {strip.Rects[0].Y + strip.Top}, not {strip.AtRest[0].Y}";
                }
        return null;
    }

    /// Points at the rows of a list with more subagents than fit, and says which one that takes for another.
    /// Then what lighting the second one changes beside the text of each.
    private static string? Rows(WatcherLook look, float dpi)
    {
        var card = WatcherArt.Samples()[0];
        card = card with { Session = card.Session with { Subagents = [.. Enumerable.Repeat(card.Session.Subagents[0], 9)] } };
        var s = look.Scale * dpi;
        var list = WatcherArt.List(card, look, dpi, 200 * s, DateTimeOffset.Now);
        var (margin, pitch) = (WatcherArt.ListMargin * dpi, (WatcherArt.RowTitle + WatcherArt.RowState + WatcherArt.RowGap) * s);
        float Y(float row) => margin + (WatcherArt.ListPadV + (WatcherArt.RowTitle + WatcherArt.RowState) / 2) * s + row * pitch;
        int? At(float x, float y) => WatcherArt.RowAt(list, look, dpi, x, y);
        for (var row = 0; row < list.Rows.Count; row++)
            foreach (var y in new[] { row - 0.48f, row, row + 0.48f })
                foreach (var x in new[] { margin + 1, list.Width / 2f, list.Width - margin - 2 })
                    if (At(x, Y(y)) != row) return $"{x},{Y(y)} is on row {At(x, Y(y))}, not {row}";
        var middle = list.Width / 2f;
        if (list.Rows.Count < 3 || list.More == 0 || At(middle, Y(list.Rows.Count)) is not null || At(margin - 1, Y(0)) is not null || At(middle, margin + 1) is not null || At(middle, list.Height - margin + 1) is not null)
            return $"a row beside the {list.Rows.Count} of {list.Width}x{list.Height}, {list.More} more";

        using var dark = new PixelCanvas(list.Width, list.Height);
        using var lit = new PixelCanvas(list.Width, list.Height);
        WatcherArt.DrawList(dark, card, list, look, dpi);
        WatcherArt.DrawList(lit, card, list, look, dpi, 1);
        dark.Flush();
        lit.Flush();
        uint Blue(PixelCanvas canvas, int row) { unsafe { return canvas.Pixels[(int)Y(row) * canvas.Width + (int)(margin + 7 * s)] & 0xFF; } }
        for (var row = 0; row < list.Rows.Count; row++)
            if (row == 1 ? Blue(lit, row) < Blue(dark, row) + 12 : Blue(lit, row) != Blue(dark, row)) return $"row {row} at {s}: {Blue(dark, row)} -> {Blue(lit, row)}";
        return null;
    }

    /// The strip under a pointer, frame by frame as the overlay plays it, without a window or a clock.
    private sealed class PlayedStrip
    {
        private readonly WatcherCard[] _first;
        private readonly WatcherLook _look;
        private readonly float _dpi;
        private readonly int _tall;
        private WatcherPose[] _poses = [];
        private int _frame;

        public PlayedStrip(WatcherCard[] cards, WatcherLook look, float dpi)
        {
            (_first, _look, _dpi) = (cards, look, dpi);
            (Width, _tall) = WatcherArt.Box(cards.Length, look, dpi);
            AtRest = WatcherArt.Rects([.. cards.Select(_ => new WatcherPose(0))], look, dpi, Width, _tall);
            Restart();
        }

        public WatcherCard[] Cards { get; private set; } = [];
        public int Width { get; }
        public int Height { get; private set; }
        /// How far down from where it was the window begins now: its middle stays where it is on the screen.
        public int Top => (_tall - Height) / 2;
        public int Edge => _look.LeftSide ? 3 : Width - 4;
        public WatcherBox[] AtRest { get; }
        /// Where the cards lie in the window.
        public WatcherBox[] Rects { get; private set; } = [];
        public WatcherHover Over { get; private set; } = new();
        public bool Cut => Rects[0].Y < 0 || Rects[^1].Bottom > Height;
        /// Where a card's middle is on the screen, down from where the window began.
        public float Middle(int card) => Top + Rects[card].Y + Rects[card].Height / 2;

        public void Restart() => (Over, Cards, _poses, Rects, Height, _frame) = (new(), _first, new WatcherPose[_first.Length], AtRest, _tall, 0);

        /// The sessions that run now, as the overlay's Place takes them in.
        public void Take(WatcherCard[] cards)
        {
            Over.Keep(Cards, Rects, Height, cards);
            _poses = [.. cards.Select(c => Array.FindIndex(Cards, old => old.Session.Id == c.Session.Id) is >= 0 and var i ? _poses[i] : default)];
            Cards = cards;
            (_, Height) = Over.Box(cards, _look, _dpi);
            if (Over.Listed is { } listed && !cards.Any(c => c.Session.Id == listed)) Over.CloseList();
            Rects = WatcherArt.Rects(_poses, _look, _dpi, Width, Height, Over.Shift(cards, _poses, _look, _dpi));
        }

        /// One frame, 15 ms, with the pointer at a point of the window as it was at first, or nowhere on it.
        public void Frame(Win32.POINT? pointer, bool onList = false)
        {
            Win32.POINT? at = pointer is { } p ? new Win32.POINT { X = p.X, Y = p.Y - Top } : null;
            Over.Look(at, onList, Cards, Rects, _look, _dpi, Width, Height, TimeSpan.FromMilliseconds(15 * _frame++));
            var targets = Over.Targets(Cards.Length, _look, _dpi);
            var closed = true;
            for (var i = 0; i < _poses.Length; i++)
            {
                var next = _poses[i].Proximity + (targets[i] - _poses[i].Proximity) * 0.24f;
                if (MathF.Abs(targets[i] - next) < 0.004f) next = targets[i];
                closed &= next == 0;
                _poses[i] = new WatcherPose(next);
            }
            Over.Settle(Cards, _look, _dpi, 0.24f, closed);
            Rects = WatcherArt.Rects(_poses, _look, _dpi, Width, Height, Over.Shift(Cards, _poses, _look, _dpi));
        }
    }

    /// The strip and the list of a card's subagents as real windows, on the left edge, with a pointer of
    /// the test's own: the real one never moves. Nothing to check while an app is full screen, or
    /// something else lies over the strip there.
    private static async Task WatcherListChecksAsync()
    {
        const uint move = 0x200, down = 0x201, up = 0x202, rightUp = 0x205, leave = 0x2A3;
        // The first one has two subagents, the third none.
        IReadOnlyList<WatcherCard> cards = [.. WatcherArt.Samples().Select(c => c with { Session = c.Session with { Subagents = [.. c.Session.Subagents.Select((a, i) => a with { Id = $"a{i}" })] } })];
        var id = cards[0].Session.Id;
        var look = WatcherLook.Default with { LeftSide = true };
        long pointer = Pack(-5000, -5000);
        var jumps = new System.Collections.Concurrent.ConcurrentQueue<string>();
        var (jumpedTo, menuOf) = (0, (string?)null);
        using var overlay = new WatcherOverlay
        {
            Cursor = () => { var at = Interlocked.Read(ref pointer); return new Win32.POINT { X = (int)(at >> 32), Y = (int)at }; },
            Jump = (session, subagent) =>
            {
                Volatile.Write(ref jumpedTo, session.Pid);
                jumps.Enqueue(subagent is null ? session.Id : $"{session.Id}/{subagent.Thread?.Id ?? subagent.Id}");
            },
            Menu = (session, _, _) => Volatile.Write(ref menuOf, session.Id),
        };
        overlay.Show(new WatcherOverlay.Content(cards, look, 0));
        var (strip, list, _, _) = overlay.Probe;
        await Until(() => Win32.IsWindowVisible(strip), 2000);
        await Task.Delay(100);
        Win32.GetWindowRect(strip, out var box);
        var dpi = Win32.GetDpiForWindow(strip) / 96f;
        var edge = Middle(Lies(2, null));
        if (!Win32.IsWindowVisible(strip) || At(edge) != strip)
        {
            Check("resting on a card with subagents lists them (not checked: something covers the strip)", WatcherOverlay.FullScreenAppRunning() || Win32.IsWindowVisible(strip), "the strip never showed");
            return;
        }

        // Open at the edge, on a card without subagents: no list, however long.
        Move(strip, edge);
        await Task.Delay(450);
        var none = overlay.Probe.Listed;
        // The far end of the first card, well past the zone that opened them.
        var level = Middle(Lies(0, edge.Y)).Y;
        var first = Lies(0, level);
        var end = new Win32.POINT { X = (int)(first.Right - 2 * dpi), Y = level };
        Move(strip, end);
        await Task.Delay(100);
        var early = overlay.Probe.Listed;
        var opened = await Until(() => overlay.Probe.Listed == id && Win32.IsWindowVisible(list), 1500);
        await Task.Delay(300);
        Check("resting on a card with subagents lists them, a pass or a card without any does not", none is null && early is null && opened, $"{none ?? "-"}, {early ?? "-"}, {overlay.Probe.Listed ?? "-"}");

        Win32.GetWindowRect(list, out var panel);
        var across = Enumerable.Range((int)first.X, Math.Max(1, panel.Right - (int)first.X - 2)).Select(x => new Win32.POINT { X = x, Y = level });
        var along = Enumerable.Range((int)first.Y, (int)(Lies(cards.Count - 1, level).Bottom - first.Y)).Select(y => new Win32.POINT { X = (int)(box.Left + 140 * dpi), Y = y });
        var holes = across.Concat(along).Where(at => At(at) is var under && under != strip && under != list).ToList();
        Check("the list stands beside its card, and the pointer finds no hole on the way to it or to the other cards",
            holes.Count == 0 && panel.Left + WatcherArt.ListMargin * dpi > first.Right && panel.Top < level && panel.Bottom > level, $"holes {string.Join(" ", holes.Take(5).Select(h => $"{h.X},{h.Y}"))}, card {first}, list {panel.Left},{panel.Top} {panel.Width}x{panel.Height}");

        // Over to the list: it stays. A click there jumps to the session, and the list gets out of the way;
        // one beside the panel, on what lies under its unseen margin, does nothing.
        var read = new Win32.POINT { X = panel.Left + panel.Width / 2, Y = panel.Top + panel.Height / 2 };
        Move(list, read);
        Win32.PostMessageW(strip, leave, 0, 0);
        Click(list, new Win32.POINT { X = read.X, Y = panel.Top + 3 });
        await Task.Delay(450);
        var (stays, missed, unlit) = (overlay.Probe.Listed, jumps.Count, overlay.Probe.Lit is null);
        Click(list, read);
        var gone = await Until(() => overlay.Probe.Listed is null && !Win32.IsWindowVisible(list), 1000);
        Check("the list stays under the pointer, and a click on it jumps to its session", stays == id && missed == 0 && unlit && gone && jumps.SequenceEqual([id]), $"{stays ?? "-"}, beside it {missed}, unlit {unlit}, gone {gone}, jumps {string.Join(",", jumps)}");

        // A click on the card: the list is not to lie over the window that comes up, now or in a moment.
        // It is back once the pointer has been somewhere else.
        var before = await OpenAsync();
        Click(strip, end);
        var away = await Until(() => overlay.Probe.Listed is null && !Win32.IsWindowVisible(list), 1000);
        await Task.Delay(450);
        Move(strip, end with { X = end.X - 3 });
        await Task.Delay(400);
        var quiet = overlay.Probe.Listed;
        Check("a click on a card puts its list away until the pointer has left the card", before && away && quiet is null && jumps.SequenceEqual([id, id]) && await OpenAsync(), $"before {before}, away {away}, then {quiet ?? "-"}, jumps {string.Join(",", jumps)}");

        // Down to the next card, which has none: the list closes, and the cards stay, although the pointer
        // is far from the edge.
        var next = Lies(1, level);
        var aside = new Win32.POINT { X = (int)(next.Right - 6 * dpi), Y = Middle(next).Y };
        Move(strip, aside);
        var closed = await Until(() => overlay.Probe.Listed is null, 1000);
        await Task.Delay(300);
        Check("from a list to a card without one, the list closes and the cards stay open", closed && At(aside) == strip, $"closed {closed}");

        // Off to somewhere else: from the card a moment later, as it may be the way to the list; from the
        // list at once.
        var again = await OpenAsync();
        var off = new Win32.POINT { X = panel.Right + 600, Y = level };
        Interlocked.Exchange(ref pointer, Pack(off.X, off.Y));
        Win32.PostMessageW(strip, leave, 0, 0);
        await Task.Delay(80);
        var lingers = overlay.Probe.Listed;
        var both = await Until(() => overlay.Probe.Listed is null, 1000);
        await Task.Delay(300);
        both &= At(end) != strip && At(end) != list;
        var last = await OpenAsync();
        Move(list, read);
        Win32.PostMessageW(strip, leave, 0, 0);
        await Task.Delay(100);
        last &= overlay.Probe.Listed == id;
        Interlocked.Exchange(ref pointer, Pack(off.X, off.Y));
        Win32.PostMessageW(list, leave, 0, 0);
        var atOnce = await Until(() => overlay.Probe.Listed is null, 200);
        Check("off the card, the list and the cards close a moment later, and off the list at once",
            again && lingers == id && both && last && atOnce, $"again {again}, lingers {lingers ?? "-"}, both {both}, last {last}, at once {atOnce}");

        // A right click on the list: its menu comes up under the pointer, and the list stays beside its
        // card as long as that is up.
        var asked = await OpenAsync();
        Move(list, read);
        Win32.PostMessageW(strip, leave, 0, 0);
        asked &= await MenuAsync(list, read);
        Interlocked.Exchange(ref pointer, Pack(off.X, off.Y));
        Win32.PostMessageW(list, leave, 0, 0);
        await Task.Delay(450);
        var kept = overlay.Probe.Listed;
        overlay.MenuClosed(picked: false);
        Check("the list stays while its card's menu is up, and closes with it", asked && kept == id && await Until(() => overlay.Probe.Listed is null, 200), $"asked {asked}, kept {kept ?? "-"}, then {overlay.Probe.Listed ?? "-"}");

        // The menu goes and the pointer is still on the card: the list stays, unless a command was picked.
        // That may have brought up a window, as a click on the card does.
        asked = await OpenAsync() && await MenuAsync(strip, end);
        overlay.MenuClosed(picked: false);
        await Task.Delay(450);
        kept = overlay.Probe.Listed;
        asked &= await MenuAsync(strip, end);
        overlay.MenuClosed(picked: true);
        away = await Until(() => overlay.Probe.Listed is null && !Win32.IsWindowVisible(list), 1000);
        await Task.Delay(450);
        Check("a command from a card's menu puts its list away as a click does, a menu only closed leaves it", asked && kept == id && away && overlay.Probe.Listed is null && At(end) == strip, $"asked {asked}, kept {kept ?? "-"}, away {away}, then {overlay.Probe.Listed ?? "-"}");

        // T3 Code ends and starts the process of a session while nothing else about it changes.
        overlay.Show(new WatcherOverlay.Content([.. cards.Select(c => c with { Session = c.Session with { Pid = 7 } })], look, 0));
        var moved = await OpenAsync();
        Click(strip, end);
        Check("a click goes to the process its session runs in now", moved && await Until(() => Volatile.Read(ref jumpedTo) == 7, 500), $"listed {moved}, process {jumpedTo}");

        // T3 Code runs the session: a subagent with a thread of its own lights up under the pointer, and a click
        // opens that. One without (the last) is as the rest of the list. A row pressed counts on that row only.
        WatchedSubagent[] threads = [.. cards[0].Session.Subagents, new(T3CodeThreads.Kind, SessionState.Thinking) { Thread = new T3Thread("t3") }, new(T3CodeThreads.Kind, null)];
        overlay.Show(new WatcherOverlay.Content([cards[0] with { Session = cards[0].Session with { Entrypoint = T3CodeThreads.Entrypoint, Subagents = threads } }, .. cards.Skip(1)], look, 0));
        jumps.Clear();
        var lights = new List<int?>();
        for (var i = 0; i < threads.Length; i++)
        {
            await OnRowAsync(i);
            lights.Add(overlay.Probe.Lit);
            if (i == 1)
            {
                Win32.PostMessageW(list, down, 0, In(list, Row(1)));
                Win32.PostMessageW(list, up, 0, In(list, Row(2)));
            }
            Click(list, Row(i));
            await Until(() => jumps.Count > i, 500);
        }
        Check("a click on a subagent with a thread of its own opens that, and it is lit under the pointer", lights.SequenceEqual([0, 1, 2, null]) && jumps.SequenceEqual([$"{id}/a0", $"{id}/a1", $"{id}/t3", id]),
            $"lit {string.Join(",", lights.Select(l => l?.ToString() ?? "-"))}, jumps {string.Join(",", jumps)}");
        // The menu is the card's, so no row is lit while it is up, nor with the pointer back on the card.
        await OnRowAsync(1);
        lights = [overlay.Probe.Lit];
        asked = await MenuAsync(list, Row(1));
        await Task.Delay(150);
        lights.Add(overlay.Probe.Lit);
        overlay.MenuClosed(picked: false);
        await Task.Delay(150);
        lights.Add(overlay.Probe.Lit);
        Move(strip, end);
        Win32.PostMessageW(list, leave, 0, 0);
        await Task.Delay(150);
        lights.Add(overlay.Probe.Lit);
        Check("a row is lit only while a click would open it", asked && lights.SequenceEqual([1, null, 1, null]) && overlay.Probe.Listed == id, $"asked {asked}, lit {string.Join(",", lights.Select(l => l?.ToString() ?? "-"))}");

        // Straight at the marks beside the first of the six bars, the farthest from the middle.
        await LeaveAsync();
        var rested = Lies(0, null);
        Move(strip, new Win32.POINT { X = (int)(rested.Right + 4 * dpi), Y = Middle(rested).Y });
        var atMarks = await Until(() => overlay.Probe.Listed is not null, 1500) && overlay.Probe.Listed == id;
        Check("pointing at the marks beside a bar lists that session's subagents", atMarks, overlay.Probe.Listed ?? "-");

        // Two of four are done while the pointer rests on the first row: the list stays as tall as it is under
        // it, and gets shorter once the pointer is back on the card.
        WatcherCard[] With(int subagents) => [cards[0] with { Session = cards[0].Session with { Subagents = [.. Enumerable.Repeat(cards[0].Session.Subagents[0], subagents)] } }, .. cards.Skip(1)];
        await LeaveAsync();
        overlay.Show(new WatcherOverlay.Content(With(4), look, 0));
        var reading = await OpenAsync();
        Win32.GetWindowRect(list, out var four);
        var row = new Win32.POINT { X = four.Left + four.Width / 2, Y = (int)(four.Top + (WatcherArt.ListMargin + (WatcherArt.ListPadV + WatcherArt.RowTitle / 2) * look.Scale) * dpi) };
        Move(list, row);
        Win32.PostMessageW(strip, leave, 0, 0);
        overlay.Show(new WatcherOverlay.Content(With(2), look, 0));
        await Task.Delay(450);
        reading &= overlay.Probe.Listed == id && At(row) == list;
        Win32.GetWindowRect(list, out var same);
        Move(strip, end);
        Win32.PostMessageW(list, leave, 0, 0);
        var shorter = await Until(() => { Win32.GetWindowRect(list, out var two); return two.Height < four.Height; }, 1500);
        Check("subagents that finish do not take the list from under the pointer", reading && (same.Top, same.Height) == (four.Top, four.Height) && shorter && overlay.Probe.Listed == id,
            $"reading {reading}, {four.Top}+{four.Height} -> {same.Top}+{same.Height}, shorter {shorter}, {overlay.Probe.Listed ?? "-"}");

        // The last subagent is done while its list is read.
        overlay.Show(new WatcherOverlay.Content([.. cards.Select(c => c with { Session = c.Session with { Subagents = [] } })], look, 0));
        Check("the list closes with the last subagent", await Until(() => overlay.Probe.Listed is null, 1000));

        // On the last card, well past the zone that opened the strip, while others end: the first, which
        // makes the window lower, and then two more, one of them the third, which it opened around.
        await LeaveAsync();
        overlay.Show(new WatcherOverlay.Content(cards, look, 0));
        Move(strip, edge);
        await Task.Delay(300);
        var low = Middle(Lies(5, Middle(Lies(5, edge.Y)).Y));
        Move(strip, low);
        await Task.Delay(300);
        jumps.Clear();
        var rests = new List<bool> { At(low) == strip };
        foreach (var ended in new[] { 1, 3 })
        {
            overlay.Show(new WatcherOverlay.Content([.. cards.Skip(ended)], look, 0));
            await Task.Delay(400);
            rests.Add(At(low) == strip);
            Click(strip, low);
            await Task.Delay(60);
        }
        Check("a card stays under the pointer while the sessions above it end", rests.All(r => r) && jumps.SequenceEqual([cards[5].Session.Id, cards[5].Session.Id]), $"{string.Join(", ", rests)}, jumps {string.Join(",", jumps)}");

        // In at the edge, on the third bar, over to the end of the first card, and a moment there: longer
        // than a list that was on its way out takes to go.
        async Task<bool> OpenAsync()
        {
            Move(strip, edge);
            await Task.Delay(300);
            Move(strip, end);
            var listed = await Until(() => overlay.Probe.Listed == id && Win32.IsWindowVisible(list), 1500);
            await Task.Delay(200);
            return listed && overlay.Probe.Listed == id;
        }
        // The middle of a row of the list, and the pointer over to it from the card.
        Win32.POINT Row(int row)
        {
            Win32.GetWindowRect(list, out var at);
            return new Win32.POINT { X = at.Left + at.Width / 2, Y = (int)(at.Top + (WatcherArt.ListMargin + (WatcherArt.ListPadV + WatcherArt.RowTitle + row * (WatcherArt.RowTitle + WatcherArt.RowState + WatcherArt.RowGap)) * look.Scale) * dpi) };
        }
        async Task OnRowAsync(int row)
        {
            await OpenAsync();
            Move(list, Row(row));
            Win32.PostMessageW(strip, leave, 0, 0);
            await Task.Delay(150);
        }
        // Away from it, until every card is a bar again.
        async Task LeaveAsync()
        {
            Interlocked.Exchange(ref pointer, Pack(off.X, off.Y));
            Win32.PostMessageW(strip, leave, 0, 0);
            await Task.Delay(700);
        }
        async Task<bool> MenuAsync(nint window, Win32.POINT on)
        {
            Volatile.Write(ref menuOf, null);
            Win32.PostMessageW(window, rightUp, 0, In(window, on));
            return await Until(() => Volatile.Read(ref menuOf) == id, 500);
        }
        // Where a card lies on the screen: at rest, or open for a pointer at this height that came in on the third.
        WatcherBox Lies(int index, int? level)
        {
            var poses = cards.Select(_ => new WatcherPose(0)).ToArray();
            var (held, shift) = (Middle(WatcherArt.Rects(poses, look, dpi, 0, 0)[2]).Y, 0);
            if (level is { } y)
            {
                poses = [.. WatcherArt.Proximities(cards.Count, 2 + (y - box.Top - box.Height / 2f - held) / WatcherArt.Pitch(look, dpi), look, dpi).Select(p => new WatcherPose(p))];
                shift = held - Middle(WatcherArt.Rects(poses, look, dpi, 0, 0)[2]).Y;
            }
            var r = WatcherArt.Rects(poses, look, dpi, box.Width, box.Height, shift)[index];
            return r with { X = r.X + box.Left, Y = r.Y + box.Top };
        }
        static Win32.POINT Middle(WatcherBox r) => new() { X = (int)(r.X + r.Width / 2), Y = (int)(r.Y + r.Height / 2) };
        static nint At(Win32.POINT at) => Win32.WindowFromPoint(at);
        static long Pack(int x, int y) => ((long)x << 32) | (uint)y;
        static async Task<bool> Until(Func<bool> done, int ms)
        {
            for (var i = 0; i < ms / 20 && !done(); i++) await Task.Delay(20);
            return done();
        }
        void Move(nint window, Win32.POINT to)
        {
            Interlocked.Exchange(ref pointer, Pack(to.X, to.Y));
            Win32.PostMessageW(window, move, 0, In(window, to));
        }
        static void Click(nint window, Win32.POINT on)
        {
            Win32.PostMessageW(window, down, 0, In(window, on));
            Win32.PostMessageW(window, up, 0, In(window, on));
        }
        // A point of the screen as a mouse message to this window has it.
        static nint In(nint window, Win32.POINT to)
        {
            Win32.GetWindowRect(window, out var at);
            return ((nint)(to.Y - at.Top) << 16) | (nint)((to.X - at.Left) & 0xFFFF);
        }
    }
}
