using System.Globalization;
using TokenWidget.Core;
using TokenWidget.Core.Activity;
using TokenWidget.Core.Usage;
using Microsoft.UI.Dispatching;

namespace TokenWidget;

/// Keeps AppModel.Activity current: reads what is new in Claude Code's session logs every two
/// minutes (a few milliseconds when nothing changed), then rebuilds the report off the UI thread.
/// Only local files: no network. Test runs read the seeded folder next to their store, never the real logs.
public sealed class ActivityService
{
    public static readonly TimeSpan Every = TimeSpan.FromMinutes(2);

    private readonly AppModel _model;
    private readonly UsageStore _store;
    private readonly DispatcherQueue _ui;
    private readonly SemaphoreSlim _gate = new(1, 1);

    public ActivityService(AppModel model, UsageStore store, DispatcherQueue ui)
    {
        _model = model;
        _store = store;
        _ui = ui;
        // Another account picked: its activity at once, from the store, without reading the logs again.
        model.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is nameof(AppModel.Selected)) _ = RebuildAsync();
        };
    }

    /// Every account's projects folder with its account (ClaudeAccount.Id), so each answer is kept as
    /// that account's. APP_CLAUDE_PROJECTS is the default account's; a test run reads its seeded folder
    /// for the default account and only folders in %TEMP% for the others, never the real logs.
    public static IReadOnlyList<(string Folder, string Account)> Folders
    {
        get
        {
            var accounts = App.Model.Accounts.Where(a => !a.Account.IsDefault).Select(a => (a.Account.ProjectsFolder, a.Account.Id));
            var custom = Environment.GetEnvironmentVariable("APP_CLAUDE_PROJECTS");
            if (!string.IsNullOrWhiteSpace(custom)) return [(custom, ClaudeAccount.DefaultId)];
            if (AppPaths.IsOverridden)
            {
                if (!AppPaths.IsTestStore) return [];
                var temp = Path.GetFullPath(Path.GetTempPath());
                return [(SeedProjectsFolder, ClaudeAccount.DefaultId), .. accounts.Where(a => Path.GetFullPath(a.ProjectsFolder).StartsWith(temp, StringComparison.OrdinalIgnoreCase))];
            }
            return [(App.Model.Accounts[0].Account.ProjectsFolder, ClaudeAccount.DefaultId), .. accounts];
        }
    }

    /// Whose answers Activity shows: the account picked (AppModel.Selected), or every account when
    /// "All accounts" is picked on the Activity page. With one account, that one.
    public static IReadOnlyList<string> ShownAccounts(AppModel model) =>
        model.HasSeveralAccounts && Prefs.Current.ActivityAllAccounts
            ? [.. model.Accounts.Select(a => a.Account.Id)]
            : [model.Selected.Account.Id];

    /// Activity shows every account ("All accounts" on a page with several).
    public static bool ShowsAll(AppModel model) => model.HasSeveralAccounts && Prefs.Current.ActivityAllAccounts;

    /// Builds the report again from the store, for the accounts shown now. No log is read.
    public Task RebuildAsync() => ScanAsync(scan: false);

    /// Where APP_SEED writes sample session logs for a test store.
    public static string SeedProjectsFolder => AppPaths.Store + ".projects";

    public void Start()
    {
        _ = Task.Run(async () =>
        {
            while (true)
            {
                try { await ScanAsync(); }
                catch (Exception e) { AgentLog.Line($"ACTIVITY failed: {e}"); }
                await Task.Delay(Every);
            }
        });
    }

    /// Reads new log lines and rebuilds the report. A scan already running is awaited, not doubled.
    public async Task ScanAsync(bool scan = true)
    {
        await _gate.WaitAsync();
        try
        {
            // Read on the UI thread, where the accounts and the pick change.
            var (folders, shown) = await OnUi(() => (scan ? Folders : [], ShownAccounts(_model)));
            if (scan) _ui.TryEnqueue(() => _model.IsScanningActivity = true);
            var report = await Task.Run(() =>
            {
                var started = DateTime.UtcNow;
                var added = 0;
                foreach (var (folder, account) in folders)
                {
                    try { added += TranscriptScanner.Scan(folder, _store, account: account); }
                    catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                    {
                        AgentLog.Line($"ACTIVITY scan of {folder} failed: {e.Message}");
                    }
                }
                var now = DateTimeOffset.Now;
                var events = _store.TokenEventsSince(now - UsageStore.ActivityRetention, shown);
                var built = ActivityReport.Build(events, now, TimeZoneInfo.Local, CultureInfo.CurrentCulture.DateTimeFormat.FirstDayOfWeek);
                if (added > 0) AgentLog.Line($"ACTIVITY read {added} answer lines, {events.Count} answers kept, {(DateTime.UtcNow - started).TotalMilliseconds:0} ms");
                return built;
            });
            var done = new TaskCompletionSource();
            _ui.TryEnqueue(() =>
            {
                _model.Activity = report;
                _model.IsScanningActivity = false;
                done.SetResult();
            });
            await done.Task;
        }
        finally
        {
            _gate.Release();
        }
    }

    private Task<T> OnUi<T>(Func<T> read)
    {
        var done = new TaskCompletionSource<T>();
        if (!_ui.TryEnqueue(() => done.SetResult(read()))) done.SetResult(read());
        return done.Task;
    }
}
