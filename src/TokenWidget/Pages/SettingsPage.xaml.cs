using System.Diagnostics;
using System.Reflection;
using TokenWidget.Core.Usage;
using TokenWidget.UI;
using TokenWidget.Widgets;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using Windows.UI.ViewManagement;

namespace TokenWidget.Pages;

public sealed partial class SettingsPage : Page
{
    private bool _loading = true;

    public SettingsPage()
    {
        InitializeComponent();

        foreach (var (id, name) in Theme.Modes) ThemeBox.Items.Add(new ComboBoxItem { Content = name, Tag = id });
        ThemeBox.SelectedIndex = Math.Max(0, Array.FindIndex(Theme.Modes, m => m.Id == Prefs.Current.Theme));

        var windowsAccent = new UISettings().GetColorValue(UIColorType.Accent);
        foreach (var accent in Theme.All)
        {
            var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = Space.Sm };
            row.Children.Add(new Ellipse
            {
                Width = Space.Lg,
                Height = Space.Lg,
                VerticalAlignment = VerticalAlignment.Center,
                Fill = new SolidColorBrush(accent.Base ?? windowsAccent),
            });
            row.Children.Add(new TextBlock { Text = accent.Name, VerticalAlignment = VerticalAlignment.Center });
            AccentBox.Items.Add(new ComboBoxItem { Content = row, Tag = accent.Id });
        }
        AccentBox.SelectedIndex = Math.Max(0, Array.FindIndex(Theme.All, a => a.Id == Prefs.Current.Accent));

        var version = Assembly.GetExecutingAssembly().GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
        AboutCard.Description = $"Version {version?.Split('+')[0]}. Reads your Claude Code sign-in and calls only api.anthropic.com/api/oauth/usage. Saved usage stays on this PC.";

        var folder = ClaudeCredentialsFile.ConfigFolder();
        var custom = !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("CLAUDE_CONFIG_DIR"));
        AccountCard.Description = $"{(custom ? "CLAUDE_CONFIG_DIR: " : "")}{folder}. Read only: TokenWidget never changes or refreshes your sign-in.";

        foreach (var minutes in Intervals) IntervalBox.Items.Add(new ComboBoxItem { Content = $"{minutes} minutes", Tag = minutes });
        IntervalBox.SelectedIndex = Math.Max(0, Array.IndexOf(Intervals, Prefs.Current.RefreshMinutes));

        LabelSwitch.IsOn = Prefs.Current.TaskbarLabel;
        WeekIconSwitch.IsOn = Prefs.Current.WeekTrayIcon;
        LoginSwitch.IsOn = LoginItem.IsOn;
        LoginSwitch.IsEnabled = !AppPaths.IsOverridden;

        WidgetStatus.Text = WidgetServer.HasPackageIdentity
            ? "Ready. Press Win+W, choose Add widgets, then TokenWidget."
            : "Not set up yet: run tools/register-widget.ps1 once.";
        _loading = false;
    }

    private static readonly int[] Intervals = [5, 10, 15, 30];

    private void OnIntervalChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_loading || IntervalBox.SelectedItem is not ComboBoxItem { Tag: int minutes }) return;
        App.Model.SetRefreshMinutes(minutes);
    }

    private void OnLoginToggled(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        LoginItem.Set(LoginSwitch.IsOn);
    }

    private void OnTaskbarToggled(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        Prefs.Current.TaskbarLabel = LabelSwitch.IsOn;
        Prefs.Current.WeekTrayIcon = WeekIconSwitch.IsOn;
        if (!AppPaths.IsOverridden) Prefs.Current.Save();
        App.ApplyTaskbarPrefs();
    }

    private void OnOpenTaskbarSettings(object sender, RoutedEventArgs e) =>
        Process.Start(new ProcessStartInfo("ms-settings:taskbar") { UseShellExecute = true });

    private void OnOpenClaudeFolder(object sender, RoutedEventArgs e)
    {
        var folder = ClaudeCredentialsFile.ConfigFolder();
        if (Directory.Exists(folder)) Process.Start(new ProcessStartInfo("explorer.exe", folder) { UseShellExecute = true });
    }

    private void OnThemeChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_loading || ThemeBox.SelectedItem is not ComboBoxItem { Tag: string id }) return;
        Prefs.Current.Theme = id;
        if (!AppPaths.IsOverridden) Prefs.Current.Save();
        App.MainWindow.ApplyTheme(id);
    }

    private void OnAccentChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_loading || AccentBox.SelectedItem is not ComboBoxItem { Tag: string id }) return;
        Prefs.Current.Accent = id;
        if (!AppPaths.IsOverridden) Prefs.Current.Save();
        Theme.ApplyAccent(id);
        App.MainWindow.ReapplyAccent();
        App.UpdateTaskbar();
    }

    private void OnOpenDataFolder(object sender, RoutedEventArgs e) =>
        Process.Start(new ProcessStartInfo("explorer.exe", System.IO.Path.GetDirectoryName(AppPaths.Store)!) { UseShellExecute = true });
}
