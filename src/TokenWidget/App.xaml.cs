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
//   APP_ACCENT=<id> TokenWidget.exe         run with another accent from Theme.All (UI/Theme.cs)
//   APP_GRID=1 TokenWidget.exe              draw the 8 epx grid and the layout probes over the window
public partial class App : Application
{
    public static AppModel Model { get; private set; } = null!;
    public static MainWindow MainWindow { get; private set; } = null!;

    private static TrayIcon? _tray;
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
        Theme.ApplyAccent(Environment.GetEnvironmentVariable("APP_ACCENT") ?? Prefs.Current.Accent);

        var store = new UsageStore(AppPaths.Store);
        SeedData.InsertIfRequested(store);
        var configFolder = ClaudeCredentialsFile.ConfigFolder();
        UsagePoller.Fetcher? fetch = null;
        if (!IsTestRun)
        {
            var client = new UsageClient(new HttpClient { Timeout = TimeSpan.FromSeconds(30) }, ClaudeCodeVersion.Detect);
            fetch = client.FetchAsync;
        }
        var poller = new UsagePoller(() => IsTestRun ? null : ClaudeCredentialsFile.Read(configFolder), fetch, store);
        Model = new AppModel(store, poller);
        MainWindow = new MainWindow(Model);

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

    private static void StartTray()
    {
        _tray = new TrayIcon(Path.Combine(AppContext.BaseDirectory, "Assets", "AppIcon.ico"), "TokenWidget");
        _tray.Open = ShowWindow;
        _tray.Menu = () =>
        [
            (Model.Summary?.TrayLine() ?? "No usage data yet", null, false),
            (Model.StatusLine, null, false),
            ("-", null, false),
            ("Open TokenWidget", ShowWindow, true),
            ("Refresh now", Model.Refresh, !Model.State.IsRefreshing),
            ("Open usage on claude.ai", () => Process.Start(new ProcessStartInfo("https://claude.ai/settings/usage") { UseShellExecute = true }), true),
            ("-", null, false),
            ("Quit TokenWidget", Quit, true),
        ];
        UpdateTray();
        Model.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is nameof(AppModel.State) or nameof(AppModel.Now)) UpdateTray();
        };
    }

    /// "Claude · Session 42% · Week 18%" and, on a second line, when the session resets.
    private static void UpdateTray()
    {
        if (_tray is null) return;
        var summary = Model.Summary;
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

    public static void Quit()
    {
        _quitting = true;
        WidgetServer.Unregister();
        _tray?.Dispose();
        _tray = null;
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
