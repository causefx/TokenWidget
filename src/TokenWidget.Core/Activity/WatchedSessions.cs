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

/// One live Claude Code session: a running process that Claude Code's registry declares, with what
/// the end of its log says. Only names, times and counts: no text of the conversation.
public sealed record WatchedSession(string Id, string ProjectPath, SessionState State, DateTimeOffset LastUpdate, DateTimeOffset StartedAt)
{
    /// The account (ClaudeAccount.Id) whose config folder declares the session.
    public string Account { get; init; } = "";
    public int Pid { get; init; }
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
        WatcherStatus.Subagent => "A subagent is at work",
        _ => "Summarizes a long conversation",
    };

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
public sealed record SessionTailInfo(SessionState? State, DateTimeOffset At, string? Cwd, string? GitBranch, string? Model, int? ContextTokens, int MaxContextSeen, string? Title);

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
    /// parse are skipped. Null when nothing in the piece says anything.
    public static SessionTailInfo? Read(ReadOnlySpan<byte> tail)
    {
        SessionState? state = null;
        DateTimeOffset at = default;
        (SessionState State, DateTimeOffset At)? heldMeta = null;
        string? cwd = null, branch = null, model = null, title = null;
        int? context = null;
        var maxContext = 0;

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
                if (type == "custom-title") { title ??= NotEmpty(Text(root, "customTitle")); continue; }
                if (type is not ("assistant" or "user" or "system" or "progress")) continue;
                if (Flag(root, "isSidechain")) continue;

                if (cwd is null && Text(root, "sessionId").Length > 0 && Text(root, "cwd") is { Length: > 0 } folder)
                {
                    cwd = folder;
                    branch = NotEmpty(Text(root, "gitBranch"));
                }
                var hasMessage = root.TryGetProperty("message", out var message) && message.ValueKind == JsonValueKind.Object;
                if (type == "assistant" && hasMessage)
                {
                    if (model is null && Text(message, "model") is { Length: > 0 } name && name != "<synthetic>") model = name;
                    if (message.TryGetProperty("usage", out var usage) && usage.ValueKind == JsonValueKind.Object)
                    {
                        var size = Number(usage, "input_tokens") + Number(usage, "cache_creation_input_tokens") + Number(usage, "cache_read_input_tokens");
                        if (context is null && size > 0) context = size;
                        if (size > maxContext) maxContext = size;
                    }
                }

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
                    }
                }
            }
            catch (JsonException) { continue; }
            if (state is not null && context is not null && cwd is not null) break;
        }

        if (state is null && heldMeta is { } only) (state, at) = only;
        if (state is null && cwd is null && title is null && context is null) return null;
        return new SessionTailInfo(state, at, cwd, branch, model, context, maxContext, title);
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
                        var tool = ToolOf(message);
                        return tool == "AskUserQuestion" ? SessionState.Waiting
                            : tool is "Task" or "Agent" ? SessionState.Subagent
                            : SessionState.ToolExec;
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
                        if (Text(block, "type") == "tool_result") return SessionState.Thinking;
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
/// from working folders. Reads only the registry entries, the ends of those sessions' logs when they
/// changed, and the approval hook's files. Not thread safe: one caller at a time.
///
/// processStarted: when the process with a pid started, or null when no such process runs.
public sealed class SessionMonitor(Func<int, DateTimeOffset?> processStarted, string? askFolder)
{
    /// A helper file written this lately means its work is under way (a subagent, or compacting).
    public static readonly TimeSpan HelperFresh = TimeSpan.FromSeconds(15);

    private sealed class Tail
    {
        public long Length, Modified;
        public SessionTailInfo? Info;
        public string? Title;
        public bool Large;
    }

    private readonly Dictionary<string, Tail> _tails = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, (long Length, long Modified, TurnPoint? Point)> _helpers = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, (string? Path, DateTimeOffset Looked)> _transcripts = new(StringComparer.OrdinalIgnoreCase);

    public IReadOnlyList<WatchedSession> Scan(IReadOnlyList<SessionRoot> roots, DateTimeOffset now)
    {
        var sessions = new List<WatchedSession>();
        var asks = SessionWatch.ReadAsks(askFolder, now);
        var pids = new HashSet<int>();
        var ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var liveTails = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var liveHelpers = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var root in roots)
        {
            foreach (var entry in SessionRegistry.Read(root.SessionsFolder))
            {
                // A pid belongs to the folder that declares it; the first folder wins a tie.
                if (pids.Contains(entry.Pid) || !Alive(entry) || !ids.Add(entry.SessionId)) continue;
                pids.Add(entry.Pid);

                var path = Transcript(root, entry, now);
                Tail? tail = null;
                DateTimeOffset? written = null;
                if (path is not null && Read(path) is { } read)
                {
                    (tail, written) = read;
                    liveTails.Add(path);
                }
                var info = tail?.Info;
                var asked = asks.TryGetValue(entry.SessionId, out var at) ? at : (DateTimeOffset?)null;
                var helpers = path is null ? default : Helpers(path, entry.SessionId, asked, now, liveHelpers);
                var state = Resolve(info, entry.Status, entry.StatusAt, asked, helpers.Answered, helpers.Compacting, helpers.Subagent, now);
                var folder = entry.Cwd ?? info?.Cwd ?? "";
                var started = entry.StartedAt ?? entry.ProcessStart ?? written ?? now;
                sessions.Add(new WatchedSession(entry.SessionId, folder, state, written ?? entry.StatusAt ?? started, started)
                {
                    Account = root.Account,
                    Pid = entry.Pid,
                    GitBranch = info?.GitBranch,
                    UserName = entry.UserName,
                    Title = entry.AutoTitle ?? tail?.Title,
                    Model = info?.Model,
                    TranscriptPath = path,
                    Entrypoint = entry.Entrypoint,
                    Source = Watchers.SourceOf(entry.Entrypoint),
                    ContextTokens = info?.ContextTokens,
                    ContextMax = info?.ContextTokens is null ? null : tail!.Large || (info.Model?.Contains("[1m]", StringComparison.OrdinalIgnoreCase) ?? false) ? 1_000_000 : 200_000,
                });
            }
        }

        foreach (var gone in _tails.Keys.Where(k => !liveTails.Contains(k)).ToList()) _tails.Remove(gone);
        foreach (var gone in _helpers.Keys.Where(k => !liveHelpers.Contains(k)).ToList()) _helpers.Remove(gone);
        foreach (var gone in _transcripts.Keys.Where(k => !ids.Contains(k)).ToList()) _transcripts.Remove(gone);
        sessions.Sort((a, b) => a.StartedAt != b.StartedAt ? a.StartedAt.CompareTo(b.StartedAt) : string.CompareOrdinal(a.Id, b.Id));
        return sessions;
    }

    /// One session's state from everything known about it. The end of its log gives the detail
    /// (thinking, a tool, a subagent); the approval hook says a permission prompt is open, which the
    /// log can't; Claude Code's own "busy" or "idle" settles what the log leaves open (a turn stopped
    /// with Esc, a prompt just sent).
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
        if (state == SessionState.ToolExec && subagent) state = SessionState.Subagent;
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
    private string? Transcript(SessionRoot root, SessionEntry entry, DateTimeOffset now)
    {
        if (_transcripts.TryGetValue(entry.SessionId, out var known))
        {
            if (known.Path is not null && File.Exists(known.Path)) return known.Path;
            if (known.Path is null && now - known.Looked < TimeSpan.FromSeconds(6)) return null;
        }
        string? found = null;
        try
        {
            if (Directory.Exists(root.ProjectsFolder))
            {
                var name = entry.SessionId + ".jsonl";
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
        _transcripts[entry.SessionId] = (found, now);
        return found;
    }

    /// The end of a log, read again only when the file changed. Most lines at the end are
    /// bookkeeping, and a tool result can be large: it looks further back while no line tells the turn.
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
        tail ??= _tails[path] = new Tail();
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            SessionTailInfo? info = null;
            for (var size = 256L << 10; ; size *= 8)
            {
                var take = (int)Math.Min(size, stream.Length);
                var buffer = new byte[take];
                stream.Seek(stream.Length - take, SeekOrigin.Begin);
                stream.ReadExactly(buffer);
                info = SessionTail.Read(buffer);
                if (info?.State is not null || take == stream.Length || size >= 16L << 20) break;
            }
            tail.Info = info;
            // The title is repeated through the log but not in every piece: one found stays.
            if (info?.Title is { } title) tail.Title = title;
            // A prompt over 200 thousand tokens means the model's large window, for good.
            if (info is { MaxContextSeen: > 200_000 }) tail.Large = true;
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { return null; }
        (tail.Length, tail.Modified) = (length, modified);
        return (tail, written);
    }

    /// The session's helper logs in "<session id>\subagents": a subagent or a compaction written to
    /// lately is under way, and a turn line newer than a permission prompt means it was answered there.
    private (bool Compacting, bool Subagent, DateTimeOffset? Answered) Helpers(string transcript, string session, DateTimeOffset? asked, DateTimeOffset now, HashSet<string> live)
    {
        var folder = Path.Combine(Path.GetDirectoryName(transcript)!, session, "subagents");
        var compacting = false;
        var subagent = false;
        DateTimeOffset? answered = null;
        try
        {
            if (!Directory.Exists(folder)) return default;
            foreach (var file in new DirectoryInfo(folder).EnumerateFiles("agent-*.jsonl"))
            {
                var written = new DateTimeOffset(file.LastWriteTimeUtc, TimeSpan.Zero);
                if (now - written < HelperFresh)
                {
                    if (file.Name.StartsWith("agent-acompact-", StringComparison.OrdinalIgnoreCase)) compacting = true;
                    else subagent = true;
                }
                if (asked is not { } ask || written < ask) continue;
                live.Add(file.FullName);
                if (HelperPoint(file) is { } point && (answered is null || point.At > answered)) answered = point.At;
            }
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
        return (compacting, subagent, answered);
    }

    private TurnPoint? HelperPoint(FileInfo file)
    {
        var (length, modified) = (file.Length, file.LastWriteTimeUtc.Ticks);
        if (_helpers.TryGetValue(file.FullName, out var was) && was.Length == length && was.Modified == modified) return was.Point;
        TurnPoint? point = null;
        try
        {
            using var stream = new FileStream(file.FullName, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            var take = (int)Math.Min(1L << 20, stream.Length);
            var buffer = new byte[take];
            stream.Seek(stream.Length - take, SeekOrigin.Begin);
            stream.ReadExactly(buffer);
            point = SessionLog.Last(buffer);
        }
        catch (IOException) { return was.Point; }
        catch (UnauthorizedAccessException) { return null; }
        _helpers[file.FullName] = (length, modified, point);
        return point;
    }
}
