using System.Globalization;
using System.Text.Json;

namespace TokenWidget.Core.Activity;

/// Reads Claude Code's session logs (%USERPROFILE%\.claude\projects\**\*.jsonl), one JSON object a line.
/// Only assistant lines with a "usage" object count. From those it keeps the time, session, folder,
/// model and token counts: never message text, never anything else. The logs are read only.
public static class TranscriptReader
{
    private static ReadOnlySpan<byte> UsageMark => "\"usage\""u8;
    private static ReadOnlySpan<byte> AssistantMark => "\"assistant\""u8;

    /// The answers on one log line: none, the answer, and any advisor calls it made.
    public static List<TokenEvent> Read(ReadOnlySpan<byte> line)
    {
        var events = new List<TokenEvent>();
        // Most lines are prompts, tool results and file snapshots: skip them before parsing.
        if (line.IndexOf(UsageMark) < 0 || line.IndexOf(AssistantMark) < 0) return events;
        try
        {
            var reader = new Utf8JsonReader(line);
            using var doc = JsonDocument.ParseValue(ref reader);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object || Text(root, "type") != "assistant") return events;
            if (!root.TryGetProperty("message", out var message) || message.ValueKind != JsonValueKind.Object) return events;
            if (!message.TryGetProperty("usage", out var usage) || usage.ValueKind != JsonValueKind.Object) return events;
            var model = Text(message, "model");
            if (string.IsNullOrEmpty(model) || model.StartsWith('<')) return events;  // "<synthetic>": no model ran
            if (!DateTimeOffset.TryParse(Text(root, "timestamp"), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var at)) return events;

            var id = Text(message, "id");
            var request = Text(root, "requestId");
            var key = id.Length > 0 || request.Length > 0 ? $"{id}|{request}" : Text(root, "uuid");
            if (key.Length == 0) return events;
            var session = Text(root, "sessionId");
            var project = Text(root, "cwd");

            events.Add(FromUsage(key, at, session, project, model, usage));
            // The advisor's calls ride inside the answer's "iterations" and are billed on top of it.
            if (usage.TryGetProperty("iterations", out var iterations) && iterations.ValueKind == JsonValueKind.Array)
            {
                var n = 0;
                foreach (var it in iterations.EnumerateArray())
                {
                    if (it.ValueKind == JsonValueKind.Object && Text(it, "type") == "advisor_message")
                    {
                        var advisor = Text(it, "model");
                        events.Add(FromUsage($"{key}|advisor|{n}", at, session, project, advisor.Length > 0 ? advisor : model, it));
                    }
                    n++;
                }
            }
        }
        catch (JsonException)
        {
            // A line Claude Code is still writing, or one we don't understand: skip it.
        }
        return events;
    }

    private static TokenEvent FromUsage(string key, DateTimeOffset at, string session, string project, string model, JsonElement usage)
    {
        var write = Number(usage, "cache_creation_input_tokens");
        long write5m, write1h;
        if (usage.TryGetProperty("cache_creation", out var split) && split.ValueKind == JsonValueKind.Object)
        {
            write5m = Number(split, "ephemeral_5m_input_tokens");
            write1h = Number(split, "ephemeral_1h_input_tokens");
            // Older lines give only the total: Claude Code writes the 1-hour cache, and its own costs agree.
            if (write5m + write1h == 0) write1h = write;
        }
        else
        {
            write5m = 0;
            write1h = write;
        }
        var searches = usage.TryGetProperty("server_tool_use", out var tools) && tools.ValueKind == JsonValueKind.Object
            ? (int)Number(tools, "web_search_requests") : 0;
        return new TokenEvent(key, at, session, project, model,
            Number(usage, "input_tokens"), Number(usage, "output_tokens"), Number(usage, "cache_read_input_tokens"), write5m, write1h, searches);
    }

    private static string Text(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";

    private static long Number(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt64(out var n) ? n : 0;
}
