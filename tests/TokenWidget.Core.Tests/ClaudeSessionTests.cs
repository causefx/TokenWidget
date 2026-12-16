using System.Diagnostics;
using System.Text;
using System.Text.Json.Nodes;
using TokenWidget.Core.Activity;
using Xunit;

public class ClaudeSessionTests
{
    private static readonly DateTimeOffset T = new(2026, 12, 16, 12, 0, 0, TimeSpan.Zero);

    private static string Stamp(DateTimeOffset at) => at.UtcDateTime.ToString("yyyy-MM-ddTHH:mm:ss.fffZ");
    private static string Answer(string stop, DateTimeOffset at) =>
        $$$"""{"type":"assistant","timestamp":"{{{Stamp(at)}}}","sessionId":"s","message":{"model":"claude-opus-5-5","stop_reason":{{{(stop.Length == 0 ? "null" : "\"" + stop + "\"")}}},"content":[{"type":"text","text":"hi"}],"usage":{"input_tokens":1} } }""";
    private static string Prompt(string text, DateTimeOffset at) =>
        $$$"""{"type":"user","timestamp":"{{{Stamp(at)}}}","sessionId":"s","message":{"role":"user","content":"{{{text}}}"}}""";
    private static string Interrupted(DateTimeOffset at) =>
        $$$"""{"type":"user","timestamp":"{{{Stamp(at)}}}","message":{"role":"user","content":[{"type":"text","text":"[Request interrupted by user for tool use]"}]}}""";
    private static string ToolResult(DateTimeOffset at) =>
        $$$"""{"type":"user","timestamp":"{{{Stamp(at)}}}","message":{"role":"user","content":[{"tool_use_id":"t1","type":"tool_result","content":"ok"}]}}""";
    private const string Bookkeeping = """{"type":"last-prompt","lastPrompt":"x"}""" + "\n" + """{"type":"ai-title","aiTitle":"x"}""";

    private static TurnPoint? Last(params string[] lines) => SessionLog.Last(Encoding.UTF8.GetBytes(string.Join("\n", lines) + "\n"));

    [Fact]
    public void AFinishedAnswerHandsTheTurnBack() =>
        Assert.Equal(new TurnPoint(TurnPhase.Done, T), Last(Prompt("fix it", T.AddSeconds(-30)), Answer("end_turn", T), Bookkeeping));

    [Fact]
    public void AnAnswerAskingForAToolRunsIt() =>
        Assert.Equal(TurnPhase.RunningTool, Last(Prompt("fix it", T.AddSeconds(-30)), Answer("tool_use", T), Bookkeeping)?.Phase);

    [Fact]
    public void APromptOrAToolResultKeepsTheModelBusy()
    {
        Assert.Equal(TurnPhase.Thinking, Last(Answer("end_turn", T.AddSeconds(-30)), Prompt("next", T))?.Phase);
        Assert.Equal(TurnPhase.Thinking, Last(Answer("tool_use", T.AddSeconds(-30)), ToolResult(T))?.Phase);
    }

    [Fact]
    public void AnInterruptionOrADeniedPromptHandsTheTurnBack() =>
        Assert.Equal(TurnPhase.Done, Last(Answer("tool_use", T.AddSeconds(-30)), ToolResult(T), Interrupted(T))?.Phase);

    [Fact]
    public void LocalSlashCommandsAndCutLinesAreSkipped()
    {
        var cut = Answer("tool_use", T)[20..];
        Assert.Equal(TurnPhase.Done, Last(cut, Answer("end_turn", T), Prompt("<command-name>/model</command-name>", T.AddSeconds(5)), """{"type":"user","message":{"cont""")?.Phase);
        Assert.Null(Last(cut, Bookkeeping));
    }

    [Fact]
    public void StatesComeFromThePhaseTheWritesAndTheHook()
    {
        var writes = (DateTimeOffset at) => () => at;
        // Done: your turn for a while, then idle.
        Assert.Equal(ClaudeCodeState.YourTurn, SessionWatch.StateOf(new(TurnPhase.Done, T), T.AddMinutes(9), writes(T), null));
        Assert.Equal(ClaudeCodeState.Idle, SessionWatch.StateOf(new(TurnPhase.Done, T), T.AddMinutes(11), writes(T), null));
        // A tool runs: working, unless the hook saw a prompt open after the last write.
        Assert.Equal(ClaudeCodeState.Working, SessionWatch.StateOf(new(TurnPhase.RunningTool, T), T.AddMinutes(2), writes(T), null));
        Assert.Equal(ClaudeCodeState.NeedsApproval, SessionWatch.StateOf(new(TurnPhase.RunningTool, T), T.AddMinutes(2), writes(T), T.AddSeconds(1)));
        // Approved: the tool's result (or a subagent's log) is written after the prompt.
        Assert.Equal(ClaudeCodeState.Working, SessionWatch.StateOf(new(TurnPhase.RunningTool, T), T.AddMinutes(2), writes(T.AddSeconds(9)), T.AddSeconds(1)));
        // Nothing written for a long time: Claude Code was closed.
        Assert.Equal(ClaudeCodeState.Idle, SessionWatch.StateOf(new(TurnPhase.Thinking, T), T.AddMinutes(21), writes(T), null));
        Assert.Equal(ClaudeCodeState.Idle, SessionWatch.StateOf(new(TurnPhase.RunningTool, T), T.AddMinutes(31), writes(T), T.AddSeconds(1)));
    }

    [Fact]
    public void TheWatchTakesTheMostPressingSession()
    {
        var root = Directory.CreateTempSubdirectory("tw-sessions-").FullName;
        try
        {
            var projects = Path.Combine(root, "projects");
            var asking = Path.Combine(root, "Asking");
            var folder = Directory.CreateDirectory(Path.Combine(projects, "C--code-app")).FullName;
            var now = DateTimeOffset.UtcNow;
            void Log(string session, params string[] lines) => File.WriteAllText(Path.Combine(folder, session + ".jsonl"), string.Join("\n", lines) + "\n");
            var watch = new SessionWatch(projects, asking);

            Assert.Equal(ClaudeCodeState.Idle, watch.Check(now));
            Log("a", Prompt("go", now.AddSeconds(-20)), Answer("tool_use", now.AddSeconds(-10)));
            Assert.Equal(ClaudeCodeState.Working, watch.Check(now));
            Log("b", Prompt("go", now.AddSeconds(-20)), Answer("end_turn", now.AddSeconds(-5)));
            Assert.Equal(ClaudeCodeState.YourTurn, watch.Check(now));

            // The hook's file for session a, newer than its log: a prompt is open there.
            Directory.CreateDirectory(asking);
            var marker = Path.Combine(asking, "a" + ApprovalHook.Extension);
            File.WriteAllText(marker, "");
            File.SetLastWriteTimeUtc(marker, DateTime.UtcNow.AddSeconds(2));
            Assert.Equal(ClaudeCodeState.NeedsApproval, watch.Check(now.AddSeconds(3)));

            // Approved: the result lands in the log, newer than the file.
            Log("a", Prompt("go", now.AddSeconds(-20)), Answer("tool_use", now.AddSeconds(-10)), ToolResult(now.AddSeconds(4)));
            File.SetLastWriteTimeUtc(Path.Combine(folder, "a.jsonl"), DateTime.UtcNow.AddSeconds(4));
            Assert.Equal(ClaudeCodeState.YourTurn, watch.Check(now.AddSeconds(5)));
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    [Fact]
    public void TheHookIsAddedOnceAndRemovedWithoutTouchingTheRest()
    {
        const string settings = """
            {
              "model": "opus",
              "hooks": {
                "PermissionRequest": [ { "matcher": "Bash", "hooks": [ { "type": "command", "command": "notify 'it'" } ] } ],
                "Stop": [ { "hooks": [ { "type": "command", "command": "say done" } ] } ]
              }
            }
            """;
        Assert.False(ApprovalHook.IsIn(settings));
        var added = ApprovalHook.Add(settings, @"C:\Users\me\AppData\Local\TokenWidget\Asking", @"C:\Windows\System32\WindowsPowerShell\v1.0\powershell.exe");
        Assert.True(ApprovalHook.IsIn(added));
        Assert.Equal(added, ApprovalHook.Add(added, @"C:\x", "powershell.exe"));
        Assert.Contains("notify 'it'", added);  // not escaped into \u0027
        var groups = JsonNode.Parse(added)!["hooks"]!["PermissionRequest"]!.AsArray();
        Assert.Equal(2, groups.Count);
        var entry = groups[1]!["hooks"]![0]!;
        Assert.True(entry["async"]!.GetValue<bool>());
        Assert.EndsWith("powershell.exe", entry["command"]!.GetValue<string>());

        var removed = JsonNode.Parse(ApprovalHook.Remove(added))!;
        Assert.True(JsonNode.DeepEquals(JsonNode.Parse(settings), removed));
        // Alone in a new file, it leaves an empty object behind.
        Assert.Equal("{}", ApprovalHook.Remove(ApprovalHook.Add(null, @"C:\x", "powershell.exe")).Trim());
        Assert.ThrowsAny<System.Text.Json.JsonException>(() => ApprovalHook.Add("{ not json", @"C:\x", "powershell.exe"));
    }

    [Fact]
    public void TheHookScriptDropsTheSessionsFile()
    {
        if (!OperatingSystem.IsWindows() || !File.Exists(ApprovalHook.PowerShell)) return;
        var asking = Path.Combine(Path.GetTempPath(), "tw-asking-" + Guid.NewGuid().ToString("N"), "it's here");
        try
        {
            var entry = ApprovalHook.Entry(asking, ApprovalHook.PowerShell);
            var start = new ProcessStartInfo(ApprovalHook.PowerShell) { RedirectStandardInput = true, RedirectStandardError = true, UseShellExecute = false, CreateNoWindow = true };
            foreach (var arg in entry["args"]!.AsArray()) start.ArgumentList.Add(arg!.GetValue<string>());
            using (var run = Process.Start(start)!)
            {
                run.StandardInput.Write("""{"session_id":"0f8e-41aa","hook_event_name":"PermissionRequest","tool_name":"Bash","tool_input":{"command":"rm -rf x"}}""");
                run.StandardInput.Close();
                Assert.True(run.WaitForExit(30_000));
                Assert.Equal("", run.StandardError.ReadToEnd());
            }
            var file = Path.Combine(asking, "0f8e-41aa" + ApprovalHook.Extension);
            Assert.True(File.Exists(file));
            Assert.Equal(0, new FileInfo(file).Length);  // nothing from the request is kept
        }
        finally
        {
            var dir = Path.GetDirectoryName(asking)!;
            if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true);
        }
    }
}
