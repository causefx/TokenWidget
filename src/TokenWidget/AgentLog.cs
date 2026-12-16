namespace TokenWidget;

/// Output for agents: self-test results, snapshot paths, refusals, widget and crash lines.
/// A WinUI app has no dependable stdout: a redirected handle often stays empty, and a pipe
/// can keep the reader waiting after the app quits. So every line also goes to the file
/// in APP_LOG, flushed at once, and the tools in tools/ print that file.
/// A normal run (no APP_LOG, not a test store) writes %LOCALAPPDATA%\TokenWidget\agent.log instead,
/// so a blank widget or a crash at sign-in leaves a trace. Never log the token.
public static class AgentLog
{
    private static readonly string? Path = Resolve();
    private static readonly Lock Gate = new();

    private static string? Resolve()
    {
        var explicitPath = Environment.GetEnvironmentVariable("APP_LOG");
        if (!string.IsNullOrEmpty(explicitPath)) return explicitPath;
        if (AppPaths.IsOverridden) return null;
        try
        {
            var path = System.IO.Path.Combine(AppPaths.Folder, "agent.log");
            // Keep it small: start over past 1 MB.
            if (File.Exists(path) && new FileInfo(path).Length > 1_000_000) File.Delete(path);
            return path;
        }
        catch (IOException) { return null; }
    }

    public static void Line(string text)
    {
        Console.WriteLine(text);
        if (string.IsNullOrEmpty(Path)) return;
        var stamped = Environment.GetEnvironmentVariable("APP_LOG") is { Length: > 0 } ? text : $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} [{Environment.ProcessId}] {text}";
        lock (Gate)
        {
            try { File.AppendAllText(Path, stamped + Environment.NewLine); }
            catch (IOException) { }
        }
    }

    /// Quits with an exit code, after the last line is on disk.
    public static void Exit(int code)
    {
        Console.Out.Flush();
        Environment.Exit(code);
    }
}
