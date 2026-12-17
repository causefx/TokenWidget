using System.Text.Json;

namespace TokenWidget.Core.Usage;

/// Claude Code's own copy of the usage answer. Claude Code asks the same endpoint with the same token
/// and keeps the answer in its global config file (.claude.json → cachedUsageUtilization: fetchedAtMs,
/// accountUuid, and utilization, the API's JSON as sent). The endpoint allows only a few requests per
/// token, shared by everything that uses the sign-in, so reading this copy costs Anthropic nothing and
/// leaves the budget to Claude Code. Read only, shared, and only the usage part: the file also holds
/// the account's email and settings, which are never read out or kept.
public sealed class ClaudeCodeUsageCache(string path)
{
    public string Path { get; } = path;

    private (DateTime Written, long Length) _seen;
    private UsageSample? _last;

    /// Where Claude Code keeps it: <config folder>\.config.json on older installs, else .claude.json in
    /// CLAUDE_CONFIG_DIR when set, else in the home folder (next to the .claude folder, not inside it).
    public static string DefaultPath(Func<string, string?>? env = null)
    {
        env ??= Environment.GetEnvironmentVariable;
        var legacy = System.IO.Path.Combine(ClaudeCredentialsFile.ConfigFolder(env), ".config.json");
        if (File.Exists(legacy)) return legacy;
        var custom = env("CLAUDE_CONFIG_DIR");
        var folder = !string.IsNullOrWhiteSpace(custom)
            ? Environment.ExpandEnvironmentVariables(custom.Trim())
            : Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        return System.IO.Path.Combine(folder, ".claude.json");
    }

    /// The copy, or null when there is none, it is for another account, or the file is being written.
    /// Parses only when the file changed since the last call.
    public UsageSample? Read()
    {
        try
        {
            var info = new FileInfo(Path);
            if (!info.Exists) return _last = null;
            var stamp = (info.LastWriteTimeUtc, info.Length);
            if (stamp == _seen) return _last;
            using var stream = new FileStream(Path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            var sample = Parse(stream);
            _seen = stamp;
            return _last = sample;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException) { return _last; }
    }

    /// The usage part of Claude Code's config, checked: signed in, same account, and an answer
    /// UsageParser can read. A half-written file throws JsonException (the caller keeps the last copy).
    public static UsageSample? Parse(Stream json)
    {
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        if (root.ValueKind != JsonValueKind.Object
            || !root.TryGetProperty("cachedUsageUtilization", out var cache) || cache.ValueKind != JsonValueKind.Object
            || !cache.TryGetProperty("fetchedAtMs", out var ms) || !ms.TryGetInt64(out var fetchedMs) || fetchedMs <= 0 || fetchedMs > DateTimeOffset.MaxValue.ToUnixTimeMilliseconds()
            || !cache.TryGetProperty("utilization", out var usage) || usage.ValueKind != JsonValueKind.Object)
            return null;

        // Signed out, or the copy belongs to an account signed in before this one.
        var account = root.TryGetProperty("oauthAccount", out var a) && a.ValueKind == JsonValueKind.Object
            && a.TryGetProperty("accountUuid", out var id) && id.ValueKind == JsonValueKind.String ? id.GetString() : null;
        var cachedFor = cache.TryGetProperty("accountUuid", out var c) && c.ValueKind == JsonValueKind.String ? c.GetString() : null;
        if (account is null || cachedFor is not null && cachedFor != account) return null;

        // Only an answer with a session or weekly limit the app can show.
        var text = usage.GetRawText();
        if (UsageSummary.From(UsageParser.Parse(text)).Main.Count == 0) return null;
        return new UsageSample(DateTimeOffset.FromUnixTimeMilliseconds(fetchedMs), text);
    }
}
