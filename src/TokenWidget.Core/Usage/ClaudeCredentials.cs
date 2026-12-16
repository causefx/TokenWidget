using System.Text.Json;

namespace TokenWidget.Core.Usage;

/// The Claude Code login, read from the file Claude Code itself writes
/// (on Windows: %USERPROFILE%\.claude\.credentials.json, or CLAUDE_CONFIG_DIR).
/// TokenWidget only ever reads it: it never refreshes, writes or logs the token.
/// When the token expires, opening Claude Code refreshes it and the app picks up the new one.
public sealed record ClaudeCredential(string Token, DateTimeOffset? ExpiresAt, string? SubscriptionType)
{
    public bool IsExpired(DateTimeOffset now) => ExpiresAt is { } e && e <= now;

    /// Never print the token, even by accident in a log or a debugger view.
    public override string ToString() => $"ClaudeCredential(expires {ExpiresAt:u}, plan {SubscriptionType ?? "unknown"})";

    /// Pulls claudeAiOauth.accessToken and its expiry out of the file.
    /// Null when the file isn't JSON, lacks the keys, or the token is empty.
    public static ClaudeCredential? Parse(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.ValueKind != JsonValueKind.Object
                || !doc.RootElement.TryGetProperty("claudeAiOauth", out var oauth) || oauth.ValueKind != JsonValueKind.Object
                || !oauth.TryGetProperty("accessToken", out var token) || token.ValueKind != JsonValueKind.String
                || string.IsNullOrEmpty(token.GetString()))
                return null;
            var plan = oauth.TryGetProperty("subscriptionType", out var s) && s.ValueKind == JsonValueKind.String ? s.GetString() : null;
            return new ClaudeCredential(token.GetString()!, Expiry(oauth), plan);
        }
        catch (JsonException) { return null; }
    }

    /// Claude Code writes expiresAt in milliseconds. A value small enough to be seconds is read as seconds,
    /// so a format change never lands the expiry in 1970.
    private static DateTimeOffset? Expiry(JsonElement oauth)
    {
        if (!oauth.TryGetProperty("expiresAt", out var v)) return null;
        double raw;
        if (v.ValueKind == JsonValueKind.Number && v.TryGetDouble(out var n)) raw = n;
        else if (v.ValueKind == JsonValueKind.String && double.TryParse(v.GetString(), System.Globalization.CultureInfo.InvariantCulture, out var p)) raw = p;
        else return null;
        if (!(raw > 0) || !double.IsFinite(raw)) return null;
        var ms = raw > 1_000_000_000_000 ? raw : raw * 1000;
        return DateTimeOffset.FromUnixTimeMilliseconds((long)ms);
    }
}

public static class ClaudeCredentialsFile
{
    /// The Claude Code config folder: CLAUDE_CONFIG_DIR when set, else %USERPROFILE%\.claude.
    public static string ConfigFolder(Func<string, string?>? env = null)
    {
        env ??= Environment.GetEnvironmentVariable;
        var custom = env("CLAUDE_CONFIG_DIR");
        if (!string.IsNullOrWhiteSpace(custom)) return Environment.ExpandEnvironmentVariables(custom.Trim());
        return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".claude");
    }

    public static string PathIn(string folder) => Path.Combine(folder, ".credentials.json");

    public static ClaudeCredential? Read(string folder)
    {
        try
        {
            // Claude Code may be rewriting the file: share it, and treat a half-written file as "not yet".
            using var stream = new FileStream(PathIn(folder), FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var reader = new StreamReader(stream);
            return ClaudeCredential.Parse(reader.ReadToEnd());
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
    }
}
