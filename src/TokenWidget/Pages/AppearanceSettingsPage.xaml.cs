using TokenWidget.UI;
using TokenWidget.Widgets;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using Windows.UI.ViewManagement;

namespace TokenWidget.Pages;

/// Settings › Appearance: the app theme and the accent color, a preset or one the person picks.
public sealed partial class AppearanceSettingsPage : Page
{
    private bool _loading = true;

    public AppearanceSettingsPage()
    {
        InitializeComponent();

        foreach (var (id, name) in Theme.Modes) ThemeBox.Items.Add(new ComboBoxItem { Content = name, Tag = id });
        ThemeBox.SelectedIndex = Math.Max(0, Array.FindIndex(Theme.Modes, m => m.Id == Prefs.Current.Theme));
        FillAccentBox();
        _loading = false;
    }

    /// Each accent with its color as a dot, then "Custom" once one was picked.
    private void FillAccentBox()
    {
        var was = _loading;
        _loading = true;
        AccentBox.Items.Clear();
        var windowsAccent = new UISettings().GetColorValue(UIColorType.Accent);
        var choices = Theme.Choices;
        foreach (var accent in choices)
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
        AccentBox.SelectedIndex = Math.Max(0, Array.FindIndex(choices, a => a.Id == Prefs.Current.Accent));
        _loading = was;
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
        SetAccent(id);
    }

    /// The swatch opens the picker on the accent in use (Windows' own for "Windows default").
    /// Picking a color makes the accent "Custom" and adds it to the list.
    private void OnPickAccent(object sender, RoutedEventArgs e)
    {
        var start = Theme.BaseOf(Prefs.Current.Accent) ?? new UISettings().GetColorValue(UIColorType.Accent);
        ColorFlyout.Show(AccentButton, UsageColors.Rgb(start.R, start.G, start.B), picked =>
        {
            Prefs.Current.AccentColor = UsageColors.Hex(picked);
            SetAccent(Theme.CustomId);
            // Outside the list's own SelectionChanged: rebuilding it there is not safe.
            FillAccentBox();
        });
    }

    /// The accent reaches the window, the tray icons and the taskbar label, and the widget (the
    /// "Windows" usage colors start from the accent).
    internal void SetAccent(string id)
    {
        Prefs.Current.Accent = id;
        if (!AppPaths.IsOverridden) Prefs.Current.Save();
        Theme.ApplyAccent(id);
        App.MainWindow.ReapplyAccent();
        App.UpdateTaskbar();
        WidgetServer.Provider?.UpdateAll();
    }
}
