using TokenWidget.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace TokenWidget.Pages;

/// Settings › Usage: the accounts it checks, how often to ask, and starting with Windows.
public sealed partial class UsageSettingsPage : Page
{
    private bool _loading = true;

    public UsageSettingsPage()
    {
        InitializeComponent();

        // Each account is a Claude Code folder: with one, where it signs in from; with several, their names.
        var accounts = App.Model.Accounts;
        AccountCard.Description = (accounts.Count == 1 ? accounts[0].Account.Folder
            : string.Join(", ", accounts.SkipLast(1).Select(a => a.Name)) + " and " + accounts[^1].Name)
            + ". Read only: TokenWidget never changes or refreshes a sign-in.";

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

    private void OnManageAccounts(object sender, RoutedEventArgs e) => App.MainWindow.Show("settings-accounts");
}
