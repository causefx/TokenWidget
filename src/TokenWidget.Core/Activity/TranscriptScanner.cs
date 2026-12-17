namespace TokenWidget.Core.Activity;

/// Brings the store up to date with Claude Code's session logs. Each log is read from where the last
/// scan stopped, up to its last complete line, so a scan after the first one reads only what is new.
/// Logs are opened read only and shared, since Claude Code keeps writing them.
public static class TranscriptScanner
{
    /// Claude Code's logs: the "projects" folder in its config folder (%USERPROFILE%\.claude, or CLAUDE_CONFIG_DIR).
    public static string ProjectsFolder(string configFolder) => Path.Combine(configFolder, "projects");

    /// Reads what is new in every log under the folder, for the account whose folder it is (ClaudeAccount.Id).
    /// Returns how many answer lines it read (an answer written twice counts twice here, once in the store).
    public static int Scan(string folder, UsageStore store, CancellationToken cancel = default, string account = "")
    {
        if (!Directory.Exists(folder)) return 0;
        var known = store.TranscriptFiles();
        var saved = 0;
        var options = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true };
        foreach (var path in Directory.EnumerateFiles(folder, "*.jsonl", options))
        {
            cancel.ThrowIfCancellationRequested();
            FileInfo info;
            try { info = new FileInfo(path); } catch (IOException) { continue; }
            var length = info.Length;
            var modified = info.LastWriteTimeUtc.Ticks;
            var offset = 0L;
            if (known.TryGetValue(path, out var was))
            {
                // A log another account read (or one read before accounts) is read again from the start:
                // its answers keep their keys, and take this account.
                if (was.Account != account) offset = 0;
                else if (was.Length == length && was.Modified == modified) continue;
                // A log that shrank was rewritten: read it again from the start. Saved answers keep their keys.
                else offset = length < was.Offset ? 0 : was.Offset;
            }
            try
            {
                var (events, end) = ReadFrom(path, offset);
                store.AddTokenEvents(events, account);
                store.SetTranscriptFile(path, end, length, modified, account);
                saved += events.Count;
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
        return saved;
    }

    /// The answers in a file from an offset, and where its last complete line ends.
    public static (List<TokenEvent> Events, long End) ReadFrom(string path, long offset)
    {
        var events = new List<TokenEvent>();
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1 << 16);
        stream.Seek(offset, SeekOrigin.Begin);
        var buffer = new byte[1 << 20];
        var filled = 0;
        var end = offset;
        while (true)
        {
            if (filled == buffer.Length) Array.Resize(ref buffer, buffer.Length * 2);  // a line longer than the buffer
            var read = stream.Read(buffer, filled, buffer.Length - filled);
            if (read == 0) break;
            filled += read;
            var start = 0;
            while (true)
            {
                var newline = Array.IndexOf(buffer, (byte)'\n', start, filled - start);
                if (newline < 0) break;
                events.AddRange(TranscriptReader.Read(buffer.AsSpan(start, newline - start)));
                end += newline - start + 1;
                start = newline + 1;
            }
            // Keep the unfinished line for the next read.
            Buffer.BlockCopy(buffer, start, buffer, 0, filled - start);
            filled -= start;
        }
        // What is left has no newline yet: Claude Code is still writing it. The next scan reads it.
        return (events, end);
    }
}
