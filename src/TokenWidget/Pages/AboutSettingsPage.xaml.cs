using System.Diagnostics;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace TokenWidget.Pages;

/// Settings › About: what TokenWidget reads and sends, where its data lives, its version and updates.
public sealed partial class AboutSettingsPage : Page
{
    public AboutSettingsPage()
    {
        InitializeComponent();

        AboutCard.Description = "Reads your Claude Code sign-in and calls only api.anthropic.com/api/oauth/usage. For Activity it reads token counts from Claude Code's session logs, never their text, and sends nothing. Everything it saves stays on this PC.";
        ShowUpdates();
        AppUpdates.Changed += ShowUpdates;
        Unloaded += (_, _) => AppUpdates.Changed -= ShowUpdates;
    }

    private void ShowUpdates()
    {
        var ready = AppUpdates.ReadyVersion;
        UpdatesCard.Description = $"Version {AppUpdates.CurrentVersion}. {AppUpdates.Status}";
        UpdateButton.Content = ready is null ? "Check for updates" : "Restart to update";
        UpdateButton.Visibility = AppUpdates.IsInstalled ? Visibility.Visible : Visibility.Collapsed;
        UpdateButton.IsEnabled = !AppUpdates.IsBusy;
    }

    private void OnUpdateButton(object sender, RoutedEventArgs e)
    {
        if (AppUpdates.ReadyVersion is not null) AppUpdates.RestartToUpdate(showWindow: true);
        else _ = AppUpdates.CheckAsync();
    }

    private void OnOpenDataFolder(object sender, RoutedEventArgs e) =>
        Process.Start(new ProcessStartInfo("explorer.exe", Path.GetDirectoryName(AppPaths.Store)!) { UseShellExecute = true });
}
