using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace TokenWidget.Core.Activity;

/// The Claude Code hook that tells TokenWidget a permission prompt opened: Claude Code's logs say
/// nothing until the tool's result, so a prompt and a long tool run look the same there.
///
/// It is a PermissionRequest hook in Claude Code's user settings (settings.json in its config folder).
/// It runs Windows PowerShell directly (no shell), in the background so it never slows the prompt,
/// and writes an empty "<session id>.asking" file into TokenWidget's folder: no tool, no command,
/// nothing else from the request is kept. SessionWatch reads those files.
///
/// Adding and removing touch only this hook's own entry; the rest of the settings stays as it was.
public static class ApprovalHook
{
    public const string Extension = ".asking";

    /// Marks the hook as TokenWidget's, so it can be found and removed again.
    private const string Mark = "# TokenWidget approval hook";

    /// The PowerShell the hook runs: reads the request from stdin and touches the session's file.
    public static string Script(string askFolder) =>
        "$j = [Console]::In.ReadToEnd() | ConvertFrom-Json; " +
        "if (\"$($j.session_id)\" -match '^[A-Za-z0-9_-]+$') { " +
        $"$d = '{askFolder.Replace("'", "''")}'; " +
        "[IO.Directory]::CreateDirectory($d) | Out-Null; " +
        $"[IO.File]::WriteAllText([IO.Path]::Combine($d, $j.session_id + '{Extension}'), '') }} " +
        Mark;

    public static string PowerShell =>
        Path.Combine(Environment.SystemDirectory, "WindowsPowerShell", "v1.0", "powershell.exe");

    /// The hook's entry in settings.json.
    public static JsonObject Entry(string askFolder, string powerShell) => new()
    {
        ["type"] = "command",
        ["command"] = powerShell,
        ["args"] = new JsonArray("-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass", "-Command", Script(askFolder)),
        ["async"] = true,
        ["timeout"] = 15,
    };

    private static readonly JsonDocumentOptions Read = new() { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip };

    /// Whether the settings have the hook. Settings that don't parse have none.
    public static bool IsIn(string? settings)
    {
        if (string.IsNullOrWhiteSpace(settings)) return false;
        try
        {
            return JsonNode.Parse(settings, documentOptions: Read) is JsonObject root && Ours(root).Any();
        }
        catch (JsonException) { return false; }
    }

    /// The settings with the hook added (once). Null settings are a new file. Throws JsonException when
    /// the settings don't parse: then nothing is written, the user's file stays as it is.
    public static string Add(string? settings, string askFolder, string powerShell)
    {
        var root = Parse(settings);
        if (!Ours(root).Any())
        {
            if (root["hooks"] is not JsonObject hooks) root["hooks"] = hooks = new JsonObject();
            if (hooks["PermissionRequest"] is not JsonArray groups) hooks["PermissionRequest"] = groups = new JsonArray();
            groups.Add((JsonNode)new JsonObject { ["hooks"] = new JsonArray(Entry(askFolder, powerShell)) });
        }
        return Write(root);
    }

    /// The settings without the hook. Groups and sections it leaves empty go too.
    public static string Remove(string settings)
    {
        var root = Parse(settings);
        foreach (var (group, entry) in Ours(root).ToList())
        {
            ((JsonArray)group["hooks"]!).Remove(entry);
            if (group["hooks"] is JsonArray { Count: 0 } && group.Parent is JsonArray groups) groups.Remove(group);
        }
        if (root["hooks"] is JsonObject hooks)
        {
            if (hooks["PermissionRequest"] is JsonArray { Count: 0 }) hooks.Remove("PermissionRequest");
            if (hooks.Count == 0) root.Remove("hooks");
        }
        return Write(root);
    }

    private static JsonObject Parse(string? settings)
    {
        if (string.IsNullOrWhiteSpace(settings)) return new JsonObject();
        return JsonNode.Parse(settings, documentOptions: Read) as JsonObject
            ?? throw new JsonException("Claude Code's settings are not a JSON object.");
    }

    private static IEnumerable<(JsonObject Group, JsonObject Entry)> Ours(JsonObject root)
    {
        if (root["hooks"] is not JsonObject hooks || hooks["PermissionRequest"] is not JsonArray groups) yield break;
        foreach (var group in groups.OfType<JsonObject>())
        {
            if (group["hooks"] is not JsonArray entries) continue;
            foreach (var entry in entries.OfType<JsonObject>())
                if (entry["args"] is JsonArray args && args.Any(a => a is JsonValue v && v.TryGetValue<string>(out var s) && s.Contains(Mark, StringComparison.Ordinal)))
                    yield return (group, entry);
        }
    }

    private static string Write(JsonObject root)
    {
        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream, new JsonWriterOptions { Indented = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping }))
            root.WriteTo(writer);
        return Encoding.UTF8.GetString(stream.ToArray()) + Environment.NewLine;
    }
}
