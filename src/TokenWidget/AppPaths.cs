using System.Text.Json;
using System.Text.Json.Serialization;

namespace TokenWidget;

/// Where the data lives: %LOCALAPPDATA%\TokenWidget\TokenWidget.db (saved usage answers, no token), next to settings.json.
public static class AppPaths
{
    /// True when APP_STORE points somewhere else (tests, snapshots, seed data).
    public static bool IsOverridden => !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("APP_STORE"));

    /// Test runs only ever touch files in %TEMP%.
    public static bool IsTestStore =>
        IsOverridden && Path.GetFullPath(Store).StartsWith(Path.GetFullPath(Path.GetTempPath()), StringComparison.OrdinalIgnoreCase);

    public static string Folder
    {
        get
        {
            var dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "TokenWidget");
            Directory.CreateDirectory(dir);
            return dir;
        }
    }

    public static string Store =>
        IsOverridden ? Environment.GetEnvironmentVariable("APP_STORE")! : Path.Combine(Folder, "TokenWidget.db");

    /// Test runs keep their preferences next to the test store, so they never change the real ones.
    public static string Prefs => IsOverridden ? Store + ".settings.json" : Path.Combine(Folder, "settings.json");

    /// Where Claude Code's approval hook drops a file when a permission prompt opens (ApprovalHook).
    public static string Asking => IsOverridden ? Store + ".asking" : Path.Combine(Folder, "Asking");

    /// T3 Code's own database, read only: which sessions it started for which (T3CodeThreads). Test
    /// runs look next to their store, never at the real one.
    public static string T3Code => IsOverridden ? Store + ".t3.sqlite" : Core.Activity.T3CodeThreads.DefaultDatabase;

    /// The file with T3 Code's id of this PC, for its links. Null: next to its database.
    public static string? T3Environment => IsOverridden ? Store + ".t3-environment" : null;

    /// Claude Code's user settings, where the approval hook goes: one per account, since Claude Code
    /// started with CLAUDE_CONFIG_DIR reads that folder's. Test runs use their own copy, or none.
    public static IReadOnlyList<string> ClaudeSettings =>
        IsOverridden ? (IsTestStore ? [Store + ".claude-settings.json"] : [])
        : [.. App.Model.Accounts.Select(a => a.Account.SettingsPath)];
}

/// A Claude Code account in settings.json: the folder it signs in from (null for the default one,
/// which follows CLAUDE_CONFIG_DIR) and its name.
public sealed class AccountPrefs
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string? Folder { get; set; }
    /// Clawd's color for this account ("#RRGGBB"), or null for its default (ClawdColors).
    public string? MascotColor { get; set; }
}

/// Small preferences, saved as a JSON file next to the data, so a test run keeps its own copy.
/// (ApplicationData.GetForUnpackaged() exists since Windows App SDK 2.2, but a file is easier to test.)
public sealed class Prefs
{
    public string Theme { get; set; } = "system";
    public string Accent { get; set; } = UI.Theme.DefaultId;
    /// The accent picked in Settings > Appearance as "#RRGGBB", used when Accent is "custom".
    public string? AccentColor { get; set; }
    public string LastPage { get; set; } = "usage";
    /// How often to ask Anthropic for usage. 5 minutes, like TokenEater.
    public int RefreshMinutes { get; set; } = 5;
    /// Closing the window keeps TokenWidget in the tray, so the widget keeps updating. Said once.
    public bool TrayHintShown { get; set; }
    /// Session and week drawn on the taskbar, next to the tray (UI/TaskbarLabel).
    public bool TaskbarLabel { get; set; } = true;
    /// A second tray icon with the week; the first one always shows the session.
    public bool WeekTrayIcon { get; set; } = true;
    /// The usage colors: an id from UI/UsageColors.Presets, or "custom" for CustomColors.
    public string UsageColors { get; set; } = UI.UsageColors.WindowsId;
    /// Normal, warning, critical as "#RRGGBB", once the person picks their own.
    public string[]? CustomColors { get; set; }
    /// The empty part of rings and bars as "#RRGGBB", or null for Windows' translucent gray. Kept across presets.
    public string? TrackColor { get; set; }
    /// The Activity charts' bars and days as "#RRGGBB", or null for the normal usage color.
    public string? ActivityColor { get; set; }
    /// Behind the Activity charts' bars and their empty days as "#RRGGBB", or null for Windows' gray.
    public string? ActivityTrackColor { get; set; }
    /// Where bars turn the warning color, then the critical one (percent).
    public int WarningPercent { get; set; } = 60;
    public int CriticalPercent { get; set; } = 85;
    /// The taskbar label's look (UI/TaskbarArt.LabelLook): rings, minimal, compact, capsule, or classic.
    public string LabelStyle { get; set; } = "rings";
    /// small, medium, large.
    public string LabelSize { get; set; } = "medium";
    /// both, session, week.
    public string LabelShow { get; set; } = "both";
    /// full ("Session"), short ("5h"), none.
    public string LabelNames { get; set; } = "full";
    /// A soft rounded background behind the label.
    public bool LabelPlate { get; set; }
    /// Clawd, Claude Code's mascot, on the taskbar label, in a mood that follows the usage.
    public bool LabelMascot { get; set; }
    /// The switch "A Clawd for each account" that LabelAccounts replaced: on reads as "side".
    public bool LabelMascotEach { get; set; }
    /// With several accounts, the label shows "shown" (the account in the window), "side" (two side by
    /// side) or "turns" (each in turn, LabelTurnSeconds apart). Null: shown.
    public string? LabelAccounts { get; set; }
    public int LabelTurnSeconds { get; set; } = TokenWidget.Core.Usage.LabelTurns.DefaultSeconds;
    /// The Claude Code accounts (Core/Usage/ClaudeAccount), the default one first. Null until a second one shows up.
    public List<AccountPrefs>? Accounts { get; set; }
    /// The account the window, the tray, the taskbar and the widget show ("" is the default one).
    public string SelectedAccount { get; set; } = "";
    /// The Activity page shows every account's answers, not the account picked ("All accounts").
    public bool ActivityAllAccounts { get; set; }
    /// Folders removed in Settings > Accounts: never added back at launch.
    public List<string>? RemovedAccountFolders { get; set; }

    /// Agent watchers: the floating strip of live Claude Code sessions at the edge of the screen (UI/WatcherOverlay).
    public bool Watchers { get; set; } = true;
    /// frost or neon.
    public string WatcherStyle { get; set; } = "frost";
    /// Cards say what a working session does (thinking, executing, subagent, compacting), not just "Working".
    public bool WatchersDetailed { get; set; } = true;
    /// What a card's first line names: branch, project, or title.
    public string WatcherTitles { get; set; } = "branch";
    /// On the left edge of the screen instead of the right.
    public bool WatchersLeft { get; set; }
    public double WatcherScale { get; set; } = 1.1;
    /// How near the edge the pointer opens the cards: minimal, narrow, medium, wide.
    public string WatcherZone { get; set; } = "minimal";
    /// The card under the pointer grows a little more than the others.
    public bool WatcherDock { get; set; } = true;
    /// The glow of a working session and the nudge of one that finished.
    public bool WatcherAnimations { get; set; } = true;
    /// How often the sessions are looked at: 2, 5 or 10 seconds.
    public int WatcherSeconds { get; set; } = 2;
    /// Keep the PC awake while a watched session works.
    public bool WatchersKeepAwake { get; set; }
    /// How far the strip was dragged up (negative) or down from the middle of the screen, in epx.
    public int WatcherOffset { get; set; }

    private static Prefs? _current;
    public static Prefs Current => _current ??= Load();

    private static Prefs Load()
    {
        try { return JsonSerializer.Deserialize(File.ReadAllText(AppPaths.Prefs), AppJson.Default.Prefs) ?? new(); }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException) { return new(); }
    }

    public void Save()
    {
        try { File.WriteAllText(AppPaths.Prefs, JsonSerializer.Serialize(this, AppJson.Default.Prefs)); }
        catch (IOException e) { AgentLog.Line($"Prefs not saved: {e.Message}"); }
    }
}

/// Source-generated JSON: no reflection, so it survives trimming and NativeAOT (tools/publish.ps1),
/// and starts faster. Add every type the app saves as JSON here.
[JsonSourceGenerationOptions(WriteIndented = true)]
[JsonSerializable(typeof(Prefs))]
[JsonSerializable(typeof(UI.LayoutFile))]
internal sealed partial class AppJson : JsonSerializerContext;
