using TokenWidget.Core.Activity;
using TokenWidget.Core.Usage;
using TokenWidget.UI;
using Microsoft.UI.Dispatching;

namespace TokenWidget;

/// Keeps AppModel.Sessions current for the agent watchers: every few seconds (Settings > Agent
/// watchers) it reads Claude Code's registry of running sessions in every account's folder and the
/// ends of their logs, off the UI thread. A look costs a millisecond or two while nothing changed.
/// It only runs while the watchers are on. Only local files: nothing is sent anywhere.
///
/// Test runs read the registry seeded next to their store (never the real one) and take every
/// seeded session as running, since its process is made up.
public sealed class AgentWatch(AppModel model, DispatcherQueue ui)
{
    private static readonly T3CodeThreads T3 = new(AppPaths.T3Code, AppPaths.T3Environment);
    private readonly SessionMonitor _monitor = new(App.IsTestRun ? _ => DateTimeOffset.UnixEpoch : Processes.Started, AppPaths.Asking, T3);
    private readonly SemaphoreSlim _poke = new(0, 1);
    private readonly Lock _gate = new();
    /// Sessions hidden from their card's menu, until they end. Never saved.
    private readonly HashSet<string> _hidden = new(StringComparer.OrdinalIgnoreCase);
    private string _last = "";
    private string? _t3Problem;

    /// A session counts as at work for keeping the PC awake until its log has been quiet this long:
    /// long enough for a slow build, short enough that a prompt nobody answers lets the PC sleep.
    public static readonly TimeSpan SilenceLimit = TimeSpan.FromHours(1);

    /// Every account's config folder: its session logs and its registry of running sessions, which
    /// Claude Code keeps next to them. The seeded logs of a test run keep theirs next to the store.
    /// A test run reads only folders in %TEMP%, also when APP_CLAUDE_PROJECTS points it at other logs.
    public static IReadOnlyList<SessionRoot> Roots =>
    [
        .. ActivityService.Folders
            .Where(f => !App.IsTestRun || Path.GetFullPath(f.Folder).StartsWith(Path.GetFullPath(Path.GetTempPath()), StringComparison.OrdinalIgnoreCase))
            .Select(f => new SessionRoot(f.Folder,
                f.Folder == ActivityService.SeedProjectsFolder ? SeedSessionsFolder : Path.Combine(Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(f.Folder)) ?? f.Folder, "sessions"),
                f.Account)),
    ];

    public static string SeedSessionsFolder => AppPaths.Store + ".sessions";

    public void Start()
    {
        _ = Task.Run(async () =>
        {
            while (true)
            {
                try { Check(); }
                catch (Exception e) { AgentLog.Line($"WATCHERS scan failed: {e.Message}"); }
                var seconds = Prefs.Current.WatcherSeconds is 5 or 10 ? Prefs.Current.WatcherSeconds : 2;
                await _poke.WaitAsync(TimeSpan.FromSeconds(seconds));
            }
        });
    }

    /// Look again now: the watchers were turned on or off, or a session was hidden.
    public void Poke()
    {
        try { _poke.Release(); }
        catch (SemaphoreFullException) { }
    }

    /// Takes a session's watcher off the strip until the session ends.
    public void Hide(string id)
    {
        lock (_gate) _hidden.Add(id);
        _last = "";
        Poke();
    }

    /// One look at every account's running sessions. Internal for the self-test.
    internal IReadOnlyList<WatchedSession> Check()
    {
        IReadOnlyList<WatchedSession> sessions = [];
        if (Prefs.Current.Watchers)
        {
            var now = DateTimeOffset.Now;
            IReadOnlyList<WatchedSession> found;
            lock (_gate)
            {
                found = _monitor.Scan(Roots, now);
                // A hidden session is forgotten once it is gone, so its folder's next one shows.
                _hidden.IntersectWith(found.Select(s => s.Id));
                sessions = _hidden.Count == 0 ? found : [.. found.Where(s => !_hidden.Contains(s.Id))];
            }
            // An update of T3 Code can change its database: say so once, and go on without it.
            if (T3.Problem != _t3Problem && (_t3Problem = T3.Problem) is { } problem) AgentLog.Line($"WATCHERS T3 Code's threads could not be read: {problem}");
            if (!App.IsTestRun)
                KeepAwake.Set(Prefs.Current.WatchersKeepAwake && found.Any(s => s.State.IsWorking() && now - s.LastUpdate < SilenceLimit));
        }
        else if (!App.IsTestRun) KeepAwake.Set(false);

        // The same sessions in the same states change nothing on screen.
        var key = string.Join("\n", sessions.Select(s => $"{s.Id}|{s.Pid}|{s.State}|{s.GitBranch}|{s.UserName}|{s.Title}|{s.ProjectPath}|{s.ContextTokens}|{s.ContextMax}|{s.Account}|{string.Join(',', s.Subagents)}"));
        if (key == _last) return sessions;
        if (StatesOf(key) != StatesOf(_last)) AgentLog.Line($"WATCHERS {sessions.Count} session(s): {string.Join(", ", sessions.Select(s => $"{s.ProjectName} {s.State}"))}");
        _last = key;
        ui.TryEnqueue(() => model.Sessions = sessions);
        return sessions;
    }

    /// The part of a key that is worth a log line: which sessions, in which states.
    private static string StatesOf(string key) =>
        string.Join("\n", key.Split('\n').Select(line => string.Join('|', line.Split('|').Take(3))));

    /// The link that opens a session's thread in T3 Code, or the thread of one of its subagents. Null for a
    /// session T3 Code does not run. Any thread.
    internal static string? ThreadLink(WatchedSession session, WatchedSubagent? subagent) => T3.LinkTo(session, subagent);

    /// A card's right-click menu.
    public static List<TrayMenuItem> MenuFor(WatchedSession session, Action jump, Action hide) =>
    [
        new("Jump to session", jump, Enabled: session.Pid > 0 || session.Entrypoint == T3CodeThreads.Entrypoint),
        TrayMenuItem.Separator,
        new("Open folder", () => Open(session.ProjectPath), Enabled: Directory.Exists(session.ProjectPath)),
        new("Copy path", () => Copy(session.ProjectPath)),
        new("Copy session ID", () => Copy(session.Id)),
        .. (session.TranscriptPath is { } log ? new List<TrayMenuItem> { new("Show session log", () => Reveal(log)) } : []),
        TrayMenuItem.Separator,
        new("Hide until it ends", hide),
    ];

    private static void Open(string folder)
    {
        try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(folder) { UseShellExecute = true }); }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException) { AgentLog.Line($"WATCHERS open failed: {e.Message}"); }
    }

    /// File Explorer on the log's folder, the log selected.
    private static void Reveal(string file)
    {
        try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("explorer.exe", $"/select,\"{file}\"")); }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException) { AgentLog.Line($"WATCHERS reveal failed: {e.Message}"); }
    }

    private static void Copy(string text)
    {
        var package = new Windows.ApplicationModel.DataTransfer.DataPackage();
        package.SetText(text);
        Windows.ApplicationModel.DataTransfer.Clipboard.SetContent(package);
        Windows.ApplicationModel.DataTransfer.Clipboard.Flush();
    }

    /// The account color a card shows before its title: only once several accounts run sessions'
    /// folders side by side, so one account's cards stay as they were.
    internal static uint? AccountColor(AppModel model, WatchedSession session)
    {
        if (!model.HasSeveralAccounts) return null;
        var account = model.Accounts.FirstOrDefault(a => a.Account.Id == session.Account) ?? model.Accounts[0];
        return ClawdColors.Of(model, account) ?? ClawdColors.Coral;
    }

    /// The strip's cards for the sessions running now.
    internal static IReadOnlyList<WatcherCard> Cards(AppModel model)
    {
        var colors = model.HasSeveralAccounts ? model.Accounts.ToDictionary(a => a.Account.Id, a => ClawdColors.Of(model, a) ?? ClawdColors.Coral) : null;
        return [.. model.Sessions.Select(s => new WatcherCard(s, AccountColor(model, s), colors))];
    }
}
