using System.Diagnostics;
using TokenWidget.Core.Usage;
using TokenWidget.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace TokenWidget.Pages;

/// Settings › Usage: where the sign-in comes from, how often to ask, and starting with Windows.
public sealed partial class UsageSettingsPage : Page
{
    private bool _loading = true;

    public UsageSettingsPage()
    {
        InitializeComponent();

        var folder = ClaudeCredentialsFile.ConfigFolder();
        var custom = !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("CLAUDE_CONFIG_DIR"));
        AccountCard.Description = $"{(custom ? "CLAUDE_CONFIG_DIR: " : "")}{folder}. Read only: TokenWidget never changes or refreshes your sign-in.";

        foreach (var minutes in Intervals) IntervalBox.Items.Add(new ComboBoxItem { Content = $"{minutes} minutes", Tag = minutes });
        IntervalBox.SelectedIndex = Math.Max(0, Array.IndexOf(Intervals, Prefs.Current.RefreshMinutes));

        LoginSwitch.IsOn = LoginItem.IsOn;
        LoginSwitch.IsEnabled = !AppPaths.IsOverridden;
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

    private void OnOpenClaudeFolder(object sender, RoutedEventArgs e)
    {
        var folder = ClaudeCredentialsFile.ConfigFolder();
        if (Directory.Exists(folder)) Process.Start(new ProcessStartInfo("explorer.exe", folder) { UseShellExecute = true });
    }
}
