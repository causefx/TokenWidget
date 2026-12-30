using Microsoft.Data.Sqlite;
using TokenWidget.Core.Activity;
using Xunit;

public sealed class T3CodeThreadsTests : IDisposable
{
    private static readonly DateTimeOffset T = new(2026, 12, 23, 12, 0, 0, TimeSpan.Zero);
    private readonly string _file = Path.Combine(Path.GetTempPath(), "tw-t3-" + Guid.NewGuid().ToString("N") + ".sqlite");

    public void Dispose()
    {
        foreach (var end in new[] { "", "-wal", "-shm", ".environment" }) File.Delete(_file + end);
    }

    private static WatchedSession Session(string id, SessionState state, string account = "", params string[] subagents) =>
        new(id, @"C:\code\desert-crow", state, T, T) { Entrypoint = T3CodeThreads.Entrypoint, Account = account, Subagents = [.. subagents.Select(kind => new WatchedSubagent(kind, SessionState.Thinking))] };

    private static (string Id, SessionState State, string Subagents)[] Fold(WatchedSession[] sessions, params T3Child[] children) =>
        [.. T3CodeThreads.Fold(sessions, children, T).Select(s => (s.Id, s.State, string.Join(",", s.Subagents.Select(a => a.Kind))))];

    [Fact]
    public void AChildIsAMarkOnItsParentWhileItWorks()
    {
        var link = new T3Child("parent", "child", true);
        // The parent ended its turn to wait for it: not done. Which account runs the child does not matter.
        Assert.Equal([("parent", SessionState.Subagent, "T3 Code")], Fold([Session("parent", SessionState.Idle, "work"), Session("child", SessionState.ToolExec)], link));
        // The parent goes on by itself meanwhile, with a subagent of its own; the child has one too.
        Assert.Equal([("parent", SessionState.Thinking, "Explore,T3 Code,Plan")],
            Fold([Session("parent", SessionState.Thinking, "", "Explore"), Session("child", SessionState.Subagent, "", "Plan")], link));
        // Over: no mark, and its idle session does not come back as a bar.
        Assert.Equal([("parent", SessionState.Idle, "")], Fold([Session("parent", SessionState.Idle), Session("child", SessionState.Idle)], link with { Running = false }));
        // Given more to do later.
        Assert.Equal([("parent", SessionState.Subagent, "T3 Code")], Fold([Session("parent", SessionState.Idle), Session("child", SessionState.Thinking)], link with { Running = false }));
        // Its session is as old as its last line says.
        var folded = T3CodeThreads.Fold([Session("parent", SessionState.Idle), Session("child", SessionState.ToolExec) with { LastUpdate = T.AddMinutes(3) }], [link], T);
        Assert.Equal(T.AddMinutes(3), folded[0].LastUpdate);
        // What it does is on the parent's card; nothing is said while T3 Code alone knows it runs.
        Assert.Equal(SessionState.ToolExec, Assert.Single(folded[0].Subagents).State);
        Assert.Null(Assert.Single(T3CodeThreads.Fold([Session("parent", SessionState.Idle), Session("child", SessionState.Idle)], [link], T)[0].Subagents).State);
    }

    [Fact]
    public void AChildThatNeedsYouMakesItsParentNeedYou() =>
        Assert.Equal([("parent", SessionState.Waiting, "T3 Code")],
            Fold([Session("parent", SessionState.Thinking), Session("child", SessionState.Waiting)], new T3Child("parent", "child", true)));

    [Fact]
    public void AChildWithoutAClaudeSessionCountsAndOneWithoutItsParentStandsAlone()
    {
        // Another provider's agent, or two that have only just started.
        Assert.Equal([("parent", SessionState.Subagent, "T3 Code")], Fold([Session("parent", SessionState.Idle)], new T3Child("parent", "codex-1", true)));
        Assert.Equal([("parent", SessionState.Subagent, "T3 Code,T3 Code")],
            Fold([Session("parent", SessionState.Idle)], new T3Child("parent", null, true), new T3Child("parent", null, true)));
        Assert.Equal([("child", SessionState.ToolExec, "")], Fold([Session("child", SessionState.ToolExec)], new T3Child("closed", "child", true)));
        Assert.Equal([("other", SessionState.Idle, "")], Fold([Session("other", SessionState.Idle)]));
    }

    [Fact]
    public void AParentGoesOnWithTheResultOfAChildThatIsJustDone()
    {
        var done = new T3Child("parent", "child", false) { Ended = T.AddSeconds(-3) };
        var child = Session("child", SessionState.Idle);
        SessionState Parent(WatchedSession parent, DateTimeOffset now) => Assert.Single(T3CodeThreads.Fold([parent, child], [done], now)).State;
        // Its turn ended long before the child's: not done, T3 Code is about to hand it the result.
        var waits = Session("parent", SessionState.Idle) with { TurnAt = T.AddMinutes(-4) };
        Assert.Equal(SessionState.Thinking, Parent(waits, T));
        Assert.Equal(SessionState.Thinking, Parent(waits with { TurnAt = null }, T));
        // It has had it, and is done; or it never went on.
        Assert.Equal(SessionState.Idle, Parent(waits with { TurnAt = T.AddSeconds(-1) }, T));
        Assert.Equal(SessionState.Idle, Parent(waits, T + T3CodeThreads.Handover));
        Assert.Equal(SessionState.Waiting, Parent(waits with { State = SessionState.Waiting }, T));
    }

    [Fact]
    public void AThreadWithoutAProcessWaitsAsLongAsSomethingWorksForIt()
    {
        static string Resting(WatchedSession[] sessions, params T3Child[] children) =>
            string.Join(", ", T3CodeThreads.Resting(sessions, children, T).Select(r => $"{r.Key} < {r.Value?.Id ?? "-"}").Order());
        WatchedSession[] one = [Session("child", SessionState.ToolExec)];
        Assert.Equal("parent < child", Resting(one, new T3Child("parent", "child", true)));
        // Just done: T3 Code stops its process at once, and the parent's own takes a moment to come.
        T3Child done = new("parent", "child", false) { Ended = T.AddSeconds(-9) }, other = new("parent", "gone", false) { Ended = T.AddSeconds(-9) };
        Assert.Equal("parent < child", Resting(one, done));
        Assert.Equal("parent < -", Resting([], done));
        Assert.Equal("parent < -, top < -", Resting([], new T3Child("top", "parent", true), done));
        // With another task still at work there is a way to T3 Code's window, whichever comes first.
        Assert.Equal("parent < child, top < child", Resting(one, new T3Child("top", "parent", true), other, new T3Child("parent", "child", true)));
        Assert.Equal("parent < child", Resting(one, new T3Child("parent", "child", true), other));
        // Done a while ago, not known to run by any process here, and with the parent there.
        Assert.Equal("", Resting(one, done with { Ended = T - T3CodeThreads.Handover }));
        Assert.Equal("", Resting(one, new T3Child("parent", "child", false), new T3Child("parent", "gone", true), new T3Child("parent", null, true)));
        Assert.Equal("", Resting([.. one, Session("parent", SessionState.Idle)], new T3Child("parent", "child", true)));
        Assert.Equal("", Resting([Session("parent", SessionState.Idle)], done));
        // Its own parent waits too, whichever comes first in the database; a loop ends.
        Assert.Equal("parent < child, top < child", Resting(one, new T3Child("top", "parent", true), new T3Child("parent", "child", true)));
        Assert.Equal("a < child, b < child", Resting(one, new T3Child("a", "b", true), new T3Child("b", "a", true), new T3Child("b", "child", true)));
        Assert.Equal("", Resting(one, new T3Child("a", "a", true)));
    }

    [Fact]
    public void ChildrenOfChildrenCountAtTheTopAndALoopEndsNowhere()
    {
        WatchedSession[] three = [Session("a", SessionState.Idle), Session("b", SessionState.Idle), Session("c", SessionState.ToolExec)];
        Assert.Equal([("a", SessionState.Subagent, "T3 Code,T3 Code")], Fold(three, new T3Child("b", "c", true), new T3Child("a", "b", true)));
        // Never in T3 Code, but a broken database must not hang or empty the strip.
        Assert.NotEmpty(Fold(three, new T3Child("a", "b", true), new T3Child("b", "c", true), new T3Child("c", "a", true)));
        Assert.Equal(3, Fold(three, new T3Child("a", "a", true)).Length);
        // One child asked twice is one mark.
        Assert.Equal([("a", SessionState.Subagent, "T3 Code"), ("c", SessionState.ToolExec, "")], Fold(three, new T3Child("a", "b", false), new T3Child("a", "b", true)));
    }

    [Fact]
    public void EachChildSaysItsTaskAndItsOwnSubagentsComeRightAfterIt()
    {
        var parent = Session("parent", SessionState.Thinking) with
        {
            Subagents =
            [
                new("general-purpose", SessionState.Subagent) { Task = "Compare the flows", Since = T.AddMinutes(-20) },
                new("Explore", SessionState.Thinking) { Task = "Find the login page", Since = T.AddMinutes(-4), Level = 1 },
                new("Explore", SessionState.ToolExec) { Task = "Find the header", Since = T.AddMinutes(-7) },
            ],
        };
        var child = Session("child", SessionState.Subagent, "work") with { Model = "claude-opus-5-5", Subagents = [new("Plan", SessionState.Subagent), new("web-fetch", SessionState.Thinking) { Level = 1 }] };
        var folded = T3CodeThreads.Fold([parent, child, Session("deep", SessionState.Idle, "work", "web-fetch")],
        [
            // Asked more than once: the run that is not over counts, or the last one.
            new("parent", "child", false) { Title = "Fix the header", Since = T.AddMinutes(-50) },
            new("parent", "child", true) { Title = "Fix the header again", Model = "claude-haiku-5-5", Since = T.AddMinutes(-9), Thread = new("t2") },
            new("parent", null, true) { Title = "Draw a logo", Model = "gemini-4-hydrogen", Since = T.AddMinutes(-6) },
            // Done itself, by T3 Code's word and its own, with a subagent of its own still at work.
            new("child", "deep", false) { Title = "Look it up", Since = T.AddMinutes(-3) },
        ], T);
        Assert.Equal(
        [
            // One that a subagent started stays with that, whatever began in between.
            new("general-purpose", SessionState.Subagent) { Task = "Compare the flows", Since = T.AddMinutes(-20) },
            new("Explore", SessionState.Thinking) { Task = "Find the login page", Since = T.AddMinutes(-4), Level = 1 },
            // The model is the one that answers, and the time and account are the child's own.
            new(T3CodeThreads.Kind, SessionState.Subagent) { Task = "Fix the header again", Model = "claude-opus-5-5", Since = T.AddMinutes(-9), Account = "work", Thread = new("t2") },
            new("Plan", SessionState.Subagent) { Account = "work", Level = 1 },
            new("web-fetch", SessionState.Thinking) { Account = "work", Level = 2 },
            new("web-fetch", SessionState.Thinking) { Account = "work", Level = 1 },
            new("Explore", SessionState.ToolExec) { Task = "Find the header", Since = T.AddMinutes(-7) },
            new(T3CodeThreads.Kind, null) { Task = "Draw a logo", Model = "gemini-4-hydrogen", Since = T.AddMinutes(-6) },
        ], Assert.Single(folded).Subagents);

        // Both runs are over, and its session works on: the last one's title, wherever the database has it.
        T3Child[] runs = [new("parent", "child", false) { Title = "Second", Since = T.AddMinutes(-9) }, new("parent", "child", false) { Title = "First", Since = T.AddMinutes(-50) }];
        Assert.Equal("Second", Assert.Single(Assert.Single(T3CodeThreads.Fold([Session("parent", SessionState.Idle), Session("child", SessionState.Thinking)], runs, T)).Subagents).Task);
    }

    private void Write(params string[] sql)
    {
        using var db = new SqliteConnection($"Data Source={_file};Pooling=False");
        db.Open();
        using var command = db.CreateCommand();
        command.CommandText = string.Join(";\n", sql);
        command.ExecuteNonQuery();
    }

    /// A thread and the session it is on, and one it was on before.
    private static string Thread(string thread, string native) =>
        $"INSERT INTO orchestration_v2_projection_threads VALUES ('{thread}', 'p-{thread}');\n" + Before(thread, native, "p");

    private static string Before(string thread, string native, string id = "old") =>
        $"INSERT INTO orchestration_v2_projection_provider_threads VALUES ('{id}-{thread}', '{thread}', '{{\"nativeThreadRef\":{{\"nativeId\":\"{native}\"}}}}')";

    private static string Task(string id, string parent, string child, string origin, string status, string payload = "{}") =>
        $"INSERT INTO orchestration_v2_projection_subagents VALUES ('{id}', '{parent}', {child}, '{origin}', '{status}', {(status == "running" ? "NULL" : "'2026-12-23'")}, '{payload}')";

    private static readonly string[] Tables =
    [
        "PRAGMA journal_mode=WAL",
        "CREATE TABLE orchestration_v2_projection_threads (thread_id TEXT PRIMARY KEY, active_provider_thread_id TEXT)",
        "CREATE TABLE orchestration_v2_projection_provider_threads (provider_thread_id TEXT PRIMARY KEY, thread_id TEXT, payload_json TEXT NOT NULL)",
        "CREATE TABLE orchestration_v2_projection_subagents (subagent_id TEXT PRIMARY KEY, thread_id TEXT NOT NULL, child_thread_id TEXT, origin TEXT NOT NULL, status TEXT NOT NULL, completed_at TEXT, payload_json TEXT NOT NULL)",
    ];

    [Fact]
    public void AParentT3CodeHasPutToRestKeepsItsBarAndItsPlace()
    {
        var home = Directory.CreateTempSubdirectory("tw-t3-");
        try
        {
            SessionRoot Root(string name) => new(Path.Combine(home.FullName, name, "projects"), Path.Combine(home.FullName, name, "sessions"), name);
            var (main, work) = (Root(""), Root("work"));
            void Runs(SessionRoot root, int pid, string session, bool gone = false, string named = "")
            {
                Directory.CreateDirectory(root.SessionsFolder);
                var entry = Path.Combine(root.SessionsFolder, pid + ".json");
                if (gone) File.Delete(entry);
                else File.WriteAllText(entry, $$"""{"pid":{{pid}},"sessionId":"{{session}}","cwd":"C:\\code\\{{session}}",{{(named.Length > 0 ? $"\"name\":\"Harbor\",\"nameSource\":\"{named}\"," : "")}}"startedAt":{{T.AddMinutes(pid).ToUnixTimeMilliseconds()}},"entrypoint":"t3-code","status":"idle"}""");
            }
            void Log(SessionRoot root, string session, DateTimeOffset began, DateTimeOffset at, string stop)
            {
                var log = Path.Combine(root.ProjectsFolder, "C--code-x", session + ".jsonl");
                Directory.CreateDirectory(Path.GetDirectoryName(log)!);
                File.WriteAllText(log, $$$"""{"type":"assistant","sessionId":"{{{session}}}","cwd":"C:\\code\\{{{session}}}","gitBranch":"dev","timestamp":"{{{at:O}}}","message":{"model":"claude-opus-5-6","stop_reason":"{{{stop}}}","content":[{"type":"tool_use","id":"t","name":"Bash"}]}}""" + "\n"
                    + (session == "parent" ? "{\"type\":\"custom-title\",\"customTitle\":\"Harbor\",\"sessionId\":\"parent\"}\n" : ""));
                File.SetCreationTimeUtc(log, began.UtcDateTime);
                File.SetLastWriteTimeUtc(log, at.UtcDateTime);
            }
            Log(main, "parent", T.AddHours(-2), T.AddMinutes(-9), "end_turn");
            Log(work, "child", T.AddMinutes(-10), T.AddSeconds(-5), "tool_use");
            Log(main, "other", T.AddMinutes(-30), T.AddMinutes(-20), "end_turn");
            Runs(main, 7, "parent", named: "user");
            Runs(work, 8, "child");
            Runs(main, 9, "other");
            Write([.. Tables, Thread("t1", "parent"), Thread("t2", "child"), Task("1", "t1", "'t2'", "app_owned", "running", """{"title":"Draw a lighthouse"}""")]);
            var monitor = new SessionMonitor(_ => DateTimeOffset.UnixEpoch, null, new T3CodeThreads(_file));
            string Scan(DateTimeOffset now) => string.Join(", ", monitor.Scan([main, work], now).Select(s => $"{s.UserName ?? s.Id}{s.Account} {s.Pid} {s.State} {string.Join("+", s.Subagents.Select(a => $"{a.Task} on {a.Account}"))}".TrimEnd()));

            // The oldest thread comes first, whenever its process began.
            Assert.Equal("Harbor 7 Subagent Draw a lighthouse on work, other 9 Idle", Scan(T));
            // Its process is stopped: all that changes is how to get to T3 Code's window.
            Runs(main, 7, "parent", gone: true);
            Assert.Equal("Harbor 8 Subagent Draw a lighthouse on work, other 9 Idle", Scan(T));
            var rests = monitor.Scan([main, work], T)[0];
            Assert.Equal((@"C:\code\parent", "dev", "claude-opus-5-6", T3CodeThreads.Entrypoint), (rests.ProjectPath, rests.GitBranch, rests.Model, rests.Entrypoint));
            // The task is done. T3 Code stops its process, and then starts the parent's again: the same bar in the
            // same place all the while, only without a way to the window, and also when nothing else of it runs.
            Write($"UPDATE orchestration_v2_projection_subagents SET status = 'completed', completed_at = '{T.AddSeconds(1):O}'");
            Log(work, "child", T.AddMinutes(-10), T.AddSeconds(1), "end_turn");
            Runs(work, 8, "child", gone: true);
            Assert.Equal("Harbor 0 Thinking, other 9 Idle", Scan(T.AddSeconds(2)));
            Runs(main, 9, "other", gone: true);
            Assert.Equal("Harbor 0 Thinking", Scan(T.AddSeconds(4)));
            // The new process's entry takes the name for one Claude Code made up.
            Runs(main, 77, "parent", named: "auto");
            Assert.Equal("Harbor 77 Thinking", Scan(T.AddSeconds(6)));
            Log(main, "parent", T.AddHours(-2), T.AddSeconds(22), "end_turn");
            Assert.Equal("Harbor 77 Idle", Scan(T.AddSeconds(23)));
            // Closed: nothing waits any more.
            Runs(main, 77, "parent", gone: true);
            Assert.Equal("", Scan(T.AddSeconds(1) + T3CodeThreads.Handover));
        }
        finally { home.Delete(true); }
    }

    [Fact]
    public void ARowOpensItsOwnThreadAndTheCardItsSessions()
    {
        var threads = new T3CodeThreads(_file, _file + ".environment");
        var session = Session("claude-parent", SessionState.Thinking);
        string? Link(string? agent) => threads.LinkTo(session, agent is null ? null : new WatchedSubagent("Explore", null) { Id = agent });
        Assert.Null(Link("a11"));   // no T3 Code here

        // T3 Code's own ids have "%3A" in them, and a task on another PC has that one's id.
        Write([.. Tables, Before("t1", "claude-before"), Thread("t1", "claude-parent"), Thread("thread:task:command%3Amcp%3A1", "claude-child"),
            Task("1", "t1", "'thread:task:command%3Amcp%3A1'", "app_owned", "running"),
            Task("2", "t1", "NULL", "app_owned", "running", """{"remoteChild":{"environmentId":"env 2","threadId":"t/9"}}"""),
            Task("3", "t1", "'thread:subagent:11'", "provider_native", "running", """{"nativeTaskRef":{"nativeId":"a11"}}"""),
            Task("4", "t1", "'thread:subagent:20'", "provider_native", "running", """{"nativeTaskRef":{"nativeId":"w2"},"workflow":{"agents":[{"agentId":"a21","childThreadId":"thread:subagent:21"},{"agentId":"a22","childThreadId":"thread:subagent:22"},{"agentId":"a23"}]}}"""),
            Task("5", "t1", "'t5'", "provider_native", "running", "{oops")]);
        var tasks = threads.Children().Select(c => new WatchedSubagent(T3CodeThreads.Kind, null) { Thread = c.Thread }).OrderBy(s => s.Thread?.Environment).ToList();
        Assert.Equal([new T3Thread("thread:task:command%3Amcp%3A1"), new T3Thread("t/9", "env 2")], tasks.Select(s => s.Thread!.Value));

        // Which PC this is, T3 Code keeps in a file: without it only the other one's task can be opened.
        Assert.Equal("t3code://threads/env%202/t%2F9", threads.LinkTo(session, tasks[1]));
        Assert.Null(threads.LinkTo(session, tasks[0]));
        File.WriteAllText(_file + ".environment", "env-1\n");
        Assert.Equal("t3code://threads/env-1/thread%3Atask%3Acommand%253Amcp%253A1", threads.LinkTo(session, tasks[0]));

        // Claude Code's own subagents by their id, also those of a workflow. One T3 Code has not heard of, or has
        // no thread for, leads to the session that lists it.
        Assert.Equal("t3code://threads/env-1/thread%3Asubagent%3A11", Link("a11"));
        Assert.Equal("t3code://threads/env-1/thread%3Asubagent%3A22", Link("a22"));
        foreach (var other in new[] { "a23", "a99", null }) Assert.Equal("t3code://threads/env-1/t1", Link(other));
        // A session T3 Code does not have, or the one this thread was on before.
        foreach (var id in new[] { "closed", "claude-before" }) Assert.Null(threads.LinkTo(session with { Id = id }, null));

        // Only in a session T3 Code runs: in a terminal the same subagent has no thread.
        var own = new WatchedSubagent("Explore", null) { Id = "a11" };
        Assert.True(T3CodeThreads.HasThread(session, own) && T3CodeThreads.HasThread(session, tasks[0]));
        Assert.False(T3CodeThreads.HasThread(session, new WatchedSubagent(T3CodeThreads.Kind, null)) || T3CodeThreads.HasThread(session with { Entrypoint = "cli" }, own));
        Assert.Null(threads.LinkTo(session with { Entrypoint = "cli" }, own));

        // An update changed the shape: a task's thread is still known from the last scan, the others are not.
        Write("ALTER TABLE orchestration_v2_projection_subagents RENAME TO moved");
        Assert.Null(Link("a11"));
        Assert.NotNull(threads.LinkTo(session, tasks[0]));
    }

    [Fact]
    public void TheDatabaseSaysWhichSessionsBelongTogether()
    {
        var threads = new T3CodeThreads(_file);
        Assert.Empty(threads.Children());
        Assert.Null(threads.Problem);

        Write([.. Tables,
            // The first two were on another session before: /clear, or a move to another account.
            Before("t1", "claude-parent-before"), Before("t2", "claude-child-before"),
            Thread("t1", "claude-parent"), Thread("t2", "claude-child"), Thread("t3", "claude-done"),
            Task("1", "t1", "'t2'", "app_owned", "running", """{"title":"3D model:\n paper boat","model":"claude-opus-5-6","startedAt":"2026-12-23T11:46:05.519Z","prompt":"never read"}"""),
            Task("2", "t1", "'t3'", "app_owned", "completed", """{"title":"Fix the header","model":"claude-opus-5-6","executedModel":"claude-haiku-5-5","startedAt":1}"""),
            // Two not started yet, one of them with a record that is no JSON, and one Claude Code runs itself, which its own files already say.
            Task("3", "t1", "'t8'", "app_owned", "running"), Task("4", "t1", "NULL", "app_owned", "running", "{oops"), Task("5", "t1", "'t9'", "provider_native", "running")]);
        Assert.Equal(
            [
                new("claude-parent", null, true), new("claude-parent", null, true) { Thread = new("t8") },
                new("claude-parent", "claude-child", true) { Title = "3D model: paper boat", Model = "claude-opus-5-6", Since = new(2026, 12, 23, 11, 46, 5, 519, TimeSpan.Zero), Thread = new("t2") },
                new("claude-parent", "claude-done", false) { Title = "Fix the header", Model = "claude-haiku-5-5", Ended = new(2026, 12, 23, 0, 0, 0, TimeSpan.Zero), Thread = new("t3") },
            ],
            threads.Children().OrderBy(c => c.Session, StringComparer.Ordinal).ThenBy(c => c.Thread?.Id, StringComparer.Ordinal));
        Assert.Null(threads.Problem);

        // An update changed the shape: nothing is found, and the reason is kept for the log.
        Write("ALTER TABLE orchestration_v2_projection_subagents RENAME TO moved");
        Assert.Empty(threads.Children());
        Assert.Contains("orchestration_v2_projection_subagents", threads.Problem);
        File.WriteAllText(_file + "x", "not a database at all, just some text that is long enough to have a header");
        var broken = new T3CodeThreads(_file + "x");
        Assert.Empty(broken.Children());
        Assert.NotNull(broken.Problem);
        File.Delete(_file + "x");
    }
}
