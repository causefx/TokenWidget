using System.Text.Json;
using TokenWidget.Core.Activity;

namespace TokenWidget;

/// Adds or removes the approval hook in Claude Code's settings.json (ApprovalHook), from
/// Settings > Taskbar: in every account's folder, since Claude Code started with CLAUDE_CONFIG_DIR
/// reads that folder's settings. Only this hook's own entry changes; each file is saved whole or not
/// at all, with the previous copy kept next to it. Test runs change their own copy in %TEMP%.
public static class ApprovalHookSetup
{
    /// On when any account's settings have it.
    public static bool IsOn => AppPaths.ClaudeSettings.Any(IsIn);

    private static bool IsIn(string path)
    {
        try { return File.Exists(path) && ApprovalHook.IsIn(File.ReadAllText(path)); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
    }

    /// Null when done, or why it couldn't for one of the files (those files are left as they were).
    public static string? Set(bool on)
    {
        var files = AppPaths.ClaudeSettings;
        if (files.Count == 0) return "Not available in this test run.";
        string? error = null;
        foreach (var path in files) error ??= SetIn(path, on);
        return error;
    }

    private static string? SetIn(string path, bool on)
    {
        try
        {
            var text = File.Exists(path) ? File.ReadAllText(path) : null;
            if (text is null && !on) return null;
            var next = on ? ApprovalHook.Add(text, AppPaths.Asking, ApprovalHook.PowerShell) : ApprovalHook.Remove(text!);
            if (next == text) return null;
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            if (text is not null) File.Copy(path, path + ".tokenwidget-backup", overwrite: true);
            var temp = path + ".tokenwidget-new";
            File.WriteAllText(temp, next);
            File.Move(temp, path, overwrite: true);
            AgentLog.Line($"HOOK approval {(on ? "added to" : "removed from")} {path}");
            return null;
        }
        catch (JsonException)
        {
            return $"Claude Code's {path} isn't valid JSON, so TokenWidget left it alone.";
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return $"Couldn't change Claude Code's settings: {e.Message}";
        }
    }
}
