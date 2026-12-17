using System.ComponentModel;
using System.Diagnostics;
using TokenWidget.Core;
using TokenWidget.Core.Usage;
using TokenWidget.UI;
using TokenWidget.Widgets;
using Microsoft.UI.Xaml;
using Microsoft.Windows.AppLifecycle;

namespace TokenWidget;

// TokenWidget: Claude usage limits in the tray, a window, and the Windows 11 Widgets board.
//   TokenWidget.exe                         the app (a second launch shows the running copy)
//   TokenWidget.exe --login                 start in the tray, no window (the Run key at sign-in)
//   TokenWidget.exe -RegisterProcessAsComServer   started by the Widgets board: tray only, serve the widget
//   APP_STORE=<file> TokenWidget.exe        use another database; must be in %TEMP%. Offline: no API calls
//   APP_SNAPSHOT=<dir> TokenWidget.exe      save a PNG of every page and Settings in light and dark, then quit
//   APP_SNAPSHOT_PAGES=usage,settings        limit the snapshot pages
//   APP_SEED=1 TokenWidget.exe              fill an empty %TEMP% store with a sample usage answer (tools/snap.ps1)
//   APP_SEED=<scenario> ...                 pro (default), ultra, max-models, empty
//   TokenWidget.exe --selftest              run the self-test on a %TEMP% store, exit 0 or 1 (tools/selftest.ps1)
//   APP_ACCENT=<id> TokenWidget.exe         run with another accent from Theme.All (UI/Theme.cs), or a #RRGGBB one
//   APP_COLORS=<id> TokenWidget.exe         run with other usage colors from UsageColors.Presets (UI/UsageColors.cs)
//   APP_GRID=1 TokenWidget.exe              draw the 8 epx grid and the layout probes over the window
//   APP_CLAUDE_PROJECTS=<dir> TokenWidget.exe   read Claude Code session logs from another folder (Activity page)
public partial class App : Application
{
    public static AppModel Model { get; private set; } = null!;
    public static MainWindow MainWindow { get; private set; } = null!;
    public static ActivityService Activity { get; private set; } = null!;

    private static TrayIcon? _tray, _weekTray;
    private static TaskbarLabel? _label;
    private static MascotMood? _labelMood;
    private static FileSystemWatcher? _credentialsWatcher;
    private static bool _quitting;

    public App()
    {
        InitializeComponent();
        UnhandledException += (_, e) => AgentLog.Line($"CRASH {e.Exception}");
    }

    /// Test runs (self-test, snapshots) use a %TEMP% store, make no API calls, and leave no tray icon behind.
    public static bool IsTestRun => AppPaths.IsOverridden;

    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        // The accent must be in the resources before the first control loads.
        // Not in the constructor: Application.Current.Resources throws E_UNEXPECTED there.
        Theme.ApplyAccent(Theme.CurrentId);
        UsageColors.Apply();

        var store = new UsageStore(AppPaths.Store);
        SeedData.InsertIfRequested(store);
        var configFolder = ClaudeCredentialsFile.ConfigFolder();
        UsagePoller.Fetcher? fetch = null;
        if (!IsTestRun)
        {
            var client = new UsageClient(new HttpClient { Timeout = TimeSpan.FromSeconds(30) }, ClaudeCodeVersion.Detect);
            fetch = client.FetchAsync;
        }
        var poller = new UsagePoller(() => IsTestRun ? null : ClaudeCredentialsFile.Read(configFolder), fetch, store)
        {
            Log = AgentLog.Line,
            // Claude Code's own copy of the answer: shown when newer, so the app asks Anthropic less.
            ClaudeCodeCopy = IsTestRun ? null : new ClaudeCodeUsageCache(ClaudeCodeUsageCache.DefaultPath()).Read,
        };
        Model = new AppModel(store, poller);
        MainWindow = new MainWindow(Model);
        // Claude Code's session logs on this PC: local files only. Test runs read the seeded copy.
        Activity = new ActivityService(Model, store, MainWindow.DispatcherQueue);
        Activity.Start();
        // What Claude Code is doing right now, for Clawd: the ends of the logs every two seconds.
        new ClaudeWatch(Model, MainWindow.DispatcherQueue).Start();
        AppUpdates.Start(MainWindow.DispatcherQueue);

        // The widget provider serves the board from the same state. Registered whenever the process
        // has the package identity (tools/register-widget.ps1); otherwise the board never asks.
        if (!IsTestRun)
        {
            var identity = WidgetServer.HasPackageIdentity;
            AgentLog.Line($"START {(WidgetServer.StartedByWidgetsBoard ? "by the Widgets board" : LoginItem.StartedAtLogin ? "at sign-in" : "by the user")}, package identity: {(identity ? "yes" : "no")}");
            if (identity)
            {
                var provider = new UsageWidgetProvider(() => Model.State, Model.Refresh, () => MainWindow.DispatcherQueue.TryEnqueue(ShowWindow));
                if (WidgetServer.Register(provider)) AgentLog.Line($"WIDGET provider registered, {provider.Count} widget(s) on the board");
            }
            Model.PropertyChanged += (_, e) =>
            {
                if (e.PropertyName is nameof(AppModel.State) or nameof(AppModel.Now)) WidgetServer.Provider?.UpdateAll();
            };
            WatchCredentials(configFolder);
            StartTray();
            poller.Start();
        }

        MainWindow.AppWindow.Closing += (_, e) =>
        {
            // Closing keeps TokenWidget in the tray, so the tray and the widget stay current. Quit is in the tray menu.
            if (_quitting || _tray is null) return;
            e.Cancel = true;
            MainWindow.AppWindow.Hide();
        };

        var quiet = LoginItem.StartedAtLogin || WidgetServer.StartedByWidgetsBoard;
        if (!quiet || IsTestRun) MainWindow.Activate();

        // Agent modes run once the window has drawn its first frame.
        MainWindow.DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, async () =>
        {
            await SelfTest.RunIfRequestedAsync(MainWindow, Model);
            await Snapshot.RunIfRequestedAsync(MainWindow, Model);
        });
    }

    private static string AppIconPath => Path.Combine(AppContext.BaseDirectory, "Assets", "AppIcon.ico");

    private static List<(string, Action?, bool)> TrayMenu() =>
    [
        (Model.Summary?.TrayLine() ?? "No usage data yet", null, false),
        (Model.StatusLine, null, false),
        ("-", null, false),
        ("Open TokenWidget", ShowWindow, true),
        ("Refresh now", Model.Refresh, !Model.State.IsRefreshing),
        ("Open usage on claude.ai", () => Process.Start(new ProcessStartInfo("https://claude.ai/settings/usage") { UseShellExecute = true }), true),
        .. (AppUpdates.ReadyVersion is { } version ? new List<(string, Action?, bool)> { ($"Restart to update to {version}", () => AppUpdates.RestartToUpdate(MainWindow.Visible), true) } : []),
        ("-", null, false),
        ("Quit TokenWidget", Quit, true),
    ];

    private static void StartTray()
    {
        _tray = new TrayIcon(AppIconPath, "TokenWidget") { Open = ShowWindow, Menu = TrayMenu };
        // Theme or accent changed in Windows: redraw the numbers in the taskbar's new colors.
        _tray.SettingChanged = () => MainWindow.DispatcherQueue.TryEnqueue(UpdateTaskbar);
        ApplyTaskbarPrefs();
        Model.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is nameof(AppModel.State) or nameof(AppModel.Now)) UpdateTray();
            if (e.PropertyName is nameof(AppModel.State)) UpdateTaskbar();
            // Clawd follows Claude Code: working, your turn, waiting for approval.
            else if (e.PropertyName is nameof(AppModel.ClaudeCode) or nameof(AppModel.Now) && _labelMood is { } shown && MoodOf(Model) != shown) UpdateTaskbar();
        };
    }

    /// Creates or removes the week icon and the taskbar label to match Settings. UI thread.
    public static void ApplyTaskbarPrefs()
    {
        if (_tray is null) return;
        if (Prefs.Current.WeekTrayIcon && _weekTray is null)
            _weekTray = new TrayIcon(AppIconPath, "TokenWidget: week", id: 2) { Open = ShowWindow, Menu = TrayMenu };
        else if (!Prefs.Current.WeekTrayIcon && _weekTray is not null) { _weekTray.Dispose(); _weekTray = null; }

        if (Prefs.Current.TaskbarLabel && _label is null)
        {
            _label = new TaskbarLabel
            {
                Open = () => MainWindow.DispatcherQueue.TryEnqueue(ShowWindow),
                Menu = (x, y) => MainWindow.DispatcherQueue.TryEnqueue(() => _tray?.ShowMenu(x, y)),
            };
        }
        else if (!Prefs.Current.TaskbarLabel && _label is not null) { _label.Dispose(); _label = null; }
        UpdateTray();
        UpdateTaskbar();
    }

    /// New usage colors or levels: the window's rings and bars, the tray icons, the taskbar label,
    /// and the widgets on the board. UI thread.
    public static void ApplyUsageColors()
    {
        UsageColors.Apply();
        MainWindow.ReapplyAccent();
        UpdateTaskbar();
        WidgetServer.Provider?.UpdateAll();
    }

    /// The numbers in the tray icons and on the taskbar label, in the taskbar's colors.
    /// Changes only when the usage, the theme, or the accent does. UI thread.
    public static void UpdateTaskbar()
    {
        if (_tray is null) return;
        var palette = TaskbarPalette.Current();
        var look = LabelLook.Current;
        var size = TrayIcon.IconSize;
        nint Glyph(UsageMetric? m)
        {
            if (m is null) return 0;
            using var art = TaskbarArt.TrayGlyph(m.Percent, m.Fill, UsageColors.Of(m), palette, size);
            return art.ToIcon();
        }
        _tray.SetIcon(Glyph(Model.Summary?.Session));
        _weekTray?.SetIcon(Glyph(Model.Summary?.Weekly));
        // Kept even with the label off, so a clock tick only redraws when Clawd's mood really changes.
        _labelMood = _label is not null && look.Mascot ? MoodOf(Model) : null;
        _label?.Show(new TaskbarLabel.Content(TaskbarArt.Items(Model.Summary, look), palette, look, _labelMood));
    }

    /// Clawd's mood from what the app knows now: whether it can tell the usage at all, the fullest
    /// limit, the worst severity with the levels in Settings, and what Claude Code is doing (ClaudeWatch).
    public static MascotMood MoodOf(AppModel model)
    {
        var state = model.State;
        var summary = model.Summary;
        var lost = state.Error is UsageErrorKind.NoCredentials or UsageErrorKind.TokenExpired
            || state.Error is not null and not UsageErrorKind.RateLimited && (summary is null || state.IsStale(model.Now, model.Poller.Interval));
        var main = summary?.Main ?? [];
        var worst = main.Select(UsageColors.Of).DefaultIfEmpty(Severity.Normal).Max();
        var fullest = main.Select(m => m.Fill).DefaultIfEmpty(0).Max();
        return MascotRules.Mood(lost, fullest, worst, model.ClaudeCode);
    }

    /// "Claude · Session 42% · Week 18%" and, on a second line, when the session resets.
    private static void UpdateTray()
    {
        if (_tray is null) return;
        var summary = Model.Summary;
        if (_weekTray is not null)
        {
            var week = summary?.Weekly;
            var weekReset = week?.ShortReset(Model.Now);
            _weekTray.SetTip(week is null ? "TokenWidget: no weekly usage yet" : $"Claude: week {week.Percent}%{(string.IsNullOrEmpty(weekReset) ? "" : $"\nResets in {weekReset}")}");
        }
        var lines = new List<string> { summary is null ? "TokenWidget: no usage yet" : $"Claude: {summary.TrayLine()}" };
        if (summary?.Main.FirstOrDefault() is { } first && first.ShortReset(Model.Now) is { Length: > 0 } reset)
            lines.Add($"{first.Title} resets in {reset}");
        if (Model.State.Error is not null) lines.Add(Model.State.Error switch
        {
            UsageErrorKind.TokenExpired => "Sign-in expired: open Claude Code",
            UsageErrorKind.NoCredentials => "Not signed in to Claude Code",
            UsageErrorKind.RateLimited => "Paused by Anthropic",
            _ => "Couldn't update",
        });
        _tray.SetTip(string.Join("\n", lines));
    }

    /// Claude Code rewrites .credentials.json when it refreshes the token: try again at once.
    private static void WatchCredentials(string folder)
    {
        if (!Directory.Exists(folder)) return;
        _credentialsWatcher = new FileSystemWatcher(folder, ".credentials.json")
        {
            NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.FileName | NotifyFilters.Size,
            EnableRaisingEvents = true,
        };
        void OnChange(object s, FileSystemEventArgs e)
        {
            if (Model.State.Error is UsageErrorKind.TokenExpired or UsageErrorKind.NoCredentials) Model.Refresh();
        }
        _credentialsWatcher.Changed += OnChange;
        _credentialsWatcher.Created += OnChange;
        _credentialsWatcher.Renamed += (s, e) => OnChange(s, e);
    }

    public static void ShowWindow()
    {
        MainWindow.AppWindow.Show();
        MainWindow.Activate();
        Win32.ForceForeground(MainWindow.Handle());
    }

    /// Starts again with a fresh process: the widget's package identity only arrives at launch.
    public static void Restart()
    {
        ReleaseShell();
        Microsoft.Windows.AppLifecycle.AppInstance.Restart("");
    }

    /// The tray icons, the taskbar label, and the widget provider: gone before the process is.
    private static void ReleaseShell()
    {
        WidgetServer.Unregister();
        _label?.Dispose();
        _label = null;
        _weekTray?.Dispose();
        _weekTray = null;
        _tray?.Dispose();
        _tray = null;
    }

    public static void Quit()
    {
        _quitting = true;
        ReleaseShell();
        _credentialsWatcher?.Dispose();
        Model.Poller.Dispose();
        Current.Exit();
    }

    /// A second launch handed over to this copy. Runs on a background thread.
    public static void OnActivatedAgain(AppActivationArguments e)
    {
        var commandLine = e.Data is Windows.ApplicationModel.Activation.ILaunchActivatedEventArgs launch ? launch.Arguments : "";
        // The board started a copy for its COM server: COM only talks to that copy, so this one quits
        // and the new copy takes over (Program.Main waits for this exit).
        if (commandLine.Contains("-RegisterProcessAsComServer", StringComparison.OrdinalIgnoreCase))
        {
            AgentLog.Line("HANDOVER quitting so the Widgets board's copy can serve the widget");
            MainWindow?.DispatcherQueue.TryEnqueue(Quit);
            return;
        }
        // The Run key: stay in the tray.
        if (commandLine.Contains("--login")) return;
        MainWindow?.DispatcherQueue.TryEnqueue(ShowWindow);
    }
}

/// The User-Agent says which Claude Code is installed, as Claude Code itself does.
public static class ClaudeCodeVersion
{
    public static string Detect()
    {
        try
        {
            using var p = Process.Start(new ProcessStartInfo("cmd.exe", "/c claude --version")
            {
                RedirectStandardOutput = true,
                UseShellExecute = false,
                CreateNoWindow = true,
            });
            if (p is null) return "0.0.0";
            var output = p.StandardOutput.ReadToEnd();
            if (!p.WaitForExit(5000)) { p.Kill(); return "0.0.0"; }
            var version = output.Trim().Split(' ')[0];
            return System.Text.RegularExpressions.Regex.IsMatch(version, @"^\d+\.\d+\.\d+") ? version : "0.0.0";
        }
        catch (Exception e) when (e is Win32Exception or InvalidOperationException) { return "0.0.0"; }
    }
}
