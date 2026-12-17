using TokenWidget.Core.Usage;
using TokenWidget.UI;
using TokenWidget.Widgets;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;

namespace TokenWidget.Pages;

/// Settings › Usage colors: the color set for rings and bars everywhere, and the warning and critical levels.
public sealed partial class ColorsSettingsPage : Page
{
    private bool _loading = true;

    public ColorsSettingsPage()
    {
        InitializeComponent();

        FillColorsBox();
        foreach (var button in new[] { NormalButton, WarningButton, CriticalButton }) button.Click += OnPickColor;
        // Changing the colors flips the theme to repaint (Theme.Reapply): only the dots follow, so the
        // list is never rebuilt inside its own SelectionChanged.
        ActualThemeChanged += (_, _) => PaintDots();
        TrackResetButton.Visibility = UsageColors.Track is null ? Visibility.Collapsed : Visibility.Visible;
        WarningBox.Value = UsageColors.Thresholds.Warning;
        CriticalBox.Value = UsageColors.Thresholds.Critical;
        _loading = false;
    }

    /// Each preset with its three colors as dots, as they show on this theme.
    private void FillColorsBox()
    {
        var was = _loading;
        _loading = true;
        ColorsBox.Items.Clear();
        _dots.Clear();
        var choices = UsageColors.Presets.ToList();
        if (UsageColors.Custom is { } custom) choices.Add(new(UsageColors.CustomId, "Custom", custom));
        foreach (var preset in choices)
        {
            var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = Space.Xs };
            foreach (var severity in new[] { Severity.Normal, Severity.Warning, Severity.Critical })
            {
                var dot = new Ellipse { Width = Space.Md, Height = Space.Md, VerticalAlignment = VerticalAlignment.Center };
                _dots.Add((preset, severity, dot));
                row.Children.Add(dot);
            }
            row.Children.Add(new TextBlock { Text = preset.Name, Margin = new Thickness(Space.Xs, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center });
            ColorsBox.Items.Add(new ComboBoxItem { Content = row, Tag = preset.Id });
        }
        ColorsBox.SelectedIndex = Math.Max(0, choices.FindIndex(p => p.Id == UsageColors.Current.Id));
        PaintDots();
        _loading = was;
    }

    private readonly List<(UsageColorPreset Preset, Severity Severity, Ellipse Dot)> _dots = [];

    private void PaintDots()
    {
        foreach (var (preset, severity, dot) in _dots) dot.Fill = new SolidColorBrush(UsageColors.ToColor(Shade(preset, severity)));
    }

    /// A preset's color on this page's cards.
    private uint Shade(UsageColorPreset preset, Severity severity) =>
        UsageColors.Resolve(preset, severity, ActualTheme == ElementTheme.Dark ? UsageColors.CardDark : UsageColors.CardLight);

    private void OnColorsChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_loading || ColorsBox.SelectedItem is not ComboBoxItem { Tag: string id }) return;
        Prefs.Current.UsageColors = id;
        SaveAndApply();
    }

    /// A color button opens a picker on the color it shows. Picking one makes the set "Custom",
    /// starting from the colors on screen, and applies when the picker closes.
    private void OnPickColor(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: string tag } button) return;
        var index = int.Parse(tag, System.Globalization.CultureInfo.InvariantCulture);
        var current = UsageColors.Current;
        uint[] colors = [Shade(current, Severity.Normal), Shade(current, Severity.Warning), Shade(current, Severity.Critical)];
        ShowPicker(button, colors[index], picked =>
        {
            colors[index] = picked;
            Prefs.Current.CustomColors = [.. colors.Select(UsageColors.Hex)];
            Prefs.Current.UsageColors = UsageColors.CustomId;
            SaveAndApply();
            FillColorsBox();
        });
    }

    /// The background of rings and bars: one color on every surface, whatever the preset.
    /// The picker starts from the color it shows on this page's cards.
    private void OnPickTrack(object sender, RoutedEventArgs e) =>
        ShowPicker(TrackButton, UsageColors.TrackOn(ActualTheme == ElementTheme.Dark ? UsageColors.CardDark : UsageColors.CardLight), picked => SetTrack(UsageColors.Hex(picked)));

    private void OnResetTrack(object sender, RoutedEventArgs e)
    {
        SetTrack(null);
        TrackButton.Focus(FocusState.Programmatic);
    }

    /// A "#RRGGBB" background, or null for Windows' gray.
    internal void SetTrack(string? hex)
    {
        Prefs.Current.TrackColor = hex;
        TrackResetButton.Visibility = hex is null ? Visibility.Collapsed : Visibility.Visible;
        SaveAndApply();
    }

    /// The open picker, for the snapshot: the flyout and its "Pick from screen" button.
    internal Flyout? OpenPicker { get; private set; }

    /// Every color button's flyout: a color picker over "Pick from screen", which hides the flyout,
    /// lets the person click any pixel on screen (Eyedropper), and opens the flyout again on that
    /// color, or on the old one when they cancel. Closing the flyout applies a changed color.
    private void ShowPicker(FrameworkElement anchor, uint start, Action<uint> apply)
    {
        var picker = new ColorPicker
        {
            Color = UsageColors.ToColor(start),
            IsAlphaEnabled = false,
            IsMoreButtonVisible = false,
            IsColorSliderVisible = true,
            IsHexInputVisible = true,
        };
        var label = new StackPanel { Orientation = Orientation.Horizontal, Spacing = Space.Sm };
        label.Children.Add(new FontIcon { Glyph = "\uEF3C", FontSize = 16 });
        label.Children.Add(new TextBlock { Text = "Pick from screen" });
        var drop = new Button { Name = "PickFromScreenButton", Content = label, HorizontalAlignment = HorizontalAlignment.Stretch };
        drop.KeyboardAccelerators.Add(new Microsoft.UI.Xaml.Input.KeyboardAccelerator { Key = Windows.System.VirtualKey.E, Modifiers = Windows.System.VirtualKeyModifiers.Control });
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(drop, "Pick a color from the screen");
        ToolTipService.SetToolTip(drop, "Click anywhere on screen to take its color (Ctrl+E)");
        var content = new StackPanel { Spacing = Space.Md };
        content.Children.Add(picker);
        content.Children.Add(drop);

        var flyout = new Flyout { Content = content };
        var dropping = false;
        flyout.Closed += (_, _) =>
        {
            if (OpenPicker == flyout) OpenPicker = null;
            if (dropping) return;
            var c = picker.Color;
            var picked = UsageColors.Rgb(c.R, c.G, c.B);
            if (picked != start) apply(picked);
        };
        drop.Click += async (_, _) =>
        {
            dropping = true;
            flyout.Hide();
            // The flyout fades out: wait for it, and for the next composed frame, so it is not in the picture.
            await Task.Delay(250);
            Win32.DwmFlush();
            var got = await Eyedropper.PickAsync();
            dropping = false;
            if (got is { } rgb) picker.Color = UsageColors.ToColor(rgb);
            // The overlay had the foreground: take it back, or the flyout opens behind nothing.
            Win32.ForceForeground(App.MainWindow.Handle());
            OpenPicker = flyout;
            flyout.ShowAt(anchor);
        };
        OpenPicker = flyout;
        flyout.ShowAt(anchor);
    }

    /// The warning level stays below the critical one: moving one past the other pushes it along.
    private void OnLevelChanged(NumberBox sender, NumberBoxValueChangedEventArgs e)
    {
        if (_loading) return;
        if (double.IsNaN(sender.Value))
        {
            sender.Value = e.OldValue;
            return;
        }
        var warning = (int)Math.Round(WarningBox.Value);
        var critical = (int)Math.Round(CriticalBox.Value);
        if (warning >= critical)
        {
            if (sender == WarningBox) critical = warning + 1;
            else warning = critical - 1;
        }
        var levels = new UsageThresholds(warning, critical).Valid();
        _loading = true;
        WarningBox.Value = levels.Warning;
        CriticalBox.Value = levels.Critical;
        _loading = false;
        Prefs.Current.WarningPercent = levels.Warning;
        Prefs.Current.CriticalPercent = levels.Critical;
        // No brush changes, so no repaint: the usage page reads the levels when it opens.
        if (!AppPaths.IsOverridden) Prefs.Current.Save();
        App.UpdateTaskbar();
        WidgetServer.Provider?.UpdateAll();
    }

    private static void SaveAndApply()
    {
        if (!AppPaths.IsOverridden) Prefs.Current.Save();
        App.ApplyUsageColors();
    }
}
