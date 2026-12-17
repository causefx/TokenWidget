using TokenWidget.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace TokenWidget.Pages;

/// Settings › Activity colors: the Activity charts' bars and days, and what is behind them, apart from
/// the usage colors of rings and bars. Each has a reset back to its default.
public sealed partial class ActivityColorsSettingsPage : Page
{
    public ActivityColorsSettingsPage()
    {
        InitializeComponent();
        ShowResets();
    }

    private uint Surface => ActualTheme == ElementTheme.Dark ? UsageColors.CardDark : UsageColors.CardLight;

    private void OnPickBars(object sender, RoutedEventArgs e) =>
        ColorFlyout.Show(BarsButton, UsageColors.ActivityOn(Surface), picked => SetBars(UsageColors.Hex(picked)));

    private void OnPickBackground(object sender, RoutedEventArgs e) =>
        ColorFlyout.Show(BackgroundButton, UsageColors.ActivityTrackOn(Surface), picked => SetBackground(UsageColors.Hex(picked)));

    private void OnResetBars(object sender, RoutedEventArgs e)
    {
        SetBars(null);
        BarsButton.Focus(FocusState.Programmatic);
    }

    private void OnResetBackground(object sender, RoutedEventArgs e)
    {
        SetBackground(null);
        BackgroundButton.Focus(FocusState.Programmatic);
    }

    /// A "#RRGGBB" for the bars and days, or null for the normal usage color.
    internal void SetBars(string? hex)
    {
        Prefs.Current.ActivityColor = hex;
        Save();
    }

    /// A "#RRGGBB" behind the bars and for the empty days, or null for Windows' gray.
    internal void SetBackground(string? hex)
    {
        Prefs.Current.ActivityTrackColor = hex;
        Save();
    }

    private void ShowResets()
    {
        BarsResetButton.Visibility = Prefs.Current.ActivityColor is null ? Visibility.Collapsed : Visibility.Visible;
        BackgroundResetButton.Visibility = Prefs.Current.ActivityTrackColor is null ? Visibility.Collapsed : Visibility.Visible;
    }

    /// Only the window shows Activity: no taskbar or widget update.
    private void Save()
    {
        ShowResets();
        if (!AppPaths.IsOverridden) Prefs.Current.Save();
        UsageColors.Apply();
        App.MainWindow.ReapplyAccent();
    }
}
