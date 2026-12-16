using System.Globalization;
using System.Text.Json;

namespace TokenWidget.Core.Activity;

/// What Claude Code is doing on this PC right now, from least to most pressing.
public enum ClaudeCodeState { Idle, Working, YourTurn, NeedsApproval }

/// Where one conversation stands: the model is on it (a prompt or a tool result went in), a tool it
/// asked for is running (or waiting for approval), or the turn is over and Claude Code waits for you.
public enum TurnPhase { Thinking, RunningTool, Done }

public readonly record struct TurnPoint(TurnPhase Phase, DateTimeOffset At);

/// Reads where a conversation stands from the end of its session log. Only the line types, stop
/// reasons and a few markers Claude Code writes are looked at: no text is kept.
public static class SessionLog
{
    private static ReadOnlySpan<byte> AssistantMark => "\"type\":\"assistant\""u8;
    private static ReadOnlySpan<byte> UserMark => "\"type\":\"user\""u8;

    /// The last line in a piece of a log that says where the conversation stands. The first line of the
    /// piece may be cut, and the last one still being written: lines that don't parse are skipped.
    public static TurnPoint? Last(ReadOnlySpan<byte> tail)
    {
        var end = tail.Length;
        while (end > 0)
        {
            var start = tail[..end].LastIndexOf((byte)'\n') + 1;
            if (Point(tail[start..end]) is { } point) return point;
            if (start == 0) break;
            end = start - 1;
        }
        return null;
    }

    /// One line: an answer (its stop reason says whether a tool runs next or the turn ended), or a user
    /// line (a prompt or tool result: the model works on it; "[Request interrupted…": you have the turn).
    public static TurnPoint? Point(ReadOnlySpan<byte> line)
    {
        if (line.IndexOf(AssistantMark) < 0 && line.IndexOf(UserMark) < 0) return null;
        try
        {
            var reader = new Utf8JsonReader(line);
            using var doc = JsonDocument.ParseValue(ref reader);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return null;
            var type = Text(root, "type");
            if (type is not ("assistant" or "user")) return null;
            if (Flag(root, "isSidechain") || Flag(root, "isMeta")) return null;
            if (!DateTimeOffset.TryParse(Text(root, "timestamp"), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var at)) return null;
            if (!root.TryGetProperty("message", out var message) || message.ValueKind != JsonValueKind.Object) return null;

            if (type == "assistant")
            {
                return Text(message, "stop_reason") switch
                {
                    "tool_use" => new TurnPoint(TurnPhase.RunningTool, at),
                    "" => new TurnPoint(TurnPhase.Thinking, at),  // still streaming
                    _ => new TurnPoint(TurnPhase.Done, at),       // end_turn, stop_sequence, max_tokens, refusal
                };
            }

            if (!message.TryGetProperty("content", out var content)) return null;
            string first;
            if (content.ValueKind == JsonValueKind.String) first = content.GetString() ?? "";
            else if (content.ValueKind == JsonValueKind.Array)
            {
                first = "";
                foreach (var block in content.EnumerateArray())
                {
                    if (block.ValueKind != JsonValueKind.Object) continue;
                    if (Text(block, "type") == "text") { first = Text(block, "text"); break; }
                    if (Text(block, "type") == "tool_result") return new TurnPoint(TurnPhase.Thinking, at);
                }
            }
            else return null;
            // Esc, or "No" in a permission prompt: Claude Code stops and waits for you.
            if (first.StartsWith("[Request interrupted", StringComparison.Ordinal)) return new TurnPoint(TurnPhase.Done, at);
            // Slash commands that run locally (/model, /clear) and ! shell lines don't start the model.
            if (first.StartsWith("<command-", StringComparison.Ordinal) || first.StartsWith("<local-command", StringComparison.Ordinal)
                || first.StartsWith("<bash-", StringComparison.Ordinal)) return null;
            return new TurnPoint(TurnPhase.Thinking, at);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static string Text(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";

    private static bool Flag(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.True;
}

/// Watches Claude Code's sessions for Clawd: is a session working, done and waiting for you, or
/// asking for approval? Reads only the end of the logs written lately, and only when they changed,
/// so a check takes a millisecond or two. Not thread safe: one caller at a time.
///
/// The logs can't tell a permission prompt from a long tool run: Claude Code writes nothing until the
/// tool's result. The approval hook (ApprovalHook) drops "<session id>.asking" in a folder the moment
/// a prompt opens; it counts while nothing newer was written to that session's logs.
public sealed class SessionWatch(string projectsFolder, string? askFolder)
{
    /// After a turn ends, Clawd says it is your turn this long.
    public static readonly TimeSpan YourTurnFor = TimeSpan.FromMinutes(10);
    /// A session that wrote nothing this long while working has stopped (closed, or a very long tool).
    public static readonly TimeSpan QuietFor = TimeSpan.FromMinutes(20);
    /// A permission prompt left open this long was most likely closed with its window.
    public static readonly TimeSpan AskFor = TimeSpan.FromMinutes(30);

    private static readonly TimeSpan Recent = AskFor > QuietFor ? AskFor : QuietFor;
    private readonly Dictionary<string, (long Length, long Modified, TurnPoint? Point)> _seen = new(StringComparer.OrdinalIgnoreCase);

    public ClaudeCodeState Check(DateTimeOffset now)
    {
        if (!Directory.Exists(projectsFolder)) return ClaudeCodeState.Idle;
        var asks = Asks(now);
        var state = ClaudeCodeState.Idle;
        var since = (now - Recent).UtcDateTime;
        var live = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            foreach (var folder in Directory.EnumerateDirectories(projectsFolder))
            {
                foreach (var path in Directory.EnumerateFiles(folder, "*.jsonl"))
                {
                    FileInfo info;
                    try
                    {
                        info = new FileInfo(path);
                        if (info.LastWriteTimeUtc < since) continue;
                    }
                    catch (IOException) { continue; }
                    live.Add(path);
                    var session = Path.GetFileNameWithoutExtension(path);
                    var point = PointOf(path, info);
                    if (point is null) continue;
                    var one = StateOf(point.Value, now, () => LastWrite(path, info), asks.TryGetValue(session, out var asked) ? asked : null);
                    if (one > state) state = one;
                }
            }
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
        foreach (var gone in _seen.Keys.Where(k => !live.Contains(k)).ToList()) _seen.Remove(gone);
        return state;
    }

    /// One session's state: its last turn point, when its logs (subagents too) were last written, and
    /// when the approval hook last saw a prompt open in it.
    public static ClaudeCodeState StateOf(TurnPoint point, DateTimeOffset now, Func<DateTimeOffset> lastWrite, DateTimeOffset? asked)
    {
        switch (point.Phase)
        {
            case TurnPhase.Done:
                return now - point.At <= YourTurnFor ? ClaudeCodeState.YourTurn : ClaudeCodeState.Idle;
            case TurnPhase.RunningTool:
                var written = lastWrite();
                if (asked is { } at && at >= written && now - at <= AskFor) return ClaudeCodeState.NeedsApproval;
                return now - written <= QuietFor ? ClaudeCodeState.Working : ClaudeCodeState.Idle;
            default:
                return now - lastWrite() <= QuietFor ? ClaudeCodeState.Working : ClaudeCodeState.Idle;
        }
    }

    private TurnPoint? PointOf(string path, FileInfo info)
    {
        var length = info.Length;
        var modified = info.LastWriteTimeUtc.Ticks;
        if (_seen.TryGetValue(path, out var was) && was.Length == length && was.Modified == modified) return was.Point;
        TurnPoint? point = null;
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            // Most lines at the end are bookkeeping, but a tool result can be large: look further back if needed.
            for (var size = 256L << 10; point is null; size *= 8)
            {
                var take = (int)Math.Min(size, stream.Length);
                var buffer = new byte[take];
                stream.Seek(stream.Length - take, SeekOrigin.Begin);
                stream.ReadExactly(buffer);
                point = SessionLog.Last(buffer);
                if (take == stream.Length || size >= 16L << 20) break;
            }
        }
        catch (IOException) { return was.Point; }
        catch (UnauthorizedAccessException) { return null; }
        _seen[path] = (length, modified, point);
        return point;
    }

    /// The session's log or its subagents' logs (in "<session>\subagents"), whichever was written last.
    private static DateTimeOffset LastWrite(string path, FileInfo info)
    {
        var last = info.LastWriteTimeUtc;
        var sub = Path.Combine(Path.GetDirectoryName(path)!, Path.GetFileNameWithoutExtension(path), "subagents");
        try
        {
            if (Directory.Exists(sub))
                foreach (var file in new DirectoryInfo(sub).EnumerateFiles("*.jsonl"))
                    if (file.LastWriteTimeUtc > last) last = file.LastWriteTimeUtc;
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
        return new DateTimeOffset(last, TimeSpan.Zero);
    }

    /// Prompts the approval hook saw lately, by session id. Markers older than a day are deleted.
    private Dictionary<string, DateTimeOffset> Asks(DateTimeOffset now)
    {
        var asks = new Dictionary<string, DateTimeOffset>(StringComparer.OrdinalIgnoreCase);
        if (askFolder is null || !Directory.Exists(askFolder)) return asks;
        try
        {
            foreach (var file in new DirectoryInfo(askFolder).EnumerateFiles("*" + ApprovalHook.Extension))
            {
                var at = new DateTimeOffset(file.LastWriteTimeUtc, TimeSpan.Zero);
                if (now - at > TimeSpan.FromDays(1)) { try { file.Delete(); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { } continue; }
                asks[Path.GetFileNameWithoutExtension(file.Name)] = at;
            }
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
        return asks;
    }
}
