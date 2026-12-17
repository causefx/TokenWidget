using System.Globalization;
using System.Text;

namespace TokenWidget.Core.Usage;

/// One Claude Code sign-in: a Claude Code config folder (%USERPROFILE%\.claude, or the folder a
/// CLAUDE_CONFIG_DIR points at, such as %USERPROFILE%\.claude_work). Each folder holds its own token,
/// so each account has its own request budget, its own pause, and its own copy of the answer.
/// Id "" is the default account (the folder Claude Code uses without CLAUDE_CONFIG_DIR, or with the one
/// set for this app), so the answers and the pause saved before accounts existed stay its own.
public sealed record ClaudeAccount(string Id, string Folder, string Name)
{
    public const string DefaultId = "";

    public bool IsDefault => Id == DefaultId;

    /// Where Claude Code keeps its copy of the usage answer for this folder (ClaudeCodeUsageCache).
    public string UsageCopyPath(Func<string, string?>? env = null) =>
        IsDefault ? ClaudeCodeUsageCache.DefaultPath(env) : ClaudeAccounts.UsageCopyPathIn(Folder);

    /// The session logs (TranscriptScanner) and the user settings (the approval hook) of this folder.
    public string ProjectsFolder => Path.Combine(Folder, "projects");
    public string SettingsPath => Path.Combine(Folder, "settings.json");

    public override string ToString() => $"{(IsDefault ? "default" : Id)} ({Folder})";
}

public static class ClaudeAccounts
{
    /// Claude Code with CLAUDE_CONFIG_DIR keeps .claude.json inside that folder; the home folder's
    /// .claude is the exception, whose .claude.json sits next to it in the home folder. Older installs
    /// kept .config.json in the folder.
    public static string UsageCopyPathIn(string folder, string? home = null)
    {
        var legacy = Path.Combine(folder, ".config.json");
        if (File.Exists(legacy)) return legacy;
        home ??= Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        return Same(folder, Path.Combine(home, ".claude")) ? Path.Combine(home, ".claude.json") : Path.Combine(folder, ".claude.json");
    }

    /// Claude Code folders in the home folder that hold a sign-in: .claude, .claude_work, .claude-client...
    /// Found at launch, so a second account works without setup. Never reads the files, only sees them.
    public static List<string> Discover(string home)
    {
        try
        {
            return [.. Directory.EnumerateDirectories(home, ".claude*")
                .Where(d => IsAccountName(Path.GetFileName(d)) && File.Exists(ClaudeCredentialsFile.PathIn(d)))
                .Order(StringComparer.OrdinalIgnoreCase)];
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return []; }
    }

    /// ".claude", or ".claude" then a separator and a name. Not ".claude.json" or ".claude-backup.zip".
    private static bool IsAccountName(string name) =>
        name.Equals(".claude", StringComparison.OrdinalIgnoreCase)
        || name.Length > 8 && name.StartsWith(".claude", StringComparison.OrdinalIgnoreCase) && name[7] is '_' or '-' && name.IndexOf('.', 1) < 0;

    /// A name for a new account from its folder: .claude is "Personal", .claude_work is "Work",
    /// .claude-big-client is "Big client". People rename it in Settings > Accounts.
    public static string NameFor(string folder)
    {
        var word = Word(folder);
        if (word.Length == 0) return "Personal";
        var spaced = word.Replace('_', ' ').Replace('-', ' ').Trim();
        return char.ToUpper(spaced[0], CultureInfo.InvariantCulture) + spaced[1..];
    }

    /// A short id from the folder name, unique among the ones taken: .claude_work is "work".
    public static string NewId(string folder, IEnumerable<string> taken)
    {
        var used = new HashSet<string>(taken, StringComparer.OrdinalIgnoreCase);
        var slug = new StringBuilder();
        foreach (var c in Word(folder).ToLowerInvariant()) slug.Append(char.IsAsciiLetterOrDigit(c) ? c : '-');
        var id = slug.ToString().Trim('-');
        if (id.Length == 0) id = "account";
        var candidate = id;
        for (var n = 2; used.Contains(candidate); n++) candidate = $"{id}-{n}";
        return candidate;
    }

    /// The part after ".claude" ("work" for .claude_work), or the folder's own name for any other folder.
    private static string Word(string folder)
    {
        var name = Path.GetFileName(Path.TrimEndingDirectorySeparator(folder));
        if (name.StartsWith(".claude", StringComparison.OrdinalIgnoreCase)) name = name[7..];
        return name.Trim('.', '_', '-', ' ');
    }

    public static bool Same(string a, string b)
    {
        try { return string.Equals(Path.TrimEndingDirectorySeparator(Path.GetFullPath(a)), Path.TrimEndingDirectorySeparator(Path.GetFullPath(b)), StringComparison.OrdinalIgnoreCase); }
        catch (Exception e) when (e is ArgumentException or NotSupportedException or PathTooLongException) { return false; }
    }
}
