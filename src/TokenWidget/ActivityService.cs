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
    }

    /// APP_CLAUDE_PROJECTS, or the test store's seeded folder, or Claude Code's own projects folder of
    /// every account: Activity is all of Claude Code on this PC, whichever account it signed in with.
    public static IReadOnlyList<string> Folders
    {
        get
        {
            var custom = Environment.GetEnvironmentVariable("APP_CLAUDE_PROJECTS");
            if (!string.IsNullOrWhiteSpace(custom)) return [custom];
            if (AppPaths.IsOverridden) return AppPaths.IsTestStore ? [SeedProjectsFolder] : [];
            return [.. App.Model.Accounts.Select(a => a.Account.ProjectsFolder)];
        }
    }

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
    public async Task ScanAsync()
    {
        await _gate.WaitAsync();
        try
        {
            _ui.TryEnqueue(() => _model.IsScanningActivity = true);
            var report = await Task.Run(() =>
            {
                var started = DateTime.UtcNow;
                var added = 0;
                foreach (var folder in Folders)
                {
                    try { added += TranscriptScanner.Scan(folder, _store); }
                    catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                    {
                        AgentLog.Line($"ACTIVITY scan of {folder} failed: {e.Message}");
                    }
                }
                var now = DateTimeOffset.Now;
                var events = _store.TokenEventsSince(now - UsageStore.ActivityRetention);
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
}
