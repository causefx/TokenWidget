using System.Diagnostics;
using TokenWidget.Widgets;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace TokenWidget.Pages;

/// Settings › Widgets board: whether the widget is on the board, and setting it up when it is not.
public sealed partial class WidgetsSettingsPage : Page
{
    public WidgetsSettingsPage()
    {
        InitializeComponent();
        ShowWidgetState();
    }

    /// The widget needs package identity. A build gets it from tools/register-widget.ps1; an
    /// installed copy registers the package it carries, which takes Developer Mode when unsigned.
    private void ShowWidgetState()
    {
        if (WidgetServer.HasPackageIdentity)
        {
            WidgetCard.Description = "Ready. Press Win+W, choose Add widgets, then TokenWidget.";
            WidgetButton.Visibility = Visibility.Collapsed;
        }
        else if (WidgetSetup.CanSetUp)
        {
            WidgetCard.Description = "Not on the board yet. Windows lists widgets only from signed apps, or from any app once Developer Mode is on.";
            WidgetButton.Content = "Set up widget";
            WidgetButton.Visibility = Visibility.Visible;
        }
        else
        {
            WidgetCard.Description = "Not set up yet: run tools/register-widget.ps1 once.";
            WidgetButton.Visibility = Visibility.Collapsed;
        }
    }

    private bool _widgetRegistered;

    private async void OnWidgetButton(object sender, RoutedEventArgs e)
    {
        if (_widgetRegistered)
        {
            App.Restart();
            return;
        }
        if (!WidgetSetup.DeveloperMode)
        {
            Process.Start(new ProcessStartInfo("ms-settings:developers") { UseShellExecute = true });
            WidgetCard.Description = "Turn on Developer Mode in the page that just opened, then press Set up widget again.";
            return;
        }
        WidgetButton.IsEnabled = false;
        var error = await WidgetSetup.RegisterAsync();
        WidgetButton.IsEnabled = true;
        if (error is null)
        {
            _widgetRegistered = true;
            WidgetCard.Description = "Set up. Restart TokenWidget to finish, then press Win+W, choose Add widgets, then TokenWidget.";
            WidgetButton.Content = "Restart TokenWidget";
        }
        else WidgetCard.Description = $"Couldn't set up the widget: {error.Trim()}";
    }
}
