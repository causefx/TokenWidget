using Microsoft.Data.Sqlite;
using TokenWidget.Core.Activity;
using Xunit;

public sealed class T3CodeThreadsTests : IDisposable
{
    private static readonly DateTimeOffset T = new(2026, 12, 23, 12, 0, 0, TimeSpan.Zero);
    private readonly string _file = Path.Combine(Path.GetTempPath(), "tw-t3-" + Guid.NewGuid().ToString("N") + ".sqlite");

    public void Dispose()
    {
        foreach (var end in new[] { "", "-wal", "-shm" }) File.Delete(_file + end);
    }

    private static WatchedSession Session(string id, SessionState state, string account = "", params string[] subagents) =>
        new(id, @"C:\code\desert-crow", state, T, T) { Entrypoint = T3CodeThreads.Entrypoint, Account = account, Subagents = [.. subagents.Select(kind => new WatchedSubagent(kind, SessionState.Thinking))] };

    private static (string Id, SessionState State, string Subagents)[] Fold(WatchedSession[] sessions, params T3Child[] children) =>
        [.. T3CodeThreads.Fold(sessions, children).Select(s => (s.Id, s.State, string.Join(",", s.Subagents.Select(a => a.Kind))))];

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
        var folded = T3CodeThreads.Fold([Session("parent", SessionState.Idle), Session("child", SessionState.ToolExec) with { LastUpdate = T.AddMinutes(3) }], [link]);
        Assert.Equal(T.AddMinutes(3), folded[0].LastUpdate);
        // What it does is on the parent's card; nothing is said while T3 Code alone knows it runs.
        Assert.Equal(SessionState.ToolExec, Assert.Single(folded[0].Subagents).State);
        Assert.Null(Assert.Single(T3CodeThreads.Fold([Session("parent", SessionState.Idle), Session("child", SessionState.Idle)], [link])[0].Subagents).State);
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

    private void Write(params string[] sql)
    {
        using var db = new SqliteConnection($"Data Source={_file};Pooling=False");
        db.Open();
        using var command = db.CreateCommand();
        command.CommandText = string.Join(";\n", sql);
        command.ExecuteNonQuery();
    }

    private static string Thread(string thread, string native) =>
        $"INSERT INTO orchestration_v2_projection_provider_threads VALUES ('p-{thread}', '{thread}', '{{\"nativeThreadRef\":{{\"nativeId\":\"{native}\"}}}}')";

    private static string Task(string id, string parent, string child, string origin, string status) =>
        $"INSERT INTO orchestration_v2_projection_subagents VALUES ('{id}', '{parent}', {child}, '{origin}', '{status}', {(status == "running" ? "NULL" : "'2026-12-23'")})";

    [Fact]
    public void TheDatabaseSaysWhichSessionsBelongTogether()
    {
        var threads = new T3CodeThreads(_file);
        Assert.Empty(threads.Children());
        Assert.Null(threads.Problem);

        Write("PRAGMA journal_mode=WAL",
            "CREATE TABLE orchestration_v2_projection_provider_threads (provider_thread_id TEXT PRIMARY KEY, thread_id TEXT, payload_json TEXT NOT NULL)",
            "CREATE TABLE orchestration_v2_projection_subagents (subagent_id TEXT PRIMARY KEY, thread_id TEXT NOT NULL, child_thread_id TEXT, origin TEXT NOT NULL, status TEXT NOT NULL, completed_at TEXT)",
            Thread("t1", "claude-parent"), Thread("t2", "claude-child"), Thread("t3", "claude-done"),
            Task("1", "t1", "'t2'", "app_owned", "running"), Task("2", "t1", "'t3'", "app_owned", "completed"),
            // Two not started yet, and one Claude Code runs itself, which its own files already say.
            Task("3", "t1", "'t8'", "app_owned", "running"), Task("4", "t1", "NULL", "app_owned", "running"), Task("5", "t1", "'t9'", "provider_native", "running"));
        Assert.Equal(
            [new("claude-parent", null, true), new("claude-parent", null, true), new("claude-parent", "claude-child", true), new("claude-parent", "claude-done", false)],
            threads.Children().OrderBy(c => c.Session, StringComparer.Ordinal));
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
