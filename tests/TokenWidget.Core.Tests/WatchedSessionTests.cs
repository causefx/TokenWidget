using System.Text;
using TokenWidget.Core.Activity;
using Xunit;

public class SessionTailTests
{
    private static readonly DateTimeOffset T = new(2026, 12, 18, 12, 0, 0, TimeSpan.Zero);

    private static string Stamp(DateTimeOffset at) => at.UtcDateTime.ToString("yyyy-MM-ddTHH:mm:ss.fffZ");
    private const string Where = "\"sessionId\":\"s1\",\"cwd\":\"C:\\\\code\\\\web-app\",\"gitBranch\":\"feature/login\"";

    private static string Answer(string stop, DateTimeOffset at, string content = """{"type":"text","text":"hi"}""", int read = 90_000, string model = "claude-opus-5-5") =>
        $$$"""{"type":"assistant",{{{Where}}},"timestamp":"{{{Stamp(at)}}}","message":{"model":"{{{model}}}","stop_reason":{{{(stop.Length == 0 ? "null" : "\"" + stop + "\"")}}},"content":[{{{content}}}],"usage":{"input_tokens":12,"cache_creation_input_tokens":3000,"cache_read_input_tokens":{{{read}}},"output_tokens":500} } }""";
    private static string Tool(string name, DateTimeOffset at) => Answer("tool_use", at, "{\"type\":\"tool_use\",\"name\":\"" + name + "\",\"input\":{ } }");
    private static string Prompt(string text, DateTimeOffset at, bool meta = false) =>
        $$$"""{"type":"user",{{{Where}}},{{{(meta ? "\"isMeta\":true," : "")}}}"timestamp":"{{{Stamp(at)}}}","message":{"role":"user","content":"{{{text}}}"}}""";
    private static string ToolResult(DateTimeOffset at) =>
        $$$"""{"type":"user",{{{Where}}},"timestamp":"{{{Stamp(at)}}}","message":{"role":"user","content":[{"tool_use_id":"t1","type":"tool_result","content":"ok"}]}}""";
    private static string TurnEnd(DateTimeOffset at) => $$$"""{"type":"system","subtype":"stop_hook_summary",{{{Where}}},"timestamp":"{{{Stamp(at)}}}"}""";
    private const string Bookkeeping = """{"type":"last-prompt","lastPrompt":"x"}""" + "\n" + """{"type":"custom-title","customTitle":"Fix the login page"}""" + "\n" + """{"type":"cost-state","totalCostUSD":1.5}""";

    private static SessionTailInfo? Read(params string[] lines) => SessionTail.Read(Encoding.UTF8.GetBytes(string.Join("\n", lines) + "\n"));

    [Fact]
    public void AFinishedTurnIsDoneWithItsFolderBranchModelAndTitle()
    {
        var info = Read(Prompt("fix it", T.AddSeconds(-40)), Answer("end_turn", T.AddSeconds(-1)), TurnEnd(T), Bookkeeping)!;
        Assert.Equal(SessionState.Idle, info.State);
        Assert.Equal(T, info.At);
        Assert.Equal(@"C:\code\web-app", info.Cwd);
        Assert.Equal("feature/login", info.GitBranch);
        Assert.Equal("claude-opus-5-5", info.Model);
        Assert.Equal(("Fix the login page", "Fix the login page"), (info.Title, info.Name));
        Assert.Equal(12 + 3000 + 90_000, info.ContextTokens);
    }

    [Theory]
    [InlineData("Bash", SessionState.ToolExec)]
    [InlineData("Agent", SessionState.Subagent)]
    [InlineData("Task", SessionState.Subagent)]
    [InlineData("AskUserQuestion", SessionState.Waiting)]
    public void AnAnswerAskingForAToolSaysWhichKind(string tool, SessionState expected) =>
        Assert.Equal(expected, Read(Prompt("go", T.AddSeconds(-9)), Tool(tool, T), Bookkeeping)!.State);

    [Fact]
    public void APromptOrAToolResultPutsTheModelOnIt()
    {
        Assert.Equal(SessionState.Thinking, Read(Answer("end_turn", T.AddMinutes(-3)), Prompt("next", T))!.State);
        Assert.Equal(SessionState.Thinking, Read(Tool("Bash", T.AddSeconds(-5)), ToolResult(T))!.State);
        Assert.Equal(SessionState.Thinking, Read(Prompt("go", T.AddSeconds(-2)), Answer("", T))!.State);
    }

    [Fact]
    public void ASubagentsAnswerGivenAsAToolCallEndsItsTurn()
    {
        var last = ToolResult(T).Replace("\"type\":\"user\",", "\"type\":\"user\",\"toolEndsTurn\":true,");
        Assert.Equal(SessionState.Idle, Read(Tool("StructuredOutput", T.AddSeconds(-1)), last)!.State);
        Assert.Equal(SessionState.Thinking, Read(Tool("StructuredOutput", T.AddSeconds(-1)), last, Prompt("one more thing", T.AddSeconds(5)))!.State);
    }

    /// One answer's calls and their results, with the ids Claude Code gives them.
    private static string Call(string answer, string id, string name, DateTimeOffset at) =>
        Tool(name, at).Replace("\"message\":{", $"\"message\":{{\"id\":\"{answer}\",").Replace("\"type\":\"tool_use\",", $"\"type\":\"tool_use\",\"id\":\"{id}\",");
    private static string Result(string id, DateTimeOffset at) => ToolResult(at).Replace("t1", id);

    [Fact]
    public void AResultDoesNotEndTheWaitWhileOtherCallsOfTheSameAnswerRun()
    {
        string[] both = [Prompt("go", T.AddSeconds(-90)), Call("m1", "a", "Agent", T.AddSeconds(-60)), Call("m1", "b", "Agent", T.AddSeconds(-59)), Bookkeeping];
        Assert.Equal(SessionState.Subagent, Read(both)!.State);
        // The first one is back: still waiting for the second.
        var one = Read([.. both, Result("a", T.AddSeconds(-20))])!;
        Assert.Equal(SessionState.Subagent, one.State);
        Assert.Equal(T.AddSeconds(-20), one.At);
        // Both are: now the model is on it.
        Assert.Equal(SessionState.Thinking, Read([.. both, Result("a", T.AddSeconds(-20)), Result("b", T)])!.State);

        // A result can come in before the answer's next call is written.
        string[] mixed = [Prompt("go", T.AddSeconds(-90)), Call("m1", "a", "Bash", T.AddSeconds(-60)), Result("a", T.AddSeconds(-58)), Call("m1", "b", "Agent", T.AddSeconds(-57)), Call("m1", "c", "Bash", T.AddSeconds(-56))];
        Assert.Equal(SessionState.Subagent, Read(mixed)!.State);
        Assert.Equal(SessionState.ToolExec, Read([.. mixed, Result("b", T)])!.State);
        // A question among them waits for you.
        Assert.Equal(SessionState.Waiting, Read([.. mixed, Call("m1", "d", "AskUserQuestion", T.AddSeconds(-55)), Result("b", T)])!.State);
        // A call of an earlier answer never got its result: long over.
        Assert.Equal(SessionState.Thinking, Read([Call("m1", "a", "Agent", T.AddSeconds(-60)), Call("m2", "b", "Bash", T.AddSeconds(-30)), Result("b", T)])!.State);
        // Stopped with Esc.
        Assert.Equal(SessionState.Idle, Read([.. both, Prompt("[Request interrupted by user]", T)])!.State);

        // A piece that begins inside the answer says so: its other calls may be further back.
        Assert.True(Read(Result("a", T))!.Cut);
        Assert.False(one.Cut);
    }

    [Fact]
    public void AnInterruptedTurnIsDoneAndALocalCommandSaysNothing()
    {
        var stopped = $$$"""{"type":"user",{{{Where}}},"timestamp":"{{{Stamp(T)}}}","message":{"role":"user","content":[{"type":"text","text":"[Request interrupted by user]"}]}}""";
        Assert.Equal(SessionState.Idle, Read(Tool("Bash", T.AddSeconds(-5)), stopped)!.State);
        // /model after the turn ended: still done, at the answer's time.
        var after = Read(Answer("end_turn", T), Prompt("<command-name>/model</command-name>", T.AddSeconds(30)))!;
        Assert.Equal(SessionState.Idle, after.State);
        Assert.Equal(T, after.At);
    }

    [Fact]
    public void ANoticeWhileAToolCallIsOpenDoesNotReadAsThinking()
    {
        // A meta line landing while a question is on screen keeps the question.
        Assert.Equal(SessionState.Waiting, Read(Tool("AskUserQuestion", T.AddSeconds(-20)), Prompt("notice", T, meta: true))!.State);
        // After the turn ended it opens a new one.
        var opened = Read(Answer("end_turn", T.AddSeconds(-20)), Prompt("hook feedback", T, meta: true))!;
        Assert.Equal(SessionState.Thinking, opened.State);
        Assert.Equal(T, opened.At);
    }

    [Fact]
    public void SubagentLinesInTheMainLogAreSkipped()
    {
        var side = $$$"""{"type":"assistant","isSidechain":true,{{{Where}}},"timestamp":"{{{Stamp(T)}}}","message":{"stop_reason":"end_turn","content":[]}}""";
        Assert.Equal(SessionState.Subagent, Read(Tool("Agent", T.AddSeconds(-30)), side)!.State);
    }

    [Fact]
    public void TheContextIsTheLastAnswersPromptAndTheLargestSeenSaysTheWindow()
    {
        var info = Read(Answer("tool_use", T.AddMinutes(-9), read: 420_000), ToolResult(T.AddMinutes(-8)), Answer("end_turn", T, read: 60_000), Bookkeeping, "{\"type\":\"api-request\"")!;
        Assert.Equal(63_012, info.ContextTokens);
        // The scan stops at the first answer that tells both: an earlier, larger prompt is found by the
        // monitor only when it is the one in the piece read.
        Assert.True(info.MaxContextSeen >= 63_012);
        var large = Read(Answer("end_turn", T, read: 420_000))!;
        Assert.True(large.MaxContextSeen > 200_000);
    }

    [Fact]
    public void ACutFirstLineAndBookkeepingAloneSayNothing()
    {
        Assert.Null(Read("pe\":\"assistant\",\"message\":{}}", """{"type":"last-prompt","lastPrompt":"x"}"""));
        // A title Claude Code made up is no name someone gave.
        var titled = Read("""{"type":"ai-title","aiTitle":"Refactor the poller"}""")!;
        Assert.Null(titled.State);
        Assert.Equal(("Refactor the poller", null), (titled.Title, titled.Name));
        titled = Read("""{"type":"custom-title","customTitle":"Poller"}""", """{"type":"ai-title","aiTitle":"Refactor the poller"}""")!;
        Assert.Equal(("Refactor the poller", "Poller"), (titled.Title, titled.Name));
    }
}

public class WatcherRuleTests
{
    private static readonly DateTimeOffset T = new(2026, 12, 18, 12, 0, 0, TimeSpan.Zero);
    private static SessionTailInfo Tail(SessionState? state, DateTimeOffset at) => new(state, at, null, null, null, null, 0, null);

    [Fact]
    public void SimpleModeHasThreeStatesAndDetailedSplitsWorking()
    {
        Assert.Equal(WatcherStatus.Working, Watchers.Status(SessionState.ToolExec, detailed: false));
        Assert.Equal(WatcherStatus.Executing, Watchers.Status(SessionState.ToolExec, detailed: true));
        Assert.Equal(WatcherStatus.NeedsYou, Watchers.Status(SessionState.Waiting, detailed: false));
        Assert.Equal(WatcherStatus.Done, Watchers.Status(SessionState.Idle, detailed: true));
        Assert.Equal(3, Watchers.Legend(false).Count);
        Assert.Equal(6, Watchers.Legend(true).Count);
        Assert.True(SessionState.Compacting.IsWorking());
        Assert.False(SessionState.Waiting.IsWorking());
    }

    [Fact]
    public void AnOpenPermissionPromptNeedsYouUntilATurnLineIsNewer()
    {
        var tool = Tail(SessionState.ToolExec, T);
        Assert.Equal(SessionState.Waiting, SessionMonitor.Resolve(tool, "busy", T, T.AddSeconds(2), null, false, false, T.AddSeconds(30)));
        // Answered: the tool's result is in the log, after the prompt.
        Assert.Equal(SessionState.Thinking, SessionMonitor.Resolve(Tail(SessionState.Thinking, T.AddSeconds(9)), "busy", T, T.AddSeconds(2), null, false, false, T.AddSeconds(30)));
        // Answered inside a subagent: its log has a newer turn line.
        Assert.Equal(SessionState.Subagent, SessionMonitor.Resolve(Tail(SessionState.Subagent, T), "busy", T, T.AddSeconds(2), T.AddSeconds(8), false, false, T.AddSeconds(30)));
        // A prompt left open half an hour was closed with its window.
        Assert.Equal(SessionState.ToolExec, SessionMonitor.Resolve(tool, "busy", T, T.AddSeconds(2), null, false, false, T.AddMinutes(45)));
        // A finished turn never waits on a permission.
        Assert.Equal(SessionState.Idle, SessionMonitor.Resolve(Tail(SessionState.Idle, T), "idle", T, T.AddSeconds(2), null, false, false, T.AddSeconds(30)));
    }

    [Fact]
    public void ClaudeCodesOwnBusyOrIdleSettlesWhatTheLogLeavesOpen()
    {
        // Stopped with nothing written after the tool call: Claude Code says idle.
        Assert.Equal(SessionState.Idle, SessionMonitor.Resolve(Tail(SessionState.ToolExec, T), "idle", T.AddSeconds(4), null, null, false, false, T.AddSeconds(30)));
        // An old "idle" from before this turn does not end it.
        Assert.Equal(SessionState.ToolExec, SessionMonitor.Resolve(Tail(SessionState.ToolExec, T), "idle", T.AddMinutes(-5), null, null, false, false, T.AddSeconds(30)));
        // A prompt just sent, not yet in the log.
        Assert.Equal(SessionState.Thinking, SessionMonitor.Resolve(Tail(SessionState.Idle, T), "busy", T.AddSeconds(20), null, null, false, false, T.AddSeconds(30)));
        Assert.Equal(SessionState.Idle, SessionMonitor.Resolve(Tail(SessionState.Idle, T), "busy", T.AddSeconds(-20), null, null, false, false, T.AddSeconds(30)));
        // No log yet: the registry alone.
        Assert.Equal(SessionState.Idle, SessionMonitor.Resolve(null, "idle", T, null, null, false, false, T));
        Assert.Equal(SessionState.Thinking, SessionMonitor.Resolve(null, "busy", T, null, null, false, false, T));
        Assert.Equal(SessionState.Waiting, SessionMonitor.Resolve(Tail(SessionState.ToolExec, T), "waiting", T, null, null, false, false, T));
    }

    [Fact]
    public void HelperLogsSayCompactingAndSubagent()
    {
        Assert.Equal(SessionState.Compacting, SessionMonitor.Resolve(Tail(SessionState.Thinking, T), "busy", T, null, null, compacting: true, subagent: false, T));
        // It runs a tool itself while a subagent works in the background.
        Assert.Equal(SessionState.ToolExec, SessionMonitor.Resolve(Tail(SessionState.ToolExec, T), "busy", T, null, null, compacting: false, subagent: true, T));
        Assert.Equal(SessionState.Idle, SessionMonitor.Resolve(Tail(SessionState.Idle, T), "idle", T, null, null, compacting: true, subagent: false, T));
        // The turn ended with a subagent still at work in the background: not done yet.
        Assert.Equal(SessionState.Subagent, SessionMonitor.Resolve(Tail(SessionState.Idle, T), "idle", T, null, null, compacting: false, subagent: true, T));
        // The session goes on by itself meanwhile, or waits for you: that is what it says.
        Assert.Equal(SessionState.Thinking, SessionMonitor.Resolve(Tail(SessionState.Thinking, T), "busy", T, null, null, compacting: false, subagent: true, T));
        Assert.Equal(SessionState.Waiting, SessionMonitor.Resolve(Tail(SessionState.Waiting, T), "busy", T, null, null, compacting: false, subagent: true, T));
    }

    [Fact]
    public void ACardCountsTheSubagentsAtWork()
    {
        static WatchedSubagent[] Do(params SessionState?[] states) => [.. states.Select(state => new WatchedSubagent("Explore", state))];
        var session = new WatchedSession("s1", "x", SessionState.Thinking, T, T);
        Assert.Equal(new("Thinking"), Watchers.StateLine(session, detailed: true));
        Assert.Equal(new("Thinking", "1 subagent", "+1"), Watchers.StateLine(session with { Subagents = Do(SessionState.ToolExec) }, detailed: true));
        Assert.Equal(new("Working", "2 subagents", "+2"), Watchers.StateLine(session with { Subagents = Do(SessionState.ToolExec, null) }, detailed: false));

        // Only waiting for them: what they do is the news.
        var waits = session with { State = SessionState.Subagent };
        StateLine Line(params SessionState?[] states) => Watchers.StateLine(waits with { Subagents = Do(states) }, detailed: true);
        Assert.Equal(new("Subagent"), Line());
        Assert.Equal(new("Subagent", null, null, WatcherStatus.Thinking, "Explore"), Line(SessionState.Thinking));
        Assert.Equal(new("Subagent", null, null, null, "Explore"), Line([null]));
        Assert.Equal(new("Subagent", null, null, WatcherStatus.Working, "Explore"), Line(SessionState.Subagent));
        Assert.Equal(new("2 subagents", null, "2 agents", WatcherStatus.Executing), Line(SessionState.ToolExec, SessionState.ToolExec));
        Assert.Equal(new("2 subagents", null, "2 agents", WatcherStatus.Working), Line(SessionState.ToolExec, SessionState.Thinking));
        // One of them waits for the other, its own subagent.
        Assert.Equal(new("2 subagents", null, "2 agents", WatcherStatus.Thinking), Line(SessionState.Subagent, SessionState.Thinking));
        Assert.Equal(new("Working", "1 subagent", "+1"), Watchers.StateLine(waits with { Subagents = Do(SessionState.Thinking) }, detailed: false));
    }

    [Fact]
    public void ASubagentsRowSaysItsTaskWhatItDoesAndForHowLong()
    {
        static SubagentRow Row(WatchedSubagent subagent, bool detailed = true) => Watchers.Row(subagent, detailed, T);
        var finds = new WatchedSubagent("Explore", SessionState.ToolExec) { Task = "Find the login page", Model = "claude-haiku-5-5", Since = T.AddMinutes(-12), Level = 1 };
        Assert.Equal(new("Find the login page", WatcherStatus.Executing, "Executing", "Explore · Haiku 5.5", "12 min", 1), Row(finds));
        Assert.Equal(new("Find the login page", WatcherStatus.Working, "Working", "Explore · Haiku 5.5", "12 min", 1), Row(finds, detailed: false));
        // No task: its kind is the title, and not said twice. Nothing known at all still is a subagent.
        Assert.Equal(new("Explore", WatcherStatus.Executing, "Executing", "Haiku 5.5", "12 min", 1), Row(finds with { Task = null }));
        Assert.Equal(new("Subagent", WatcherStatus.Working, "Working", null, null), Row(new("", null)));
        Assert.Equal("work", Row(finds with { Account = "work" }).Account);
        Assert.Equal((WatcherStatus.Subagent, "Running subagents"), (Row(finds with { State = SessionState.Subagent }).Status, Row(finds with { State = SessionState.Subagent }).Doing));
        Assert.Equal((WatcherStatus.NeedsYou, "Needs you"), (Row(finds with { State = SessionState.Waiting }, detailed: false).Status, Row(finds with { State = SessionState.Waiting }, detailed: false).Doing));
    }

    [Theory]
    [InlineData(-3, "<1 min")]
    [InlineData(59, "<1 min")]
    [InlineData(60, "1 min")]
    [InlineData(3599, "59 min")]
    [InlineData(3600, "1 h")]
    [InlineData(8040, "2 h 14 min")]
    [InlineData(273600, "3 d 4 h")]
    public void TheTimeASubagentTookIsShort(int seconds, string expected) => Assert.Equal(expected, Watchers.Elapsed(TimeSpan.FromSeconds(seconds)));

    [Fact]
    public void ATaskIsOneLine()
    {
        Assert.Null(Watchers.OneLine(null));
        Assert.Null(Watchers.OneLine(" \r\n\t"));
        Assert.Equal("Find the login page", Watchers.OneLine("  Find the\r\n\tlogin  page\n"));
        Assert.Equal(160, Watchers.OneLine(new string('x', 5000))!.Length);
    }

    [Fact]
    public void ACardNamesTheBranchTheProjectOrTheTitle()
    {
        var session = new WatchedSession("s1", @"C:\code\web-app\", SessionState.Idle, T, T) { GitBranch = "feature/login", Title = "Fix the login page" };
        Assert.Equal("web-app", session.ProjectName);
        Assert.Equal(("feature/login", null), Watchers.Lines(session, WatcherTitles.BranchFirst));
        Assert.Equal(("web-app", "feature/login"), Watchers.Lines(session, WatcherTitles.ProjectAndBranch));
        Assert.Equal(("Fix the login page", "web-app"), Watchers.Lines(session, WatcherTitles.SessionTitle));
        var plain = session with { GitBranch = "main", Title = null };
        Assert.Equal(("web-app", null), Watchers.Lines(plain, WatcherTitles.BranchFirst));
        Assert.Equal(("web-app", null), Watchers.Lines(plain, WatcherTitles.SessionTitle));
        var named = session with { UserName = "Release" };
        Assert.Equal(("Release", null), Watchers.Lines(named, WatcherTitles.BranchFirst));
        Assert.Equal(("Release", "web-app"), Watchers.Lines(named, WatcherTitles.SessionTitle));
    }

    [Fact]
    public void TheContextFractionNeedsAnAnswer()
    {
        var session = new WatchedSession("s1", "x", SessionState.Idle, T, T);
        Assert.Null(session.ContextFraction);
        Assert.Equal(0.5, (session with { ContextTokens = 100_000, ContextMax = 200_000 }).ContextFraction);
        Assert.Equal(1, (session with { ContextTokens = 300_000, ContextMax = 200_000 }).ContextFraction);
    }

    [Fact]
    public void ARegistryEntryIsReadWithItsNameKind()
    {
        var json = """{"pid":46252,"sessionId":"61be70c3","cwd":"C:\\code\\web-app","startedAt":1797661844300,"procStart":"134421354437501387","kind":"interactive","entrypoint":"claude-vscode","name":"Taskbar fix","nameSource":"user","status":"busy","updatedAt":1797662339379,"statusUpdatedAt":1797662339379}""";
        var entry = SessionRegistry.Parse(Encoding.UTF8.GetBytes(json), 46252)!;
        Assert.Equal("61be70c3", entry.SessionId);
        Assert.Equal(@"C:\code\web-app", entry.Cwd);
        Assert.Equal("busy", entry.Status);
        Assert.Equal(DateTimeOffset.FromUnixTimeMilliseconds(1797662339379), entry.StatusAt);
        Assert.Equal(DateTimeOffset.FromFileTime(134421354437501387), entry.ProcessStart);
        Assert.Equal("Taskbar fix", entry.UserName);
        Assert.Null(entry.AutoTitle);
        Assert.Equal(SessionSource.Editor, Watchers.SourceOf(entry.Entrypoint));
        Assert.Equal(SessionSource.Terminal, Watchers.SourceOf("cli"));
        Assert.Equal(SessionSource.Unknown, Watchers.SourceOf("sdk-ts"));

        Assert.Null((entry with { NameSource = "derived" }).UserName);
        Assert.Equal("Taskbar fix", (entry with { NameSource = "auto" }).AutoTitle);
        Assert.Equal("Taskbar fix", (entry with { NameSource = null }).UserName);
        Assert.Null(SessionRegistry.Parse("{\"pid\":1}"u8, 1));
        Assert.Null(SessionRegistry.Parse("{\"pid\":"u8, 1));
    }
}

public sealed class SessionMonitorTests : IDisposable
{
    private static readonly DateTimeOffset T = new(2026, 12, 18, 12, 0, 0, TimeSpan.Zero);
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "tw-watch-" + Guid.NewGuid().ToString("N"));
    private readonly Dictionary<int, DateTimeOffset> _running = [];

    public void Dispose()
    {
        try { Directory.Delete(_dir, true); } catch (IOException) { }
    }

    private SessionRoot Root(string name = "main", string account = "") =>
        new(Path.Combine(_dir, name, "projects"), Path.Combine(_dir, name, "sessions"), account);

    private static string Stamp(DateTimeOffset at) => at.UtcDateTime.ToString("yyyy-MM-ddTHH:mm:ss.fffZ");

    private void Declare(SessionRoot root, int pid, string session, string status, DateTimeOffset started, string? name = null, string source = "user", string entry = "cli", bool running = true)
    {
        Directory.CreateDirectory(root.SessionsFolder);
        var named = name is null ? "" : $"\"name\":\"{name}\",\"nameSource\":\"{source}\",";
        File.WriteAllText(Path.Combine(root.SessionsFolder, pid + ".json"),
            $$"""{"pid":{{pid}},"sessionId":"{{session}}","cwd":"C:\\code\\{{session}}","startedAt":{{started.ToUnixTimeMilliseconds()}},"procStart":"{{started.ToFileTime()}}","entrypoint":"{{entry}}",{{named}}"status":"{{status}}","statusUpdatedAt":{{T.ToUnixTimeMilliseconds()}}}""");
        if (running) _running[pid] = started;
    }

    private string Log(SessionRoot root, string project, string session, DateTimeOffset written, params string[] lines)
    {
        var path = Path.Combine(root.ProjectsFolder, project, session + ".jsonl");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, string.Join("\n", lines) + "\n");
        File.SetLastWriteTimeUtc(path, written.UtcDateTime);
        return path;
    }

    private static string Answer(string session, string stop, DateTimeOffset at, string tool = "")
    {
        var block = tool.Length > 0 ? "{\"type\":\"tool_use\",\"name\":\"" + tool + "\"}" : "";
        return $$$"""{"type":"assistant","sessionId":"{{{session}}}","cwd":"C:\\code\\{{{session}}}","gitBranch":"dev","timestamp":"{{{Stamp(at)}}}","message":{"model":"claude-opus-5-5","stop_reason":"{{{stop}}}","content":[{{{block}}}],"usage":{"input_tokens":10,"cache_read_input_tokens":49990} } }""";
    }

    private SessionMonitor Monitor(string? asking = null) => new(pid => _running.TryGetValue(pid, out var started) ? started : null, asking);

    [Fact]
    public void RunningSessionsAreListedOldestFirstWithWhatTheirLogsSay()
    {
        var root = Root();
        Declare(root, 200, "api", "busy", T.AddMinutes(-10));
        Declare(root, 100, "web", "idle", T.AddMinutes(-50), name: "Checkout", entry: "claude-vscode");
        var web = Log(root, "C--code-web", "web", T.AddMinutes(-2), Answer("web", "end_turn", T.AddMinutes(-2)), """{"type":"custom-title","customTitle":"Fix checkout"}""");
        Log(root, "C--code-api", "api", T.AddSeconds(-3), """{"type":"custom-title","customTitle":"Rate limits"}""", Answer("api", "tool_use", T.AddSeconds(-3), "Bash"));

        var sessions = Monitor().Scan([root], T);

        Assert.Equal(["web", "api"], sessions.Select(s => s.Id));
        var first = sessions[0];
        Assert.Equal(SessionState.Idle, first.State);
        Assert.Equal("Checkout", first.UserName);
        Assert.Equal("Fix checkout", first.Title);
        Assert.Equal(SessionSource.Editor, first.Source);
        Assert.Equal(100, first.Pid);
        Assert.Equal(web, first.TranscriptPath);
        Assert.Equal("dev", first.GitBranch);
        Assert.Equal(50_000, first.ContextTokens);
        Assert.Equal(200_000, first.ContextMax);
        Assert.Equal(T.AddMinutes(-2), first.LastUpdate);
        Assert.Equal(SessionState.ToolExec, sessions[1].State);
        Assert.Equal(@"C:\code\api", sessions[1].ProjectPath);
        // Whether someone gave a session its name is for the registry to say (T3 Code's aside).
        Assert.Null(sessions[1].UserName);
    }

    [Fact]
    public void ASessionWhoseProcessIsGoneOrWhosePidIsSomeoneElsesIsNotListed()
    {
        var root = Root();
        Declare(root, 100, "closed", "idle", T.AddMinutes(-50), running: false);
        Declare(root, 200, "reused", "idle", T.AddMinutes(-50));
        _running[200] = T.AddMinutes(-1);   // another process has the pid now
        Declare(root, 300, "live", "idle", T.AddMinutes(-5));
        File.WriteAllText(Path.Combine(root.SessionsFolder, "300.abc.key"), "x");
        File.WriteAllText(Path.Combine(root.SessionsFolder, "notes.json"), "{}");

        Assert.Equal(["live"], Monitor().Scan([root], T).Select(s => s.Id));
    }

    [Fact]
    public void ASessionWithNoLogYetShowsFromTheRegistryAlone()
    {
        var root = Root();
        Declare(root, 100, "fresh", "idle", T.AddMinutes(-1));
        var session = Assert.Single(Monitor().Scan([root], T));
        Assert.Equal(SessionState.Idle, session.State);
        Assert.Equal("fresh", session.ProjectName);
        Assert.Null(session.TranscriptPath);
        Assert.Null(session.ContextFraction);
    }

    [Fact]
    public void AResumedSessionsLogIsFoundUnderTheFolderItBeganIn()
    {
        var root = Root();
        Declare(root, 100, "resumed", "busy", T.AddMinutes(-5));
        var path = Log(root, "C--code-somewhere-else", "resumed", T.AddSeconds(-1), Answer("resumed", "tool_use", T.AddSeconds(-1), "Agent"));
        var session = Assert.Single(Monitor().Scan([root], T));
        Assert.Equal(path, session.TranscriptPath);
        Assert.Equal(SessionState.Subagent, session.State);
    }

    [Fact]
    public void EachAccountsSessionsCarryItsIdAndAChangedLogIsReadAgain()
    {
        var main = Root();
        var work = Root("work", "work");
        Declare(main, 100, "mine", "busy", T.AddMinutes(-9));
        Declare(work, 200, "theirs", "busy", T.AddMinutes(-4));
        Log(main, "C--code-mine", "mine", T.AddSeconds(-5), Answer("mine", "tool_use", T.AddSeconds(-5), "Bash"));
        Log(work, "C--code-theirs", "theirs", T.AddSeconds(-5), Answer("theirs", "tool_use", T.AddSeconds(-5), "Bash"));
        var monitor = Monitor();

        var first = monitor.Scan([main, work], T);
        Assert.Equal([("mine", ""), ("theirs", "work")], first.Select(s => (s.Id, s.Account)));

        Log(main, "C--code-mine", "mine", T.AddSeconds(20), Answer("mine", "tool_use", T.AddSeconds(-5), "Bash"), Answer("mine", "end_turn", T.AddSeconds(20)));
        Declare(main, 100, "mine", "idle", T.AddMinutes(-9));
        var second = monitor.Scan([main, work], T.AddSeconds(22));
        Assert.Equal(SessionState.Idle, second[0].State);
        Assert.Equal(SessionState.ToolExec, second[1].State);
    }

    /// A subagent's log, its lines marked as Claude Code marks them, and the file next to it that says
    /// its kind, its task and, once done, that it finished: written when it starts, and again at the end.
    private static string Helper(SessionRoot root, string session, string id, DateTimeOffset at, string line, string? kind, bool finished = false, string? task = "x", DateTimeOffset? since = null, string run = "", string more = "")
    {
        var log = Path.Combine(root.ProjectsFolder, "C--code-" + session, session, "subagents", run, $"agent-{id}.jsonl");
        Directory.CreateDirectory(Path.GetDirectoryName(log)!);
        File.WriteAllText(log, "{\"isSidechain\":true," + line[1..] + "\n");
        File.SetCreationTimeUtc(log, (since ?? at).UtcDateTime);
        File.SetLastWriteTimeUtc(log, at.UtcDateTime);
        if (kind is null) return log;
        var meta = Path.ChangeExtension(log, ".meta.json");
        File.WriteAllText(meta, $"{{\"agentType\":\"{kind}\"{(task is null ? "" : $",\"description\":\"{task}\"")}{(finished ? ",\"finished\":true" : "")}{more}}}");
        File.SetLastWriteTimeUtc(meta, (finished ? at : since ?? at).UtcDateTime);
        return log;
    }

    [Fact]
    public void SubagentsAtWorkAreCountedUntilTheyFinish()
    {
        var root = Root();
        Declare(root, 100, "web", "idle", T.AddMinutes(-90));
        // The session ended its turn; its subagents run in the background.
        Log(root, "C--code-web", "web", T.AddMinutes(-5), Answer("web", "end_turn", T.AddMinutes(-5)));
        var busy = Answer("web", "tool_use", T.AddMinutes(-3), "Bash");
        // One long command, nothing written for three minutes: still at work.
        Helper(root, "web", "a1", T.AddMinutes(-3), busy, "Explore", task: "Find the login page", since: T.AddMinutes(-4));
        // Finished, by Claude Code's word (its last line is a tool's result) or by its own last answer.
        Helper(root, "web", "a2", T.AddMinutes(-2), busy, "web-fetch", finished: true);
        Helper(root, "web", "a3", T.AddMinutes(-2), Answer("web", "end_turn", T.AddMinutes(-2)), "Plan");
        // Quiet too long: cut off. Or stopped by hand.
        Helper(root, "web", "a4", T.AddMinutes(-61), busy, "Plan");
        Helper(root, "web", "a6", T.AddMinutes(-3), busy, "Plan", more: ",\"stoppedByUser\":true");
        // A compaction is not a subagent.
        Helper(root, "web", "acompact-5", T.AddMinutes(-1), busy, null);

        var monitor = Monitor();
        var session = Assert.Single(monitor.Scan([root], T));
        Assert.Equal([new WatchedSubagent("Explore", SessionState.ToolExec) { Id = "a1", Task = "Find the login page", Model = "claude-opus-5-5", Since = T.AddMinutes(-4) }], session.Subagents);
        Assert.Equal(SessionState.Subagent, session.State);
        Assert.Equal(T.AddMinutes(-3), session.LastUpdate);

        // Done: the session is too.
        Helper(root, "web", "a1", T.AddSeconds(4), busy, "Explore", finished: true);
        session = Assert.Single(monitor.Scan([root], T.AddSeconds(5)));
        Assert.Empty(session.Subagents);
        Assert.Equal(SessionState.Idle, session.State);

        // Its log written again with nothing new in it: still done.
        var log = Path.Combine(root.ProjectsFolder, "C--code-web", "web", "subagents", "agent-a1.jsonl");
        File.SetLastWriteTimeUtc(log, T.AddSeconds(20).UtcDateTime);
        Assert.Empty(Assert.Single(monitor.Scan([root], T.AddSeconds(21))).Subagents);
        // Sent another message after it finished: its log goes on, and an old Claude Code leaves the file next
        // to it alone. When it first started says nothing about this time.
        File.AppendAllText(log, Answer("web", "tool_use", T.AddSeconds(30), "Read") + "\n");
        File.SetLastWriteTimeUtc(log, T.AddSeconds(30).UtcDateTime);
        Assert.Equal([("Explore", null)], Assert.Single(monitor.Scan([root], T.AddSeconds(31))).Subagents.Select(s => (s.Kind, s.Since)));
        // A newer one writes that file anew: at work since then.
        var meta = Path.ChangeExtension(log, ".meta.json");
        File.WriteAllText(meta, "{\"agentType\":\"Explore\"}");
        File.SetLastWriteTimeUtc(meta, T.AddSeconds(28).UtcDateTime);
        Assert.Equal([("Explore", T.AddSeconds(28))], Assert.Single(monitor.Scan([root], T.AddSeconds(31))).Subagents.Select(s => (s.Kind, s.Since)));

        // The session was closed and resumed since: its old subagents are gone.
        Declare(root, 100, "web", "idle", T.AddSeconds(40));
        Assert.Empty(Assert.Single(monitor.Scan([root], T.AddSeconds(50))).Subagents);
    }

    [Fact]
    public void ASubagentStartedByAnotherComesRightAfterIt()
    {
        var root = Root();
        Declare(root, 100, "web", "busy", T.AddMinutes(-60));
        Log(root, "C--code-web", "web", T.AddMinutes(-5), Answer("web", "end_turn", T.AddMinutes(-5)));
        void Starts(string id, int minutes, string? starter = null, bool finished = false) => Helper(root, "web", id, T.AddSeconds(-9), Answer("web", "tool_use", T.AddSeconds(-9), "Bash"), "Explore", finished,
            task: id, since: T.AddMinutes(-minutes), more: starter is null ? "" : $",\"parentAgentId\":\"{starter}\"");
        Starts("a1", 10);
        Starts("b1", 8);
        Starts("a2", 5, "a1");
        Starts("a3", 2, "a2");
        Starts("a4", 4, "a1");
        // The one that started it is done, or not known.
        Starts("c1", 3, "gone");
        var monitor = Monitor();
        string AtWork() => string.Join(" ", Assert.Single(monitor.Scan([root], T)).Subagents.Select(s => $"{new string('>', s.Level)}{s.Task}"));
        Assert.Equal("a1 >a2 >>a3 >a4 b1 c1", AtWork());
        Starts("a1", 10, finished: true);
        Assert.Equal("b1 a2 >a3 a4 c1", AtWork());
    }

    [Fact]
    public void ASubagentThatGoesOnInAnotherFolderStartedWhenItDid()
    {
        var root = Root();
        Declare(root, 100, "web", "busy", T.AddMinutes(-60));
        Log(root, "C--code-web", "web", T.AddMinutes(-5), Answer("web", "end_turn", T.AddMinutes(-5)));
        var log = Helper(root, "web", "a1", T.AddSeconds(-9), Answer("web", "tool_use", T.AddSeconds(-9), "EnterWorktree"), "Explore", since: T.AddMinutes(-40));
        var monitor = Monitor();
        DateTimeOffset? Since(DateTimeOffset now) => Assert.Single(Assert.Single(monitor.Scan([root], now)).Subagents).Since;
        void Next(string line, DateTimeOffset at) { File.AppendAllText(log, line + "\n"); File.SetLastWriteTimeUtc(log, at.UtcDateTime); }
        void Meta(string more, DateTimeOffset at) { var meta = Path.ChangeExtension(log, ".meta.json"); File.WriteAllText(meta, "{\"agentType\":\"Explore\"" + more + "}"); File.SetLastWriteTimeUtc(meta, at.UtcDateTime); }
        Assert.Equal(T.AddMinutes(-40), Since(T));
        // Claude Code writes the file next to its log again, with the folder it is in now.
        Meta(",\"cwd\":\"C:\\\\code\\\\web-2\"", T.AddSeconds(-8));
        Assert.Equal(T.AddMinutes(-40), Since(T));
        Meta(",\"cwd\":\"C:\\\\code\\\\web-3\"", T.AddSeconds(-7));
        Assert.Equal(T.AddMinutes(-40), Since(T));
        // Done, and given more to do: that is a new start.
        Meta(",\"finished\":true", T.AddSeconds(5));
        Assert.Empty(Assert.Single(monitor.Scan([root], T.AddSeconds(6))).Subagents);
        Meta("", T.AddSeconds(20));
        Next(Answer("web", "tool_use", T.AddSeconds(21), "Read"), T.AddSeconds(21));
        Assert.Equal(T.AddSeconds(20), Since(T.AddSeconds(22)));
    }

    [Fact]
    public void AWorkflowsAgentsAreSubagentsTooAndTheLongestRunningComesFirst()
    {
        var root = Root();
        Declare(root, 100, "web", "busy", T.AddMinutes(-60));
        Log(root, "C--code-web", "web", T.AddMinutes(-5), Answer("web", "end_turn", T.AddMinutes(-5)));
        var busy = Answer("web", "tool_use", T.AddSeconds(-9), "Bash");
        Helper(root, "web", "a1", T.AddSeconds(-9), busy, "Explore", task: "Find the login page", since: T.AddMinutes(-2));
        // Claude Code keeps them a folder deeper, one per run.
        Helper(root, "web", "w1", T.AddSeconds(-9), busy, "workflow-subagent", task: "review:bugs", since: T.AddMinutes(-3), run: @"workflows\wf_1");
        Helper(root, "web", "a2", T.AddSeconds(-9), busy, "Plan", task: null, since: T.AddMinutes(-1));
        var monitor = Monitor();
        IEnumerable<(string, string?)> AtWork() => Assert.Single(monitor.Scan([root], T)).Subagents.Select(s => (s.Kind, s.Task));
        Assert.Equal([("Workflow", "review:bugs"), ("Explore", "Find the login page"), ("Plan", null)], AtWork());

        // One command may take ten minutes. After that an agent Claude Code runs itself still goes on, as the file
        // next to it will say when it is done; a workflow's may be all that is left of a run that was stopped.
        IEnumerable<string> After(int minutes) => Assert.Single(monitor.Scan([root], T.AddMinutes(minutes))).Subagents.Select(s => s.Kind);
        Assert.Equal(["Workflow", "Explore", "Plan"], After(11));
        Assert.Equal(["Explore", "Plan"], After(12));

        // Its log ends on a tool that took its answer and nothing next to it says so: the run's journal does.
        var journal = Path.Combine(root.ProjectsFolder, "C--code-web", "web", "subagents", "workflows", "wf_1", "journal.jsonl");
        File.WriteAllText(journal, "{\"type\":\"started\",\"agentId\":\"w1\"}\n{\"type\":\"result\",\"agentId\":\"w2\"}\n{\"type\":\"result\",\"agen");
        Assert.Equal(3, AtWork().Count());
        File.AppendAllText(journal, "tId\":\"w1\",\"result\":{\"type\":\"started\",\"agentId\":\"w3\"}}\n");
        Assert.Equal([("Explore", "Find the login page"), ("Plan", null)], AtWork());
        // One that gave up is done too.
        Helper(root, "web", "w4", T.AddSeconds(-9), busy, "workflow-subagent", task: "review:style", since: T.AddMinutes(-3), run: @"workflows\wf_1");
        Assert.Equal(3, AtWork().Count());
        File.AppendAllText(journal, "{\"type\":\"failed\",\"agentId\":\"w4\"}\n");
        Assert.Equal(2, AtWork().Count());
    }

    [Fact]
    public void ALargeLineAtTheEndOfASubagentsLogHidesNothing()
    {
        var root = Root();
        Declare(root, 100, "web", "busy", T.AddMinutes(-60));
        Log(root, "C--code-web", "web", T.AddMinutes(-5), Answer("web", "end_turn", T.AddMinutes(-5)));
        var log = Helper(root, "web", "a1", T.AddSeconds(-9), Answer("web", "tool_use", T.AddSeconds(-9), "Bash"), "Explore");
        File.AppendAllText(log, "{\"type\":\"api-request-blob\",\"blob\":\"" + new string('x', 3 << 20) + "\"}\n");
        File.SetLastWriteTimeUtc(log, T.AddSeconds(-8).UtcDateTime);
        var subagent = Assert.Single(Assert.Single(Monitor().Scan([root], T)).Subagents);
        Assert.Equal((SessionState.ToolExec, "claude-opus-5-5"), (subagent.State, subagent.Model));
    }

    [Fact]
    public void APromptAnsweredInsideASubagentNoLongerNeedsYou()
    {
        var root = Root();
        var asking = Path.Combine(_dir, "asking");
        Directory.CreateDirectory(asking);
        Declare(root, 100, "web", "busy", T.AddMinutes(-60));
        Log(root, "C--code-web", "web", T.AddSeconds(-40), Answer("web", "tool_use", T.AddSeconds(-40), "Agent"));
        Helper(root, "web", "a1", T.AddSeconds(-30), Answer("web", "tool_use", T.AddSeconds(-30), "Bash"), "Explore");
        var marker = Path.Combine(asking, "web" + ApprovalHook.Extension);
        File.WriteAllText(marker, "");
        File.SetLastWriteTimeUtc(marker, T.AddSeconds(-20).UtcDateTime);
        var monitor = Monitor(asking);
        Assert.Equal(SessionState.Waiting, Assert.Single(monitor.Scan([root], T)).State);

        Helper(root, "web", "a1", T.AddSeconds(5), Answer("web", "tool_use", T.AddSeconds(5), "Read"), "Explore");
        var session = Assert.Single(monitor.Scan([root], T.AddSeconds(6)));
        Assert.Equal(SessionState.Subagent, session.State);
        Assert.Equal(["Explore"], session.Subagents.Select(s => s.Kind));
    }

    [Fact]
    public void TheApprovalHookAndTheHelperLogsReachTheState()
    {
        var root = Root();
        var asking = Path.Combine(_dir, "asking");
        Directory.CreateDirectory(asking);
        Declare(root, 100, "asks", "busy", T.AddMinutes(-9));
        Declare(root, 200, "packs", "busy", T.AddMinutes(-8));
        Log(root, "C--code-asks", "asks", T.AddSeconds(-30), Answer("asks", "tool_use", T.AddSeconds(-30), "Bash"));
        Log(root, "C--code-packs", "packs", T.AddSeconds(-30), """{"type":"user","sessionId":"packs","cwd":"C:\\code\\packs","timestamp":"2026-12-18T11:59:30.000Z","message":{"role":"user","content":"go"}}""");
        var marker = Path.Combine(asking, "asks" + ApprovalHook.Extension);
        File.WriteAllText(marker, "");
        File.SetLastWriteTimeUtc(marker, T.AddSeconds(-20).UtcDateTime);
        var helper = Path.Combine(root.ProjectsFolder, "C--code-packs", "packs", "subagents", "agent-acompact-1.jsonl");
        Directory.CreateDirectory(Path.GetDirectoryName(helper)!);
        File.WriteAllText(helper, "{}\n");
        File.SetLastWriteTimeUtc(helper, T.AddSeconds(-4).UtcDateTime);

        var sessions = Monitor(asking).Scan([root], T);
        Assert.Equal(SessionState.Waiting, sessions[0].State);
        Assert.Equal(SessionState.Compacting, sessions[1].State);

        // A minute on, the compaction's log is cold.
        Assert.Equal(SessionState.Thinking, Monitor(asking).Scan([root], T.AddMinutes(1))[1].State);
    }
}
