using TokenWidget.Core;
using TokenWidget.Core.Usage;
using CommunityToolkit.Mvvm.ComponentModel;
using Microsoft.UI.Dispatching;

namespace TokenWidget;

/// The navigation pages. Snapshot mode walks through every case, then Settings.
public enum SidebarPage { Usage, Activity }

public static class SidebarPages
{
    public static string Id(this SidebarPage page) => page.ToString().ToLowerInvariant();

    public static string Title(this SidebarPage page) => page switch
    {
        SidebarPage.Usage => "Usage",
        SidebarPage.Activity => "Activity",
        _ => page.ToString(),
    };

    /// Segoe Fluent Icons glyphs, written as code points so they stay readable in source.
    public static string Glyph(this SidebarPage page) => char.ConvertFromUtf32(page switch
    {
        SidebarPage.Usage => 0xEC4A,     // Speedometer
        SidebarPage.Activity => 0xE9D2,  // AreaChart
        _ => 0xE8A5,                     // Document
    });

    public static SidebarPage? FromId(string id) =>
        Enum.GetValues<SidebarPage>().Cast<SidebarPage?>().FirstOrDefault(p => p!.Value.Id() == id);
}

/// One Claude Code account and the poller that asks for it. Each sign-in token has its own budget,
/// so each account has its own poller, pause, and credentials watcher.
public sealed class AccountUsage(ClaudeAccount account, UsagePoller poller)
{
    public ClaudeAccount Account { get; internal set; } = account;
    public UsagePoller Poller { get; } = poller;
    public UsageState State => Poller.State;
    public string Name => Account.Name;
    internal FileSystemWatcher? Watcher { get; set; }

    /// The last time its numbers rose (any surface: Claude Code, claude.ai, other tools on the sign-in),
    /// from the stored answers at launch, then from each new one. Null: not lately.
    public DateTimeOffset? LastRose { get; internal set; }
    private IReadOnlyList<(string Id, int Percent)>? _numbers;

    /// Takes in a new answer's numbers (stored ones first, in time order).
    internal void Saw(DateTimeOffset at, UsageSummary? summary)
    {
        if (summary is null || summary.Main.Count == 0) return;
        IReadOnlyList<(string Id, int Percent)> numbers = [.. summary.Main.Select(m => (m.Id, m.Percent))];
        if (_numbers is { } before && LabelTurns.LastRose([(at.AddTicks(-1), before), (at, numbers)]) is { } rose) LastRose = rose;
        _numbers = numbers;
    }
}

/// App-wide state that pages, the tray, the widget and the self-test share.
/// The pollers raise changes on a worker thread; this model moves them to the UI thread.
/// State, Poller and Summary are the selected account's, so every screen shows one account at a time.
public partial class AppModel : ObservableObject
{
    private readonly DispatcherQueue _ui;
    private readonly DispatcherQueueTimer _clock;
    private readonly Func<ClaudeAccount, UsagePoller> _makePoller;
    private bool _live;

    /// makePoller builds an account's poller (offline in test runs); the pollers start with Start().
    public AppModel(UsageStore store, IReadOnlyList<ClaudeAccount> accounts, string selected, Func<ClaudeAccount, UsagePoller> makePoller)
    {
        Store = store;
        _makePoller = makePoller;
        _ui = DispatcherQueue.GetForCurrentThread();
        Accounts = [.. accounts.Select(Open)];
        Selected = Accounts.FirstOrDefault(a => a.Account.Id == selected) ?? Accounts[0];
        State = Selected.State;
        Page = SidebarPages.FromId(Prefs.Current.LastPage) ?? SidebarPage.Usage;

        // Countdowns and "updated 3 min ago" move on their own between fetches.
        _clock = _ui.CreateTimer();
        _clock.Interval = TimeSpan.FromSeconds(30);
        _clock.Tick += (_, _) => Now = DateTimeOffset.Now;
        _clock.Start();
    }

    private AccountUsage Open(ClaudeAccount account)
    {
        var poller = _makePoller(account);
        poller.Interval = TimeSpan.FromMinutes(Prefs.Current.RefreshMinutes);
        var entry = new AccountUsage(account, poller);
        // When its numbers last rose, from the answers of the last hours: for an account resting on the label.
        try
        {
            foreach (var sample in Store.Since(DateTimeOffset.Now - LabelTurns.RestAfter * 3, account.Id))
                entry.Saw(sample.FetchedAt, UsageSummary.From(UsageParser.Parse(sample.Json)));
        }
        catch (Exception e) when (e is not OutOfMemoryException) { AgentLog.Line($"ACCOUNT history unread for {account.Name}: {e.Message}"); }
        entry.Saw(poller.State.FetchedAt ?? DateTimeOffset.Now, poller.State.Summary);
        poller.Changed += state => _ui.TryEnqueue(() =>
        {
            if (!Accounts.Contains(entry)) return;
            entry.Saw(state.FetchedAt ?? DateTimeOffset.Now, state.Summary);
            if (ReferenceEquals(entry, Selected)) State = state;
            OnPropertyChanged(nameof(Accounts));
        });
        return entry;
    }

    /// Starts asking Anthropic for every account, and watches each sign-in. Not in test runs.
    public void Start()
    {
        _live = true;
        foreach (var account in Accounts) StartAccount(account);
    }

    private static void StartAccount(AccountUsage account)
    {
        account.Watcher = WatchCredentials(account);
        account.Poller.Start();
    }

    /// Claude Code rewrites .credentials.json when it refreshes the token: try again at once.
    private static FileSystemWatcher? WatchCredentials(AccountUsage account)
    {
        if (!Directory.Exists(account.Account.Folder)) return null;
        var watcher = new FileSystemWatcher(account.Account.Folder, ".credentials.json")
        {
            NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.FileName | NotifyFilters.Size,
            EnableRaisingEvents = true,
        };
        void OnChange(object s, FileSystemEventArgs e)
        {
            if (account.State.Error is UsageErrorKind.TokenExpired or UsageErrorKind.NoCredentials) account.Poller.Poke();
        }
        watcher.Changed += OnChange;
        watcher.Created += OnChange;
        watcher.Renamed += (s, e) => OnChange(s, e);
        return watcher;
    }

    /// Every Claude Code account, the default one first. Replaced whole, so other threads read a stable list.
    /// PropertyChanged(Accounts) also fires when any account's numbers move, or one is renamed or picked.
    public IReadOnlyList<AccountUsage> Accounts { get; private set; }

    /// The account the window, the tray, the taskbar label and the widget show.
    public AccountUsage Selected { get; private set; }

    public bool HasSeveralAccounts => Accounts.Count > 1;

    public void Select(string id)
    {
        if (Accounts.FirstOrDefault(a => a.Account.Id == id) is not { } account || ReferenceEquals(account, Selected)) return;
        Selected = account;
        State = account.State;
        Prefs.Current.SelectedAccount = id;
        Prefs.Current.Save();
        OnPropertyChanged(nameof(Selected));
        OnPropertyChanged(nameof(Accounts));
    }

    /// Adds a Claude Code folder as an account and starts asking for it. Null when it is already one.
    public AccountUsage? AddAccount(string folder, string? name = null)
    {
        if (Accounts.Any(a => ClaudeAccounts.Same(a.Account.Folder, folder))) return null;
        var account = new ClaudeAccount(ClaudeAccounts.NewId(folder, Accounts.Select(a => a.Account.Id)), folder, name ?? ClaudeAccounts.NameFor(folder));
        var entry = Open(account);
        Accounts = [.. Accounts, entry];
        if (Prefs.Current.RemovedAccountFolders is { } removed) removed.RemoveAll(f => ClaudeAccounts.Same(f, folder));
        if (_live) StartAccount(entry);
        AgentLog.Line($"ACCOUNT added {account}");
        SaveAccounts();
        return entry;
    }

    /// Stops asking for an account. Its saved answers stay, and it is not added back at launch.
    public void RemoveAccount(string id)
    {
        if (Accounts.FirstOrDefault(a => a.Account.Id == id) is not { Account.IsDefault: false } account) return;
        Accounts = [.. Accounts.Where(a => !ReferenceEquals(a, account))];
        account.Watcher?.Dispose();
        account.Poller.Dispose();
        (Prefs.Current.RemovedAccountFolders ??= []).Add(account.Account.Folder);
        AgentLog.Line($"ACCOUNT removed {account.Account}");
        if (ReferenceEquals(account, Selected)) Select(Accounts[0].Account.Id);
        SaveAccounts();
    }

    public void RenameAccount(string id, string name)
    {
        name = name.Trim();
        if (name.Length == 0 || Accounts.FirstOrDefault(a => a.Account.Id == id) is not { } account || account.Name == name) return;
        account.Account = account.Account with { Name = name };
        SaveAccounts();
    }

    private void SaveAccounts()
    {
        var colors = (Prefs.Current.Accounts ?? []).Where(p => p.MascotColor is not null).ToDictionary(p => p.Id, p => p.MascotColor);
        Prefs.Current.Accounts = [.. Accounts.Select(a => new AccountPrefs
        {
            Id = a.Account.Id, Name = a.Name, Folder = a.Account.IsDefault ? null : a.Account.Folder,
            MascotColor = colors.GetValueOrDefault(a.Account.Id),
        })];
        Prefs.Current.Save();
        OnPropertyChanged(nameof(Accounts));
    }

    /// Clawd's color for an account ("#RRGGBB"), or null for its default.
    public void SetMascotColor(string id, string? hex)
    {
        if (Accounts.All(a => a.Account.Id != id)) return;
        SaveAccounts();
        var entry = Prefs.Current.Accounts!.First(p => p.Id == id);
        if (entry.MascotColor == hex) return;
        entry.MascotColor = hex;
        Prefs.Current.Save();
        OnPropertyChanged(nameof(Accounts));
    }

    /// The two accounts the taskbar label shows side by side: the first two, in their order (so they
    /// keep their places when another is shown), always with the shown one.
    public IReadOnlyList<AccountUsage> SideAccounts()
    {
        var two = Accounts.Take(2).ToList();
        if (two.Count == 2 && !two.Contains(Selected)) two[1] = Selected;
        return two;
    }

    /// The accounts at launch: the default folder (CLAUDE_CONFIG_DIR or %USERPROFILE%\.claude), the ones
    /// in settings.json, then, when discover is on, any other signed-in .claude* folder in the home folder.
    public static List<ClaudeAccount> LoadAccounts(bool discover)
    {
        var defaultFolder = ClaudeCredentialsFile.ConfigFolder();
        var saved = Prefs.Current.Accounts ?? [];
        var list = new List<ClaudeAccount>
        {
            new(ClaudeAccount.DefaultId, defaultFolder, saved.FirstOrDefault(p => p.Id == ClaudeAccount.DefaultId)?.Name is { Length: > 0 } n ? n : ClaudeAccounts.NameFor(defaultFolder)),
        };
        bool Known(string folder) => list.Any(a => ClaudeAccounts.Same(a.Folder, folder));
        foreach (var p in saved)
        {
            if (p.Id == ClaudeAccount.DefaultId || p.Folder is not { Length: > 0 } folder || Known(folder) || list.Any(a => a.Id == p.Id)) continue;
            list.Add(new(p.Id, folder, p.Name is { Length: > 0 } ? p.Name : ClaudeAccounts.NameFor(folder)));
        }
        if (discover)
        {
            var removed = Prefs.Current.RemovedAccountFolders ?? [];
            var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            foreach (var folder in ClaudeAccounts.Discover(home))
            {
                if (Known(folder) || removed.Any(r => ClaudeAccounts.Same(r, folder))) continue;
                list.Add(new(ClaudeAccounts.NewId(folder, list.Select(a => a.Id)), folder, ClaudeAccounts.NameFor(folder)));
                AgentLog.Line($"ACCOUNT found {list[^1]}");
            }
            if (list.Count > 1 && list.Count != saved.Count)
            {
                Prefs.Current.Accounts = [.. list.Select(a => new AccountPrefs { Id = a.Id, Name = a.Name, Folder = a.IsDefault ? null : a.Folder })];
                Prefs.Current.Save();
            }
        }
        return list;
    }

    public UsageStore Store { get; }

    /// The selected account's poller.
    public UsagePoller Poller => Selected.Poller;

    [ObservableProperty]
    public partial UsageState State { get; set; }

    [ObservableProperty]
    public partial DateTimeOffset Now { get; set; } = DateTimeOffset.Now;

    [ObservableProperty]
    public partial SidebarPage Page { get; set; }

    /// Claude Code's activity on this PC, from its session logs (ActivityService). Null until the first scan.
    [ObservableProperty]
    public partial Core.Activity.ActivityReport? Activity { get; set; }

    [ObservableProperty]
    public partial bool IsScanningActivity { get; set; }

    /// What Claude Code is doing right now (working, your turn, waiting for approval), for Clawd. ClaudeWatch keeps it.
    [ObservableProperty]
    public partial Core.Activity.ClaudeCodeState ClaudeCode { get; set; }

    /// ClaudeCode for each account's own sessions, by account id, for a Clawd per account.
    [ObservableProperty]
    public partial IReadOnlyDictionary<string, Core.Activity.ClaudeCodeState>? ClaudeCodeByAccount { get; set; }

    /// The Claude Code sessions running on this PC, oldest first, for the agent watchers (AgentWatch).
    [ObservableProperty]
    public partial IReadOnlyList<Core.Activity.WatchedSession> Sessions { get; set; } = [];

    /// When Claude Code last wrote to each account's session logs, by account id (ClaudeWatch).
    public IReadOnlyDictionary<string, DateTimeOffset>? ClaudeCodeLastWrite { get; set; }

    public Core.Activity.ClaudeCodeState ClaudeCodeOf(AccountUsage account) =>
        ClaudeCodeByAccount?.GetValueOrDefault(account.Account.Id) ?? default;

    partial void OnPageChanged(SidebarPage value)
    {
        if (!AppPaths.IsOverridden) { Prefs.Current.LastPage = value.Id(); Prefs.Current.Save(); }
    }

    public UsageSummary? Summary => State.Summary;

    /// "Pro plan · Updated 2 min ago".
    public string StatusLine
    {
        get
        {
            var parts = new List<string>();
            if (PlanName(State.Plan) is { } plan) parts.Add(plan);
            if (State.IsRefreshing) parts.Add("Checking…");
            else if (State.FetchedAt is { } at) parts.Add($"Updated {Ago(Now - at)}");
            else parts.Add("Not checked yet");
            if (Poller.IsOffline) parts.Add("Sample data");
            return string.Join(" · ", parts);
        }
    }

    public static string? PlanName(string? plan) => plan?.ToLowerInvariant() switch
    {
        null or "" => null,
        "pro" => "Pro plan",
        "max" => "Max plan",
        "team" => "Team plan",
        "enterprise" => "Enterprise plan",
        "ultra" => "Ultra plan",
        var other => $"{char.ToUpperInvariant(other[0])}{other[1..]} plan",
    };

    public static string Ago(TimeSpan span) => span.TotalMinutes switch
    {
        < 1 => "just now",
        < 60 => $"{(int)span.TotalMinutes} min ago",
        < 60 * 24 => $"{(int)span.TotalHours} h ago",
        _ => $"{(int)span.TotalDays} d ago",
    };

    public void Refresh() => Poller.Poke();

    public void SetRefreshMinutes(int minutes)
    {
        Prefs.Current.RefreshMinutes = minutes;
        if (!AppPaths.IsOverridden) Prefs.Current.Save();
        foreach (var account in Accounts) account.Poller.Interval = TimeSpan.FromMinutes(minutes);
    }

    public void Dispose()
    {
        foreach (var account in Accounts)
        {
            account.Watcher?.Dispose();
            account.Poller.Dispose();
        }
    }
}
