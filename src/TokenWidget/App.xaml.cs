using System.ComponentModel;
using System.Diagnostics;
using TokenWidget.Core;
using TokenWidget.Core.Activity;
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
//   APP_SEED=<scenario> ...                 pro (default), ultra, max-models, accounts, empty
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

    public static AgentWatch Agents { get; private set; } = null!;

    private static TrayIcon? _tray, _weekTray;
    private static TaskbarLabel? _label;
    private static WatcherOverlay? _watchers;
    /// What the label shows now (LabelGroup.Key of each account), so a clock tick or another account's
    /// numbers redraw it only when something on it really changes.
    private static string _labelKey = "";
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
        UsagePoller.Fetcher? fetch = null;
        if (!IsTestRun)
        {
            var client = new UsageClient(new HttpClient { Timeout = TimeSpan.FromSeconds(30) }, ClaudeCodeVersion.Detect);
            fetch = client.FetchAsync;
        }
        // One poller per Claude Code account (config folder): each token has its own request budget.
        UsagePoller MakePoller(ClaudeAccount account) =>
            new(() => IsTestRun ? null : ClaudeCredentialsFile.Read(account.Folder), fetch, store, account: account.Id)
            {
                Log = AgentLog.Line,
                // Claude Code's own copy of the answer, the fallback when a request fails.
                ClaudeCodeCopy = IsTestRun ? null : new ClaudeCodeUsageCache(account.UsageCopyPath()).Read,
            };
        // Test runs never look for other accounts in the real home folder.
        Model = new AppModel(store, AppModel.LoadAccounts(discover: !IsTestRun), Prefs.Current.SelectedAccount, MakePoller);
        MainWindow = new MainWindow(Model);
        // Claude Code's session logs on this PC: local files only. Test runs read the seeded copy.
        Activity = new ActivityService(Model, store, MainWindow.DispatcherQueue);
        Activity.Start();
        // What Claude Code is doing right now, for Clawd: the ends of the logs every two seconds.
        new ClaudeWatch(Model, MainWindow.DispatcherQueue).Start();
        // The running sessions, for the agent watchers: Claude Code's registry and the ends of their logs.
        Agents = new AgentWatch(Model, MainWindow.DispatcherQueue);
        Agents.Start();
        AppUpdates.Start(MainWindow.DispatcherQueue);

        // The widget provider serves the board from the same state. Registered whenever the process
        // has the package identity (tools/register-widget.ps1); otherwise the board never asks.
        if (!IsTestRun)
        {
            var identity = WidgetServer.HasPackageIdentity;
            AgentLog.Line($"START {(WidgetServer.StartedByWidgetsBoard ? "by the Widgets board" : LoginItem.StartedAtLogin ? "at sign-in" : "by the user")}, package identity: {(identity ? "yes" : "no")}");
            if (identity)
            {
                var provider = new UsageWidgetProvider(() => Model.State, () => Model.HasSeveralAccounts ? Model.Selected.Account : null, Model.Refresh, () => MainWindow.DispatcherQueue.TryEnqueue(ShowWindow));
                if (WidgetServer.Register(provider)) AgentLog.Line($"WIDGET provider registered, {provider.Count} widget(s) on the board");
            }
            Model.PropertyChanged += (_, e) =>
            {
                if (e.PropertyName is nameof(AppModel.State) or nameof(AppModel.Now) or nameof(AppModel.Selected)) WidgetServer.Provider?.UpdateAll();
            };
            StartTray();
            ApplyWatcherPrefs();
            Model.PropertyChanged += (_, e) =>
            {
                if (e.PropertyName is nameof(AppModel.Sessions) or nameof(AppModel.Accounts)) UpdateWatchers();
            };
            Model.Start();
            // The approval hook, once on, goes into every account's settings, a newly found one too.
            if (ApprovalHookSetup.IsOn) ApprovalHookSetup.Set(true);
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

    /// The tray's right-click menu. With several accounts, a line per account with its numbers, the one
    /// shown checked: picking another shows it in the tray, on the taskbar, in the window and the widget.
    public static List<TrayMenuItem> TrayMenu() =>
    [
        .. Model.HasSeveralAccounts
            ? Model.Accounts.Select(a => new TrayMenuItem(AccountLine(a), () => Model.Select(a.Account.Id), Checked: ReferenceEquals(a, Model.Selected)))
            : [new TrayMenuItem(Model.Summary?.TrayLine() ?? "No usage data yet", Enabled: false)],
        new(Model.StatusLine, Enabled: false),
        TrayMenuItem.Separator,
        new("Open TokenWidget", ShowWindow),
        new("Refresh now", Model.Refresh, !Model.State.IsRefreshing),
        new("Open usage on claude.ai", () => Process.Start(new ProcessStartInfo("https://claude.ai/settings/usage") { UseShellExecute = true })),
        .. (AppUpdates.ReadyVersion is { } version ? new List<TrayMenuItem> { new($"Restart to update to {version}", () => AppUpdates.RestartToUpdate(MainWindow.Visible)) } : []),
        TrayMenuItem.Separator,
        new("Quit TokenWidget", Quit),
    ];

    /// "Work: Session 42% · Week 18%", and what is wrong with its sign-in, if anything ("· sign-in expired").
    public static string AccountLine(AccountUsage account)
    {
        var state = account.State;
        var numbers = state.Summary is { Main.Count: > 0 } s ? s.TrayLine() : null;
        var problem = state.SignInProblem;
        return $"{account.Name}: {string.Join(" · ", new[] { numbers ?? (problem is null ? "no usage yet" : null), problem }.Where(p => p is not null))}";
    }

    private static void StartTray()
    {
        _tray = new TrayIcon(AppIconPath, "TokenWidget") { Open = ShowWindow, Menu = TrayMenu };
        // Theme or accent changed in Windows: redraw the numbers in the taskbar's new colors.
        _tray.SettingChanged = () => MainWindow.DispatcherQueue.TryEnqueue(UpdateTaskbar);
        ApplyTaskbarPrefs();
        Model.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is nameof(AppModel.State) or nameof(AppModel.Now) or nameof(AppModel.Selected)) UpdateTray();
            if (e.PropertyName is nameof(AppModel.State)) UpdateTaskbar();
            // Clawd follows Claude Code (working, your turn, waiting for approval), and with several
            // accounts on the label the others' numbers, moods and colors move it too.
            else if (e.PropertyName is nameof(AppModel.ClaudeCode) or nameof(AppModel.ClaudeCodeByAccount) or nameof(AppModel.Now) or nameof(AppModel.Accounts)
                && _labelKey.Length > 0 && KeyOf(LabelGroups(LabelLook.Current, LabelMode())) != _labelKey) UpdateTaskbar();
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
                // A click on an account's numbers opens the window on that account.
                Open = account => MainWindow.DispatcherQueue.TryEnqueue(() =>
                {
                    if (account is not null && Model.HasSeveralAccounts) Model.Select(account);
                    ShowWindow();
                }),
                Menu = (x, y) => MainWindow.DispatcherQueue.TryEnqueue(() => _tray?.ShowMenu(x, y)),
            };
        }
        else if (!Prefs.Current.TaskbarLabel && _label is not null) { _label.Dispose(); _label = null; }
        UpdateTray();
        UpdateTaskbar();
    }

    /// Creates or removes the agent watchers' strip to match Settings, and has the sessions looked at
    /// again. UI thread. Test runs never put the strip on screen.
    public static void ApplyWatcherPrefs()
    {
        Agents.Poke();
        if (IsTestRun) return;
        if (Prefs.Current.Watchers && _watchers is null)
        {
            _watchers = new WatcherOverlay
            {
                // Off the overlay's thread: finding the session's window lists every process.
                Jump = (session, subagent) => Task.Run(() => SessionJump.Go(session, subagent)),
                Moved = offset => MainWindow.DispatcherQueue.TryEnqueue(() =>
                {
                    Prefs.Current.WatcherOffset = offset;
                    Prefs.Current.Save();
                    UpdateWatchers();
                }),
                Menu = (session, x, y) => MainWindow.DispatcherQueue.TryEnqueue(() =>
                {
                    var picked = false;
                    try { picked = _tray?.ShowMenu(x, y, AgentWatch.MenuFor(session, () => Task.Run(() => SessionJump.Go(session)), () => Agents.Hide(session.Id))) == true; }
                    finally { _watchers?.MenuClosed(picked); }
                }),
            };
        }
        else if (!Prefs.Current.Watchers && _watchers is not null) { _watchers.Dispose(); _watchers = null; }
        UpdateWatchers();
    }

    /// The running sessions on the strip, in the look from Settings. UI thread.
    public static void UpdateWatchers() =>
        _watchers?.Show(new WatcherOverlay.Content(AgentWatch.Cards(Model), WatcherLook.Current, Prefs.Current.WatcherOffset));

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
        if (_label is null) { _labelKey = ""; return; }
        var mode = LabelMode();
        var groups = LabelGroups(look, mode);
        _labelKey = KeyOf(groups);
        _label.Show(new TaskbarLabel.Content(groups, palette, look, mode, TimeSpan.FromSeconds(Prefs.Current.LabelTurnSeconds)));
    }

    private static string KeyOf(IReadOnlyList<LabelGroup> groups) => string.Join("\n", groups.Select(g => g.Key));

    /// Which accounts the label shows (Settings > Taskbar): with one account always that one.
    internal static LabelAccounts LabelMode() => !Model.HasSeveralAccounts ? LabelAccounts.Shown : Prefs.Current.LabelAccounts switch
    {
        "side" => LabelAccounts.Side,
        "turns" => LabelAccounts.Turns,
        // "A Clawd for each account", the switch this choice replaced.
        null when Prefs.Current.LabelMascotEach => LabelAccounts.Side,
        _ => LabelAccounts.Shown,
    };

    /// The label's accounts, in order, each with its numbers and its Clawd (mood and color) or, without
    /// Clawd, a dot in its color when there are several. The shown account alone; two side by side
    /// (AppModel.SideAccounts); every account taking turns.
    internal static IReadOnlyList<LabelGroup> LabelGroups(LabelLook look, LabelAccounts mode)
    {
        IReadOnlyList<AccountUsage> accounts = mode switch
        {
            LabelAccounts.Side => Model.SideAccounts(),
            LabelAccounts.Turns => Model.Accounts,
            _ => [Model.Selected],
        };
        var several = accounts.Count > 1;
        var now = Model.Now;
        return [.. accounts.Select(a => new LabelGroup(
            TaskbarArt.Items(a.State.Summary, look),
            // One Clawd shows Claude Code at work on any account (as before accounts); one per account, his own.
            look.Mascot ? new ClawdShown(several ? MoodOf(Model, a, Model.ClaudeCodeOf(a)) : MoodOf(Model), ClawdColors.Of(Model, a)) : null,
            !look.Mascot && several ? ClawdColors.Of(Model, a) ?? ClawdColors.Coral : null,
            a.Account.Id,
            // Taking turns, the account Clawd rings for holds the label, and one left alone an hour sits out.
            Asking: several && look.Mascot && Model.ClaudeCodeOf(a) == ClaudeCodeState.NeedsApproval,
            Resting: several && LabelTurns.Resting(now, Model.ClaudeCodeLastWrite?.GetValueOrDefault(a.Account.Id) is { } at && at != default ? at : null, a.LastRose)))];
    }

    /// Clawd's mood from what the app knows now: whether it can tell the usage at all, the fullest
    /// limit, the worst severity with the levels in Settings, and what Claude Code is doing (ClaudeWatch).
    public static MascotMood MoodOf(AppModel model) => MoodOf(model, model.Selected, model.ClaudeCode);

    /// One account's Clawd: its numbers, with what Claude Code is doing (claude).
    public static MascotMood MoodOf(AppModel model, AccountUsage account, ClaudeCodeState claude)
    {
        var state = account.State;
        var summary = state.Summary;
        var lost = state.Error is UsageErrorKind.NoCredentials or UsageErrorKind.TokenExpired
            || state.Error is not null and not UsageErrorKind.RateLimited && (summary is null || state.IsStale(model.Now, account.Poller.Interval));
        var main = summary?.Main ?? [];
        var worst = main.Select(UsageColors.Of).DefaultIfEmpty(Severity.Normal).Max();
        var fullest = main.Select(m => m.Fill).DefaultIfEmpty(0).Max();
        return MascotRules.Mood(lost, fullest, worst, claude);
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
            var weekWho = Model.HasSeveralAccounts ? Model.Selected.Name : "Claude";
            _weekTray.SetTip(week is null ? "TokenWidget: no weekly usage yet" : $"{weekWho}: week {week.Percent}%{(string.IsNullOrEmpty(weekReset) ? "" : $"\nResets in {weekReset}")}");
        }
        // With several accounts the tip names the one shown.
        var who = Model.HasSeveralAccounts ? Model.Selected.Name : "Claude";
        var lines = new List<string> { summary is null ? $"TokenWidget: no usage yet{(Model.HasSeveralAccounts ? $" for {who}" : "")}" : $"{who}: {summary.TrayLine()}" };
        if (summary?.Main.FirstOrDefault() is { } first && first.ShortReset(Model.Now) is { Length: > 0 } reset)
            lines.Add($"{first.Title} resets in {reset}");
        if (Model.State.Error is not null) lines.Add(Model.State.Error switch
        {
            UsageErrorKind.TokenExpired => Model.Selected.Account.IsDefault ? "Sign-in expired: open Claude Code" : "Sign-in expired: open its Claude Code (CLAUDE_CONFIG_DIR)",
            UsageErrorKind.NoCredentials => Model.Selected.Account.IsDefault ? "Not signed in to Claude Code" : "Not signed in: run Claude Code with CLAUDE_CONFIG_DIR, then /login",
            UsageErrorKind.RateLimited => "Paused by Anthropic",
            _ => "Couldn't update",
        });
        _tray.SetTip(string.Join("\n", lines));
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
        KeepAwake.Set(false);
        _watchers?.Dispose();
        _watchers = null;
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
        Model.Dispose();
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
