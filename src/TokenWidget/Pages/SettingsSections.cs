namespace TokenWidget.Pages;

/// One pane under Settings in the sidebar: its id (also the snapshot file name), its name, its icon, its page.
public sealed record SettingsSection(string Id, string Title, string Glyph, Type Page);

public static class SettingsSections
{
    /// The sidebar parent. Show("settings") opens the first pane.
    public const string ParentId = "settings";

    public static readonly SettingsSection[] All =
    [
        new("settings-usage", "Usage", "", typeof(UsageSettingsPage)),              // Refresh
        new("settings-accounts", "Accounts", "\uE716", typeof(AccountsSettingsPage)),   // People
        new("settings-taskbar", "Taskbar", "", typeof(TaskbarSettingsPage)),
        new("settings-watchers", "Agent watchers", "\uE7B3", typeof(WatchersSettingsPage)),  // RedEye
        new("settings-colors", "Usage colors", "", typeof(ColorsSettingsPage)),
        new("settings-activity-colors", "Activity colors", "", typeof(ActivityColorsSettingsPage)), // Personalize
        new("settings-widgets", "Widgets board", "", typeof(WidgetsSettingsPage)),
        new("settings-appearance", "Appearance", "", typeof(AppearanceSettingsPage)), // Color
        new("settings-about", "About", "", typeof(AboutSettingsPage)),               // Info
    ];

    public static SettingsSection? FromId(string id) => All.FirstOrDefault(s => s.Id == id);
}
