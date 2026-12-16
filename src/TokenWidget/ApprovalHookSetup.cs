using System.Text.Json;
using TokenWidget.Core.Activity;

namespace TokenWidget;

/// Adds or removes the approval hook in Claude Code's settings.json (ApprovalHook), from
/// Settings > Taskbar. Only this hook's own entry changes; the file is saved whole or not at all,
/// with the previous copy kept next to it. Test runs change their own copy in %TEMP%.
public static class ApprovalHookSetup
{
    public static bool IsOn
    {
        get
        {
            try { return AppPaths.ClaudeSettings is { } path && File.Exists(path) && ApprovalHook.IsIn(File.ReadAllText(path)); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
        }
    }

    /// Null when done, or why it couldn't (the file is left as it was).
    public static string? Set(bool on)
    {
        if (AppPaths.ClaudeSettings is not { } path) return "Not available in this test run.";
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
            return "Claude Code's settings.json isn't valid JSON, so TokenWidget left it alone.";
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return $"Couldn't change Claude Code's settings: {e.Message}";
        }
    }
}
