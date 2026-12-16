using Microsoft.UI.Dispatching;
using TokenWidget.UI;
using Velopack;
using Velopack.Sources;

namespace TokenWidget;

/// Updates from GitHub Releases through Velopack. The installed app checks a minute after it starts
/// and then every six hours, downloads a new version in the background, and asks before restarting:
/// Settings > Updates and the tray menu show "Restart to update". A copy run from a build folder
/// (build.ps1, a test run) has nothing to update and says so.
///   APP_UPDATE_SOURCE=<folder> checks a folder of `vpk pack` output instead of GitHub (testing),
///   at once; APP_UPDATE_APPLY=1 then restarts into the new version without asking.
public static class AppUpdates
{
    public const string RepoUrl = "https://github.com/causefx/TokenWidget";

    private static UpdateManager? _manager;
    private static UpdateInfo? _ready;
    private static DispatcherQueue? _ui;
    private static DispatcherQueueTimer? _timer;
    private static bool _busy;

    /// Settings and the tray redraw when this fires. UI thread.
    public static event Action? Changed;

    public static string Status { get; private set; } = "";

    /// The version waiting for a restart, or null.
    public static string? ReadyVersion => _ready?.TargetFullRelease.Version.ToString();

    public static bool IsInstalled => _manager?.IsInstalled == true;

    public static bool IsBusy => _busy;

    public static string CurrentVersion =>
        _manager is { IsInstalled: true, CurrentVersion: { } v } ? v.ToString()
        : System.Reflection.Assembly.GetExecutingAssembly().GetName().Version?.ToString(3) ?? "?";

    private static string? LocalSource => Environment.GetEnvironmentVariable("APP_UPDATE_SOURCE");

    public static void Start(DispatcherQueue ui)
    {
        _ui = ui;
        // Test runs stay offline unless a test points them at a local folder of releases.
        if (App.IsTestRun && string.IsNullOrEmpty(LocalSource)) { Status = "Updates are off in test runs."; return; }
        try
        {
            // APP_UPDATE_SOURCE=github checks the real releases from a test run, to test the GitHub feed.
            IUpdateSource source = string.IsNullOrEmpty(LocalSource) || LocalSource == "github"
                ? new GithubSource(RepoUrl, accessToken: null, prerelease: false)
                : new SimpleFileSource(new DirectoryInfo(LocalSource));
            _manager = new UpdateManager(source);
        }
        catch (Exception e)
        {
            Status = "Updates are not available.";
            AgentLog.Line($"UPDATE setup failed: {e.Message}");
            return;
        }
        if (!_manager.IsInstalled)
        {
            Status = "This copy was not installed from Setup.exe, so it does not update itself.";
            return;
        }
        Status = "Up to date.";
        _timer = ui.CreateTimer();
        _timer.Interval = TimeSpan.FromMinutes(1);
        _timer.Tick += (_, _) =>
        {
            _timer.Interval = TimeSpan.FromHours(6);
            _ = CheckAsync();
        };
        _timer.Start();
        if (!string.IsNullOrEmpty(LocalSource)) _ = CheckAsync();
    }

    /// Looks for a new version and downloads it. Quiet: failures only change the status line.
    public static async Task CheckAsync()
    {
        if (_manager is not { IsInstalled: true } manager || _busy || _ready is not null) return;
        _busy = true;
        Set("Checking for updates…");
        try
        {
            var update = await manager.CheckForUpdatesAsync();
            if (update is null)
            {
                Set($"Up to date. Checked {DateTime.Now:t}.");
                AgentLog.Line($"UPDATE checked: {CurrentVersion} is the newest");
                return;
            }
            var version = update.TargetFullRelease.Version;
            Set($"Downloading version {version}…");
            await manager.DownloadUpdatesAsync(update, p => Set($"Downloading version {version}… {p}%"));
            _ready = update;
            Set($"Version {version} is ready. Restart TokenWidget to finish updating.");
            AgentLog.Line($"UPDATE {version} downloaded");
            // The update test (APP_UPDATE_SOURCE with APP_UPDATE_APPLY=1) restarts by itself.
            if (Environment.GetEnvironmentVariable("APP_UPDATE_APPLY") == "1") RestartToUpdate(showWindow: false);
        }
        catch (Exception e)
        {
            Set("Couldn't check for updates. TokenWidget tries again later.");
            AgentLog.Line($"UPDATE failed: {e.Message}");
        }
        finally
        {
            _busy = false;
            Raise();
        }
    }

    /// Hands the downloaded version to Velopack's updater, which waits for this process to exit,
    /// swaps the files, and starts TokenWidget again (in the tray if the window was closed).
    public static void RestartToUpdate(bool showWindow)
    {
        if (_manager is null || _ready is null) return;
        AgentLog.Line($"UPDATE restarting to {ReadyVersion}");
        _manager.WaitExitThenApplyUpdates(_ready.TargetFullRelease, silent: false, restart: true, restartArgs: showWindow ? [] : ["--login"]);
        App.Quit();
    }

    /// Uninstall: nothing of TokenWidget stays behind in Windows. The data folder (usage history,
    /// settings) is not in the install folder and stays, like any app's documents.
    public static void BeforeUninstall()
    {
        if (AppPaths.IsOverridden) return;   // a test install leaves the real sign-in item and widget alone
        try { LoginItem.Set(false); } catch (Exception) { }
        try { Widgets.WidgetSetup.Unregister(); } catch (Exception) { }
        try { if (ApprovalHookSetup.IsOn) ApprovalHookSetup.Set(false); } catch (Exception) { }
    }

    private static void Set(string status)
    {
        Status = status;
        Raise();
    }

    private static void Raise()
    {
        if (_ui is null) return;
        if (_ui.HasThreadAccess) Changed?.Invoke();
        else _ui.TryEnqueue(() => Changed?.Invoke());
    }
}
