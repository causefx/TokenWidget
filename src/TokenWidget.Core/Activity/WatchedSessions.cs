using System.Globalization;
using System.Text.Json;

namespace TokenWidget.Core.Activity;

/// What one Claude Code session is doing right now, for its watcher (TokenEater's Agent Watchers).
public enum SessionState { Idle, Thinking, ToolExec, Waiting, Subagent, Compacting }

/// What a watcher says about its session. Simple mode has three (done, needs you, working); detailed
/// mode splits working into what the agent does.
public enum WatcherStatus { Done, NeedsYou, Working, Thinking, Executing, Subagent, Compacting }

/// How the session was started: in a terminal (cli), or by an editor's extension (VS Code and its forks).
public enum SessionSource { Unknown, Terminal, Editor }

/// What a watcher's first line names: the branch when it is not the default one, the project with
/// the branch after the state, or the conversation's title.
public enum WatcherTitles { BranchFirst, ProjectAndBranch, SessionTitle }

/// A subagent at work for a session. Kind: "Explore", "general-purpose", "T3 Code"; "" when not known.
/// State: what it is doing; null when nothing says (another provider's agent, one just started).
public sealed record WatchedSubagent(string Kind, SessionState? State)
{
    /// Its task in the few words it was started with ("Find the login page"): for the screen only, never
    /// logged or saved. Null: none was given.
    public string? Task { get; init; }
    public string? Model { get; init; }
    /// When it started. Null when that says nothing about now: it was given more to do after it had finished.
    public DateTimeOffset? Since { get; init; }
    /// The account it runs on when that is not its session's: T3 Code can start a task on another one.
    public string? Account { get; init; }
    /// 0 for the session's own, 1 for a subagent's subagent, and so on.
    public int Level { get; init; }
    /// The id Claude Code knows it by. Null for a task T3 Code handed out: that one has its Thread.
    public string? Id { get; init; }
    public T3Thread? Thread { get; init; }
}

/// One row of the list beside a card: a subagent's task (or its kind, when none was given), what it is
/// doing, what it is ("Explore · Haiku 5.5"), for how long, how deep it is nested, and its account when
/// that is not its session's.
public readonly record struct SubagentRow(string Title, WatcherStatus Status, string Doing, string? Detail, string? Time, int Level = 0, string? Account = null);

/// A card's second line. Subagents: how many work next to what the session itself does. Doing: what
/// they do, when the session only waits for them, and the Kind of a single one. Short: the count in
/// fewer letters, for a card with no room for it.
public readonly record struct StateLine(string Label, string? Subagents = null, string? Short = null, WatcherStatus? Doing = null, string? Kind = null);

/// One live Claude Code session: a running process that Claude Code's registry declares, with what
/// the end of its log says. Only names, times and counts: no text of the conversation.
public sealed record WatchedSession(string Id, string ProjectPath, SessionState State, DateTimeOffset LastUpdate, DateTimeOffset StartedAt)
{
    /// The account (ClaudeAccount.Id) whose config folder declares the session.
    public string Account { get; init; } = "";
    /// Its process. One T3 Code has put to rest has none: then that of a task it waits for, which leads
    /// to the same window.
    public int Pid { get; init; }
    /// When its log last said where the turn stands. Null: it never did.
    public DateTimeOffset? TurnAt { get; init; }
    public string? GitBranch { get; init; }
    /// The name given with /rename (or by the app that started the session).
    public string? UserName { get; init; }
    /// The title Claude Code wrote for the conversation.
    public string? Title { get; init; }
    public string? Model { get; init; }
    public string? TranscriptPath { get; init; }
    /// "cli", "claude-vscode", ...: how the process was started, for the jump to it.
    public string? Entrypoint { get; init; }
    public SessionSource Source { get; init; }
    /// The prompt's size at the last answer (input + cache), and the model's window.
    public int? ContextTokens { get; init; }
    public int? ContextMax { get; init; }
    /// The subagents at work for the session, the longest running first. Empty: none.
    public IReadOnlyList<WatchedSubagent> Subagents { get; init; } = [];

    public string ProjectName
    {
        get
        {
            var trimmed = ProjectPath.TrimEnd('\\', '/');
            var cut = trimmed.LastIndexOfAny(['\\', '/']);
            var name = cut >= 0 ? trimmed[(cut + 1)..] : trimmed;
            return name.Length > 0 ? name : ProjectPath;
        }
    }

    /// Null on the default branches: they say nothing.
    public string? VisibleBranch => GitBranch is null or "" or "main" or "master" or "HEAD" ? null : GitBranch;

    /// How full the context window is, 0 to 1. Null until the session has an answer.
    public double? ContextFraction =>
        ContextTokens is { } tokens && ContextMax is > 0 and var max ? Math.Min(1, (double)tokens / max) : null;
}

public static class Watchers
{
    /// The agent is busy, as opposed to done or waiting for you.
    public static bool IsWorking(this SessionState state) =>
        state is SessionState.Thinking or SessionState.ToolExec or SessionState.Subagent or SessionState.Compacting;

    public static WatcherStatus Status(SessionState state, bool detailed) => state switch
    {
        SessionState.Idle => WatcherStatus.Done,
        SessionState.Waiting => WatcherStatus.NeedsYou,
        SessionState.Thinking => detailed ? WatcherStatus.Thinking : WatcherStatus.Working,
        SessionState.ToolExec => detailed ? WatcherStatus.Executing : WatcherStatus.Working,
        SessionState.Subagent => detailed ? WatcherStatus.Subagent : WatcherStatus.Working,
        _ => detailed ? WatcherStatus.Compacting : WatcherStatus.Working,
    };

    /// The legend's rows, in order.
    public static IReadOnlyList<WatcherStatus> Legend(bool detailed) => detailed
        ? [WatcherStatus.Done, WatcherStatus.NeedsYou, WatcherStatus.Thinking, WatcherStatus.Executing, WatcherStatus.Subagent, WatcherStatus.Compacting]
        : [WatcherStatus.Done, WatcherStatus.NeedsYou, WatcherStatus.Working];

    /// The word on the card.
    public static string Label(this WatcherStatus status) => status switch
    {
        WatcherStatus.Done => "Done",
        WatcherStatus.NeedsYou => "Needs you",
        WatcherStatus.Working => "Working",
        WatcherStatus.Thinking => "Thinking",
        WatcherStatus.Executing => "Executing",
        WatcherStatus.Subagent => "Subagent",
        _ => "Compacting",
    };

    /// The legend's line in Settings.
    public static string Explain(this WatcherStatus status) => status switch
    {
        WatcherStatus.Done => "Finished its turn",
        WatcherStatus.NeedsYou => "Waits for an answer or a permission",
        WatcherStatus.Working => "At work",
        WatcherStatus.Thinking => "The model is on it",
        WatcherStatus.Executing => "Runs a tool",
        WatcherStatus.Subagent => "Waits for its subagents",
        _ => "Summarizes a long conversation",
    };

    /// The state on a card's second line, with the subagents at work: how many, next to what the
    /// session itself does, or what they do when it only waits for them.
    public static StateLine StateLine(WatchedSession session, bool detailed)
    {
        var status = Status(session.State, detailed);
        var count = session.Subagents.Count;
        if (count == 0) return new(status.Label());
        var many = count == 1 ? "1 subagent" : $"{count} subagents";
        if (status != WatcherStatus.Subagent) return new(status.Label(), many, $"+{count}");
        var single = count == 1 ? session.Subagents[0].Kind : "";
        return new(count == 1 ? status.Label() : many, Short: count == 1 ? null : $"{count} agents", Doing: Doing(session.Subagents), Kind: single.Length > 0 ? single : null);
    }

    /// What subagents do together: the one thing they all do, or just "working" when they differ. One
    /// that waits for subagents of its own says nothing next to those. Null: nothing is known of any.
    private static WatcherStatus? Doing(IReadOnlyList<WatchedSubagent> subagents)
    {
        var states = subagents.Select(s => s.State).Distinct().ToList();
        if (states.Count > 1) states.Remove(SessionState.Subagent);
        return states is not [var only] ? WatcherStatus.Working
            : only is null ? null
            : only == SessionState.Subagent ? WatcherStatus.Working : Status(only.Value, detailed: true);
    }

    /// A subagent's row in the list beside its session's card.
    public static SubagentRow Row(WatchedSubagent subagent, bool detailed, DateTimeOffset now)
    {
        // At work, whatever it is on: only what runs is listed.
        var status = subagent.State is { } state ? Status(state, detailed) : WatcherStatus.Working;
        var kind = subagent.Kind.Length > 0 ? subagent.Kind : null;
        var about = string.Join(" · ", new[] { subagent.Task is null ? null : kind, subagent.Model is { } model ? ModelPrices.DisplayName(model) : null }.Where(t => t is not null));
        return new(subagent.Task ?? kind ?? WatcherStatus.Subagent.Label(), status,
            status == WatcherStatus.Subagent ? "Running subagents" : status.Label(), about.Length > 0 ? about : null,
            subagent.Since is { } since ? Elapsed(now - since) : null, subagent.Level, subagent.Account);
    }

    /// "<1 min", "12 min", "2 h 14 min".
    public static string Elapsed(TimeSpan span) => span.TotalMinutes < 1 ? "<1 min" : ActivityReport.Duration(span);

    /// A name someone (or an agent) gave a task, as one line of the screen: null when there is nothing in it.
    public static string? OneLine(string? text)
    {
        const int most = 160;
        var line = string.Join(' ', (text ?? "").Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        return line.Length == 0 ? null : line.Length > most ? line[..most] : line;
    }

    /// A card's two lines: its title, and what follows the state on the second line (null: nothing).
    public static (string Title, string? Detail) Lines(WatchedSession session, WatcherTitles titles)
    {
        switch (titles)
        {
            case WatcherTitles.ProjectAndBranch:
                return (session.UserName ?? session.ProjectName, session.VisibleBranch);
            case WatcherTitles.SessionTitle:
                var title = session.UserName ?? session.Title ?? session.ProjectName;
                // The title names the work, not where it happens.
                return (title, title == session.ProjectName ? session.VisibleBranch : session.ProjectName);
            default:
                return (session.UserName ?? session.VisibleBranch ?? session.ProjectName, null);
        }
    }

    public static SessionSource SourceOf(string? entrypoint) => entrypoint switch
    {
        null or "" => SessionSource.Unknown,
        "cli" => SessionSource.Terminal,
        _ when entrypoint.Contains("vscode", StringComparison.OrdinalIgnoreCase) || entrypoint.Contains("jetbrains", StringComparison.OrdinalIgnoreCase) => SessionSource.Editor,
        _ => SessionSource.Unknown,
    };
}

/// What the end of a session's log says: where the turn stands, the folder and branch, the model,
/// how full the context is, and the conversation's title. State is null when no line told the turn.
public sealed record SessionTailInfo(SessionState? State, DateTimeOffset At, string? Cwd, string? GitBranch, string? Model, int? ContextTokens, int MaxContextSeen, string? Title)
{
    /// The name someone gave the conversation, with /rename or in the app that started it.
    public string? Name { get; init; }
    /// The piece began in the middle of the answer whose tool calls are open: a longer one may say more.
    public bool Cut { get; init; }
}

/// Reads the end of a session log for its watcher. A port of TokenEater's JSONLParser with what
/// Claude Code writes today: only line types, stop reasons, tool names, token counts and the title
/// are looked at.
public static class SessionTail
{
    private static readonly byte[][] Marks =
    [
        "\"type\":\"assistant\""u8.ToArray(), "\"type\":\"user\""u8.ToArray(), "\"type\":\"system\""u8.ToArray(),
        "\"type\":\"progress\""u8.ToArray(), "\"type\":\"ai-title\""u8.ToArray(), "\"type\":\"custom-title\""u8.ToArray(),
    ];

    /// The first line of the piece may be cut and the last one still being written: lines that don't
    /// parse are skipped. Null when nothing in the piece says anything. subagent: the piece is a
    /// subagent's own log, where Claude Code marks every line as a sidechain.
    public static SessionTailInfo? Read(ReadOnlySpan<byte> tail, bool subagent = false)
    {
        SessionState? state = null;
        DateTimeOffset at = default;
        (SessionState State, DateTimeOffset At)? heldMeta = null;
        string? cwd = null, branch = null, model = null, title = null, name = null;
        int? context = null;
        var maxContext = 0;
        OpenCalls? calls = null;

        var end = tail.Length;
        while (end > 0)
        {
            var start = tail[..end].LastIndexOf((byte)'\n') + 1;
            var line = tail[start..end];
            end = start - 1;
            if (line.Length < 8 || !Wanted(line)) continue;
            try
            {
                var reader = new Utf8JsonReader(line);
                using var doc = JsonDocument.ParseValue(ref reader);
                var root = doc.RootElement;
                if (root.ValueKind != JsonValueKind.Object) continue;
                var type = Text(root, "type");
                if (type == "ai-title") { title ??= NotEmpty(Text(root, "aiTitle")); continue; }
                if (type == "custom-title") { name ??= NotEmpty(Text(root, "customTitle")); title ??= name; continue; }
                if (type is not ("assistant" or "user" or "system" or "progress")) continue;
                if (!subagent && Flag(root, "isSidechain")) continue;

                if (cwd is null && Text(root, "sessionId").Length > 0 && Text(root, "cwd") is { Length: > 0 } folder)
                {
                    cwd = folder;
                    branch = NotEmpty(Text(root, "gitBranch"));
                }
                var hasMessage = root.TryGetProperty("message", out var message) && message.ValueKind == JsonValueKind.Object;
                if (type == "assistant" && hasMessage)
                {
                    if (model is null && Text(message, "model") is { Length: > 0 } answers && answers != "<synthetic>") model = answers;
                    if (message.TryGetProperty("usage", out var usage) && usage.ValueKind == JsonValueKind.Object)
                    {
                        var size = Number(usage, "input_tokens") + Number(usage, "cache_creation_input_tokens") + Number(usage, "cache_read_input_tokens");
                        if (context is null && size > 0) context = size;
                        if (size > maxContext) maxContext = size;
                    }
                }

                calls?.Take(type, root, hasMessage ? message : default);
                if (state is null && DateTimeOffset.TryParse(Text(root, "timestamp"), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var lineAt))
                {
                    var meta = type == "user" && Flag(root, "isMeta");
                    var candidate = meta ? SessionState.Thinking : StateOf(type, root, hasMessage ? message : default);
                    if (meta)
                    {
                        // Lines Claude Code writes itself (hook feedback, notices). One landing while a tool
                        // call is open must not read as thinking; one after the turn ended opens a new turn.
                        heldMeta ??= (SessionState.Thinking, lineAt);
                    }
                    else if (candidate is { } found)
                    {
                        var open = found is SessionState.ToolExec or SessionState.Waiting or SessionState.Subagent;
                        (state, at) = heldMeta is { } held && !open ? held : (found, lineAt);
                        if (hasMessage && (open || found == SessionState.Thinking))
                        {
                            calls = new OpenCalls();
                            calls.Take(type, root, message);
                        }
                    }
                }
            }
            catch (JsonException) { continue; }
            if (state is not null && calls is not { Following: true } && context is not null && cwd is not null) break;
        }

        if (state is null && heldMeta is { } only) (state, at) = only;
        if (calls?.Open is { } waits) state = waits;
        if (state is null && cwd is null && title is null && context is null) return null;
        return new SessionTailInfo(state, at, cwd, branch, model, context, maxContext, title) { Name = name, Cut = calls is { Following: true } };
    }

    /// The tool calls of the last answer that have no result yet, found by walking back from the end
    /// of the log. One answer can ask for several tools at once, and Claude Code writes each result as
    /// it comes in: the first one back does not put the model on it while the others still run.
    private sealed class OpenCalls
    {
        private readonly HashSet<string> _results = [];
        private string? _answer;

        /// Still inside the answer: the next line back may be another of its calls.
        public bool Following { get; private set; } = true;
        /// What the open calls make the session: waiting for you, for a subagent, or running a tool.
        public SessionState? Open { get; private set; }

        public void Take(string type, JsonElement root, JsonElement message)
        {
            if (!Following || type is not ("user" or "assistant") || Flag(root, "isMeta")) return;
            var blocks = message.ValueKind == JsonValueKind.Object && message.TryGetProperty("content", out var content) && content.ValueKind == JsonValueKind.Array ? content : default;
            if (type == "assistant")
            {
                var id = message.ValueKind == JsonValueKind.Object ? Text(message, "id") : "";
                if (id.Length == 0 || _answer is not null && _answer != id) { Following = false; return; }
                _answer = id;
            }
            var results = false;
            if (blocks.ValueKind == JsonValueKind.Array)
                foreach (var block in blocks.EnumerateArray())
                {
                    if (block.ValueKind != JsonValueKind.Object) continue;
                    if (Text(block, "type") == "tool_result") { results = true; _results.Add(Text(block, "tool_use_id")); }
                    else if (type == "assistant" && Text(block, "type") == "tool_use" && Text(block, "id") is { Length: > 0 } call && !_results.Contains(call))
                        Open = More(Open, StateOfTool(Text(block, "name")));
                }
            // A prompt: the turn began here.
            if (type == "user" && !results) Following = false;
        }

        private static SessionState More(SessionState? a, SessionState b) =>
            a is null || b == SessionState.Waiting || b == SessionState.Subagent && a == SessionState.ToolExec ? b : a.Value;
    }

    private static bool Wanted(ReadOnlySpan<byte> line)
    {
        foreach (var mark in Marks)
            if (line.IndexOf(mark) >= 0) return true;
        return false;
    }

    /// What one line says about the turn; null when it says nothing (bookkeeping, a local command).
    private static SessionState? StateOf(string type, JsonElement root, JsonElement message)
    {
        switch (type)
        {
            case "system":
                return Text(root, "subtype") is "turn_duration" or "stop_hook_summary" or "compact_boundary" ? SessionState.Idle : null;
            case "progress":
                var kind = root.TryGetProperty("data", out var data) && data.ValueKind == JsonValueKind.Object ? Text(data, "type") : "";
                return kind switch
                {
                    "bash_progress" or "mcp_progress" or "hook_progress" or "waiting_for_task" => SessionState.ToolExec,
                    "agent_progress" => SessionState.Subagent,
                    _ => SessionState.Thinking,
                };
            case "assistant":
                if (message.ValueKind != JsonValueKind.Object) return SessionState.Thinking;
                switch (Text(message, "stop_reason"))
                {
                    case "" or "pause_turn": return SessionState.Thinking;   // still streaming
                    case "tool_use":
                        return StateOfTool(ToolOf(message));
                    default: return SessionState.Idle;                        // end_turn, stop_sequence, max_tokens, refusal
                }
            default:    // user
                if (message.ValueKind != JsonValueKind.Object || !message.TryGetProperty("content", out var content)) return null;
                var first = "";
                if (content.ValueKind == JsonValueKind.String) first = content.GetString() ?? "";
                else if (content.ValueKind == JsonValueKind.Array)
                {
                    foreach (var block in content.EnumerateArray())
                    {
                        if (block.ValueKind != JsonValueKind.Object) continue;
                        // A subagent asked for its answer in a set form gives it as a tool call: the last thing it does.
                        if (Text(block, "type") == "tool_result") return Flag(root, "toolEndsTurn") ? SessionState.Idle : SessionState.Thinking;
                        if (Text(block, "type") == "text") { first = Text(block, "text"); break; }
                    }
                }
                else return null;
                // Esc, or "No" in a permission prompt: Claude Code stops and waits for you.
                if (first.StartsWith("[Request interrupted", StringComparison.Ordinal)) return SessionState.Idle;
                // Slash commands that run locally (/model, /clear) and ! shell lines don't start the model.
                if (first.StartsWith("<command-", StringComparison.Ordinal) || first.StartsWith("<local-command", StringComparison.Ordinal)
                    || first.StartsWith("<bash-", StringComparison.Ordinal)) return null;
                return SessionState.Thinking;
        }
    }

    private static SessionState StateOfTool(string tool) => tool switch
    {
        "AskUserQuestion" => SessionState.Waiting,
        "Task" or "Agent" or "mcp__t3-code__delegate_task" => SessionState.Subagent,
        _ => SessionState.ToolExec,
    };

    /// The tool an answer asked for. Claude Code writes one line per content block, so it is one.
    private static string ToolOf(JsonElement message)
    {
        if (!message.TryGetProperty("content", out var content) || content.ValueKind != JsonValueKind.Array) return "";
        var tool = "";
        foreach (var block in content.EnumerateArray())
            if (block.ValueKind == JsonValueKind.Object && Text(block, "type") == "tool_use")
            {
                tool = Text(block, "name");
                if (tool == "AskUserQuestion") return tool;
            }
        return tool;
    }

    private static string Text(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";

    private static string? NotEmpty(string text) => text.Length > 0 ? text : null;

    private static bool Flag(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.True;

    private static int Number(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt64(out var n) ? (int)Math.Clamp(n, 0, int.MaxValue) : 0;
}

/// One entry of Claude Code's registry of running sessions, "<config folder>\sessions\<pid>.json":
/// the session the process is on, where it runs, how it was started, its name, and whether Claude
/// Code itself says it is busy.
public sealed record SessionEntry(int Pid, string SessionId)
{
    public string? Cwd { get; init; }
    /// When the process started (Windows file time), against a pid used again by another process.
    public DateTimeOffset? ProcessStart { get; init; }
    public DateTimeOffset? StartedAt { get; init; }
    public string? Entrypoint { get; init; }
    public string? Name { get; init; }
    /// "user" (or missing) for a name someone gave, "auto" for Claude Code's title, "derived" for "project-01".
    public string? NameSource { get; init; }
    /// "busy" or "idle", as Claude Code writes it.
    public string? Status { get; init; }
    public DateTimeOffset? StatusAt { get; init; }

    /// The name someone gave the session. Derived names ("myproject-01") say less than the branch.
    public string? UserName => NameSource is null or "user" && !string.IsNullOrEmpty(Name) ? Name : null;

    /// The title Claude Code gave the conversation, when the registry carries it.
    public string? AutoTitle => NameSource == "auto" && !string.IsNullOrEmpty(Name) ? Name : null;
}

public static class SessionRegistry
{
    /// Every readable entry of a sessions folder. A missing folder (an account never used) is empty.
    public static IReadOnlyList<SessionEntry> Read(string sessionsFolder)
    {
        var entries = new List<SessionEntry>();
        try
        {
            if (!Directory.Exists(sessionsFolder)) return entries;
            foreach (var file in Directory.EnumerateFiles(sessionsFolder, "*.json"))
            {
                if (!int.TryParse(Path.GetFileNameWithoutExtension(file), NumberStyles.None, CultureInfo.InvariantCulture, out var pid)) continue;
                try
                {
                    using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                    var bytes = new byte[Math.Min(stream.Length, 64 << 10)];
                    stream.ReadExactly(bytes);
                    if (Parse(bytes, pid) is { } entry) entries.Add(entry);
                }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
        return entries;
    }

    public static SessionEntry? Parse(ReadOnlySpan<byte> json, int pid)
    {
        try
        {
            var reader = new Utf8JsonReader(json);
            using var doc = JsonDocument.ParseValue(ref reader);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return null;
            var session = Text(root, "sessionId");
            if (session is null) return null;
            return new SessionEntry(pid, session)
            {
                Cwd = Text(root, "cwd"),
                ProcessStart = FileTime(root, "procStart"),
                StartedAt = Millis(root, "startedAt"),
                Entrypoint = Text(root, "entrypoint"),
                Name = Text(root, "name"),
                NameSource = Text(root, "nameSource"),
                Status = Text(root, "status"),
                StatusAt = Millis(root, "statusUpdatedAt") ?? Millis(root, "updatedAt"),
            };
        }
        catch (JsonException) { return null; }
    }

    private static string? Text(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String && v.GetString() is { Length: > 0 } text ? text : null;

    private static long? Whole(JsonElement e, string name)
    {
        if (!e.TryGetProperty(name, out var v)) return null;
        if (v.ValueKind == JsonValueKind.Number && v.TryGetInt64(out var n)) return n;
        return v.ValueKind == JsonValueKind.String && long.TryParse(v.GetString(), NumberStyles.None, CultureInfo.InvariantCulture, out var s) ? s : null;
    }

    private static DateTimeOffset? Millis(JsonElement e, string name) =>
        Whole(e, name) is > 0 and < 253_402_300_800_000 and var ms ? DateTimeOffset.FromUnixTimeMilliseconds(ms) : null;

    private static DateTimeOffset? FileTime(JsonElement e, string name)
    {
        if (Whole(e, name) is not (> 0 and var ticks)) return null;
        try { return DateTimeOffset.FromFileTime(ticks); }
        catch (ArgumentOutOfRangeException) { return null; }
    }
}

/// One Claude Code config folder the watchers read: its session logs, its registry of running
/// sessions, and the account it belongs to.
public sealed record SessionRoot(string ProjectsFolder, string SessionsFolder, string Account);

/// Finds the Claude Code sessions running on this PC and what each is doing. A port of TokenEater's
/// SessionMonitorService: the registry says which process is on which session, so nothing is guessed
/// from working folders. Reads only the registry entries, the ends of those sessions' logs and of their
/// subagents' when they changed, next to a subagent's log its kind, its task and whether it is done (a
/// workflow's agents: the run's journal), the approval hook's files, and what T3CodeThreads says. Not
/// thread safe: one caller at a time.
///
/// processStarted: when the process with a pid started, or null when no such process runs.
/// t3: the threads T3 Code started for other threads (null: not looked at).
public sealed class SessionMonitor(Func<int, DateTimeOffset?> processStarted, string? askFolder, T3CodeThreads? t3 = null)
{
    /// A compaction's log written this lately means it is under way.
    public static readonly TimeSpan HelperFresh = TimeSpan.FromSeconds(15);
    /// A subagent not known to be done counts as at work until its log has been quiet this long: a build
    /// it runs, or a subagent of its own, may take that.
    public static readonly TimeSpan SubagentSilent = TimeSpan.FromHours(1);
    /// The same for a workflow's agent, whose log is all there is once its run was stopped: a little more
    /// than the ten minutes Claude Code lets one command take.
    public static readonly TimeSpan AgentSilent = TimeSpan.FromMinutes(12);

    private sealed class Tail
    {
        public DateTimeOffset Began;
        public long Length, Modified;
        public SessionTailInfo? Info;
        public string? Title, Name;
        public bool Large;
    }

    private readonly Dictionary<string, Tail> _tails = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, (long Length, long Modified, SessionTailInfo? Info)> _helpers = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, (long Modified, HelperInfo Info)> _infos = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, Journal> _journals = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, (string? Path, DateTimeOffset Looked)> _transcripts = new(StringComparer.OrdinalIgnoreCase);
    private DateTimeOffset _t3Ran;   // when a session T3 Code started was last seen running

    public IReadOnlyList<WatchedSession> Scan(IReadOnlyList<SessionRoot> roots, DateTimeOffset now)
    {
        var sessions = new List<WatchedSession>();
        var asks = SessionWatch.ReadAsks(askFolder, now);
        var pids = new HashSet<int>();
        var ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var liveLogs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var liveTails = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var liveHelpers = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var root in roots)
        {
            foreach (var entry in SessionRegistry.Read(root.SessionsFolder))
            {
                // A pid belongs to the folder that declares it; the first folder wins a tie.
                if (pids.Contains(entry.Pid) || !Alive(entry) || !ids.Add(entry.SessionId)) continue;
                pids.Add(entry.Pid);

                var path = Transcript(root, entry.SessionId, now, liveLogs);
                Tail? tail = null;
                DateTimeOffset? written = null;
                if (path is not null && Read(path) is { } read)
                {
                    (tail, written) = read;
                    liveTails.Add(path);
                }
                var info = tail?.Info;
                var asked = asks.TryGetValue(entry.SessionId, out var at) ? at : (DateTimeOffset?)null;
                var helpers = path is null ? Helping.None : Helpers(path, entry, asked, now, liveHelpers);
                var state = Resolve(info, entry.Status, entry.StatusAt, asked, helpers.Answered, helpers.Compacting, helpers.Subagents.Count > 0, now);
                var started = entry.StartedAt ?? entry.ProcessStart ?? written ?? now;
                // T3 Code ends and starts a thread's process as it needs one. The thread's own age keeps its
                // place, and the log its name: only its first process's entry says that someone gave it one.
                var t3Code = entry.Entrypoint == T3CodeThreads.Entrypoint;
                if (t3Code && tail is not null) started = tail.Began;
                // Subagents write to their own logs: a session waiting for them is not a silent one.
                var last = written ?? entry.StatusAt ?? started;
                if (helpers.LastWrite is { } inner && inner > last) last = inner;
                var session = FromLog(root, entry.SessionId, path, tail, last, started);
                sessions.Add(session with
                {
                    ProjectPath = entry.Cwd ?? session.ProjectPath,
                    State = state,
                    Pid = entry.Pid,
                    UserName = entry.UserName ?? (t3Code ? entry.AutoTitle ?? session.UserName : null),
                    Title = entry.AutoTitle ?? session.Title,
                    Entrypoint = entry.Entrypoint,
                    Source = Watchers.SourceOf(entry.Entrypoint),
                    Subagents = helpers.Subagents,
                });
            }
        }

        // T3 Code is asked while it runs a session here, and a little longer: between the end of a task's
        // process and the start of the one that waited for it there may be none.
        if (sessions.Any(s => s.Entrypoint == T3CodeThreads.Entrypoint)) _t3Ran = now;
        var children = t3 is not null && now - _t3Ran < T3CodeThreads.Handover ? t3.Children() : [];
        foreach (var (id, works) in T3CodeThreads.Resting(sessions, children, now))
            foreach (var root in roots)
                if (Transcript(root, id, now, liveLogs) is { } path && Read(path) is var (tail, written))
                {
                    liveTails.Add(path);
                    sessions.Add(FromLog(root, id, path, tail, written, tail.Began) with { Pid = works?.Pid ?? 0, Entrypoint = T3CodeThreads.Entrypoint });
                    break;
                }

        foreach (var gone in _tails.Keys.Where(k => !liveTails.Contains(k)).ToList()) _tails.Remove(gone);
        foreach (var gone in _helpers.Keys.Where(k => !liveHelpers.Contains(k)).ToList()) _helpers.Remove(gone);
        foreach (var gone in _infos.Keys.Where(k => !liveHelpers.Contains(k)).ToList()) _infos.Remove(gone);
        foreach (var gone in _journals.Keys.Where(k => !liveHelpers.Contains(k)).ToList()) _journals.Remove(gone);
        foreach (var gone in _transcripts.Keys.Where(k => !liveLogs.Contains(k)).ToList()) _transcripts.Remove(gone);
        sessions.Sort((a, b) => a.StartedAt != b.StartedAt ? a.StartedAt.CompareTo(b.StartedAt) : string.CompareOrdinal(a.Id, b.Id));
        return children.Count > 0 ? T3CodeThreads.Fold(sessions, children, now) : sessions;
    }

    /// What a session's log says about it, which is all there is of one without a process: idle.
    private static WatchedSession FromLog(SessionRoot root, string id, string? path, Tail? tail, DateTimeOffset last, DateTimeOffset started)
    {
        var info = tail?.Info;
        return new(id, info?.Cwd ?? "", SessionState.Idle, last, started)
        {
            Account = root.Account,
            TurnAt = info?.State is null ? null : info.At,
            GitBranch = info?.GitBranch,
            UserName = tail?.Name,
            Title = tail?.Title,
            Model = info?.Model,
            TranscriptPath = path,
            ContextTokens = info?.ContextTokens,
            ContextMax = info?.ContextTokens is null ? null : tail!.Large || (info.Model?.Contains("[1m]", StringComparison.OrdinalIgnoreCase) ?? false) ? 1_000_000 : 200_000,
        };
    }

    /// One session's state from everything known about it. The end of its log gives the detail
    /// (thinking, a tool, a subagent); the approval hook says a permission prompt is open, which the
    /// log can't; Claude Code's own "busy" or "idle" settles what the log leaves open (a turn stopped
    /// with Esc, a prompt just sent). A turn that ended while a subagent still runs (one started in
    /// the background) is not done: Claude Code goes on by itself when the subagent reports back.
    public static SessionState Resolve(SessionTailInfo? tail, string? status, DateTimeOffset? statusAt, DateTimeOffset? asked,
        DateTimeOffset? answered, bool compacting, bool subagent, DateTimeOffset now)
    {
        var state = tail?.State ?? SessionState.Idle;
        var at = tail?.State is null ? (DateTimeOffset?)null : tail.At;

        if (asked is { } ask && state != SessionState.Idle && now - ask <= SessionWatch.AskFor
            && (at is null || ask >= at) && (answered is null || answered < ask))
            state = SessionState.Waiting;

        switch (status?.ToLowerInvariant())
        {
            case "idle":
                if (state.IsWorking() && (statusAt is null || at is null || statusAt >= at - TimeSpan.FromSeconds(2))) state = SessionState.Idle;
                break;
            case "busy":
                if (state == SessionState.Idle && (at is null || statusAt is { } since && since > at + TimeSpan.FromSeconds(1))) state = SessionState.Thinking;
                break;
            case { } other when other.Contains("wait", StringComparison.Ordinal) || other.Contains("permission", StringComparison.Ordinal) || other.Contains("blocked", StringComparison.Ordinal):
                state = SessionState.Waiting;
                break;
        }

        if (state == SessionState.Thinking && compacting) state = SessionState.Compacting;
        if (state == SessionState.Idle && subagent) state = SessionState.Subagent;
        return state;
    }

    /// Running, and the same process the entry was written by (a pid can be used again).
    private bool Alive(SessionEntry entry)
    {
        if (processStarted(entry.Pid) is not { } started) return false;
        return entry.ProcessStart is not { } declared || (started - declared).Duration() <= TimeSpan.FromSeconds(2);
    }

    /// The session's log: "<projects>\<folder name>\<session id>.jsonl". A resumed session keeps its
    /// log under the folder it began in, so every project folder is looked at, the newest file winning.
    /// A session with no log yet (nothing asked) is looked for again every few seconds.
    private string? Transcript(SessionRoot root, string id, DateTimeOffset now, HashSet<string> live)
    {
        var key = root.ProjectsFolder + "|" + id;
        live.Add(key);
        if (_transcripts.TryGetValue(key, out var known))
        {
            if (known.Path is not null && File.Exists(known.Path)) return known.Path;
            if (known.Path is null && now - known.Looked < TimeSpan.FromSeconds(6)) return null;
        }
        string? found = null;
        try
        {
            if (Directory.Exists(root.ProjectsFolder))
            {
                var name = id + ".jsonl";
                var newest = DateTime.MinValue;
                foreach (var folder in Directory.EnumerateDirectories(root.ProjectsFolder))
                {
                    var candidate = Path.Combine(folder, name);
                    if (!File.Exists(candidate)) continue;
                    var written = File.GetLastWriteTimeUtc(candidate);
                    if (found is null || written > newest) (found, newest) = (candidate, written);
                }
            }
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
        _transcripts[key] = (found, now);
        return found;
    }

    /// The end of a log, read again only when the file changed.
    private (Tail Tail, DateTimeOffset Written)? Read(string path)
    {
        FileInfo file;
        long length, modified;
        try
        {
            file = new FileInfo(path);
            if (!file.Exists) return null;
            (length, modified) = (file.Length, file.LastWriteTimeUtc.Ticks);
        }
        catch (IOException) { return null; }
        var written = new DateTimeOffset(modified, TimeSpan.Zero);
        if (_tails.TryGetValue(path, out var tail) && tail.Length == length && tail.Modified == modified) return (tail, written);
        tail ??= _tails[path] = new Tail { Began = new(file.CreationTimeUtc, TimeSpan.Zero) };
        try
        {
            var info = End(path, subagent: false);
            tail.Info = info;
            // The title is repeated through the log but not in every piece: one found stays.
            if (info?.Title is { } title) tail.Title = title;
            if (info?.Name is { } name) tail.Name = name;
            // A prompt over 200 thousand tokens means the model's large window, for good.
            if (info is { MaxContextSeen: > 200_000 }) tail.Large = true;
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { return null; }
        (tail.Length, tail.Modified) = (length, modified);
        return (tail, written);
    }

    /// What the last lines of a log say. Most of them are bookkeeping, and one can be large (what a tool
    /// gave back, a request Claude Code keeps): it looks further back while none tells the turn.
    private static SessionTailInfo? End(string path, bool subagent)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        for (var size = 256L << 10; ; size *= 8)
        {
            var take = (int)Math.Min(size, stream.Length);
            var buffer = new byte[take];
            stream.Seek(stream.Length - take, SeekOrigin.Begin);
            stream.ReadExactly(buffer);
            var info = SessionTail.Read(buffer, subagent);
            if (info is { State: not null, Cut: false } || take == stream.Length || size >= 16L << 20) return info;
        }
    }

    /// What a session's helpers are up to: compacting, its subagents at work, when a
    /// permission prompt was answered in one, and when one at work last wrote to its log.
    private sealed record Helping(bool Compacting, IReadOnlyList<WatchedSubagent> Subagents, DateTimeOffset? Answered, DateTimeOffset? LastWrite)
    {
        public static readonly Helping None = new(false, [], null, null);
    }

    /// The kind of an agent a workflow runs.
    private const string Workflow = "Workflow";

    /// What Claude Code keeps next to a subagent's log: its kind, its task, which subagent started it (null:
    /// the session itself), whether it is done, and since when it is that or at work.
    private readonly record struct HelperInfo(string Kind, string? Task, string? Starter, bool Finished, DateTimeOffset Since);

    /// Which agents of a workflow's run have reported, by id, from the journal next to their logs.
    private sealed class Journal
    {
        public long Read;   // to the end of its last whole line
        public readonly HashSet<string> Done = new(StringComparer.OrdinalIgnoreCase);
    }

    /// Every subagent's log of a session: its own in "<session id>\subagents", and a workflow's agents in
    /// "workflows\<run>" under it.
    internal static IEnumerable<FileInfo> HelperLogs(string folder) =>
        new DirectoryInfo(folder).EnumerateFiles("agent-*.jsonl", SearchOption.AllDirectories);

    /// The id Claude Code knows a subagent by, from its log's name.
    private static string IdOf(FileInfo log) => Path.GetFileNameWithoutExtension(log.Name)["agent-".Length..];

    /// The session's helper logs in "<session id>\subagents". Next to each subagent's log Claude Code
    /// keeps "agent-<id>.meta.json" with its kind and task, and "finished": true once it is done (a workflow's
    /// agents: a line in the run's journal), so the ones without it are at work, unless the log itself ends the
    /// turn or went quiet. A turn line newer than a permission prompt means the prompt was answered there.
    /// Only logs written lately are looked at.
    private Helping Helpers(string transcript, SessionEntry entry, DateTimeOffset? asked, DateTimeOffset now, HashSet<string> live)
    {
        var folder = Path.Combine(Path.GetDirectoryName(transcript)!, entry.SessionId, "subagents");
        var compacting = false;
        var working = new List<(string Id, string? Starter, WatchedSubagent Subagent)>();
        DateTimeOffset? answered = null, last = null;
        try
        {
            if (!Directory.Exists(folder)) return Helping.None;
            foreach (var file in HelperLogs(folder))
            {
                var written = new DateTimeOffset(file.LastWriteTimeUtc, TimeSpan.Zero);
                var quiet = now - written;
                var compaction = file.Name.StartsWith("agent-acompact-", StringComparison.OrdinalIgnoreCase);
                if (compaction && quiet < HelperFresh) compacting = true;

                // One from before this process started went with the process that ran it.
                if (!compaction && quiet < SubagentSilent && (entry.ProcessStart is not { } start || written >= start))
                {
                    live.Add(file.FullName);
                    var info = InfoOf(file);
                    var silent = info.Kind == Workflow ? AgentSilent : SubagentSilent;
                    // Done, unless its log goes on after that: given more to do, by a Claude Code that left the file
                    // next to it as it was. Only a newer line says so: a log can be written again for less.
                    if (quiet < silent && (!info.Finished || written > info.Since) && !Reported(file, live)
                        && HelperTail(file) is var tail && tail?.State != SessionState.Idle && (!info.Finished || tail?.At > info.Since))
                    {
                        working.Add((IdOf(file), info.Starter, new(info.Kind, tail?.State) { Id = IdOf(file), Task = info.Task, Model = tail?.Model, Since = info.Finished ? null : info.Since }));
                        if (last is null || written > last) last = written;
                    }
                }
                if (asked is not { } ask || written < ask) continue;
                live.Add(file.FullName);
                if (HelperTail(file) is { State: not null } point && (answered is null || point.At > answered)) answered = point.At;
            }
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
        return new Helping(compacting, Nested(working), answered, last);
    }

    /// The longest running first, each followed by the ones it started itself, one Level deeper. Claude Code
    /// keeps the logs of them all in one folder. One whose starter is done counts as the session's own.
    private static List<WatchedSubagent> Nested(List<(string Id, string? Starter, WatchedSubagent Subagent)> working)
    {
        var ids = working.Select(w => w.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var started = working.OrderBy(w => w.Subagent.Since).ToLookup(w => w.Starter is { } starter && ids.Contains(starter) ? starter : "", StringComparer.OrdinalIgnoreCase);
        var all = new List<WatchedSubagent>();
        Add("", 0);
        return all;

        void Add(string starter, int level)
        {
            foreach (var (id, _, subagent) in started[starter])
            {
                all.Add(subagent with { Level = level });
                Add(id, level + 1);
            }
        }
    }

    /// From the file next to a subagent's log, which Claude Code writes when it starts, again when it is
    /// done or was stopped, and anew without "finished" when it is given more to do after that.
    private HelperInfo InfoOf(FileInfo log)
    {
        var unknown = new HelperInfo("", null, null, false, new DateTimeOffset(log.CreationTimeUtc, TimeSpan.Zero));
        try
        {
            var meta = new FileInfo(Path.ChangeExtension(log.FullName, ".meta.json"));
            if (!meta.Exists) return unknown;
            var modified = meta.LastWriteTimeUtc.Ticks;
            if (_infos.TryGetValue(log.FullName, out var known) && known.Modified == modified) return known.Info;
            using var stream = new FileStream(meta.FullName, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var doc = JsonDocument.Parse(stream);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return unknown;
            string? Text(string name) => root.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? Watchers.OneLine(v.GetString()) : null;
            bool Flag(string name) => root.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.True;
            var kind = Text("agentType");
            var finished = Flag("finished") || Flag("stoppedByUser");
            var since = new DateTimeOffset(modified, TimeSpan.Zero);
            // Written again while it works (it goes on in another folder): it started when it did.
            if (known.Modified != 0 && !known.Info.Finished && !finished) since = known.Info.Since;
            var info = new HelperInfo(kind == "workflow-subagent" ? Workflow : kind ?? "", Text("description"), Text("parentAgentId"), finished, since);
            _infos[log.FullName] = (modified, info);
            return info;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException) { return unknown; }   // being written or deleted
    }

    /// Whether a workflow's agent is done: the file next to its log never says so, but the run's journal
    /// gets a "result" or a "failed" line. Of each new line only the type and the agent's id are looked at.
    private bool Reported(FileInfo log, HashSet<string> live)
    {
        var file = new FileInfo(Path.Combine(log.DirectoryName!, "journal.jsonl"));
        if (!file.Exists) return false;   // not a workflow's
        live.Add(file.FullName);
        if (!_journals.TryGetValue(file.FullName, out var journal) || file.Length < journal.Read) journal = _journals[file.FullName] = new Journal();
        try
        {
            if (file.Length > journal.Read)
            {
                using var stream = new FileStream(file.FullName, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                stream.Seek(journal.Read, SeekOrigin.Begin);
                var more = new byte[stream.Length - journal.Read];
                stream.ReadExactly(more);
                var start = 0;
                while (Array.IndexOf(more, (byte)'\n', start) is >= 0 and var end)
                {
                    if (AgentDone(more.AsMemory(start, end - start)) is { } id) journal.Done.Add(id);
                    start = end + 1;
                }
                journal.Read += start;
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        return journal.Done.Contains(IdOf(log));

        static string? AgentDone(ReadOnlyMemory<byte> line)
        {
            try
            {
                using var doc = JsonDocument.Parse(line);
                var root = doc.RootElement;
                string? Text(string name) => root.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
                return root.ValueKind == JsonValueKind.Object && Text("type") is "result" or "failed" ? Text("agentId") : null;
            }
            catch (JsonException) { return null; }
        }
    }

    private SessionTailInfo? HelperTail(FileInfo file)
    {
        var (length, modified) = (file.Length, file.LastWriteTimeUtc.Ticks);
        if (_helpers.TryGetValue(file.FullName, out var was) && was.Length == length && was.Modified == modified) return was.Info;
        SessionTailInfo? info;
        try { info = End(file.FullName, subagent: true); }
        catch (IOException) { return was.Info; }
        catch (UnauthorizedAccessException) { return null; }
        _helpers[file.FullName] = (length, modified, info);
        return info;
    }
}
