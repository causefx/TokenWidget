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

        FillColorsBox();
        foreach (var button in new[] { NormalButton, WarningButton, CriticalButton }) button.Click += OnPickColor;
        // Changing the colors flips the theme to repaint (Theme.Reapply): only the dots follow, so the
        // list is never rebuilt inside its own SelectionChanged.
        ActualThemeChanged += (_, _) => PaintDots();
        WarningBox.Value = UsageColors.Thresholds.Warning;
        CriticalBox.Value = UsageColors.Thresholds.Critical;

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
        var picker = new ColorPicker
        {
            Color = UsageColors.ToColor(colors[index]),
            IsAlphaEnabled = false,
            IsMoreButtonVisible = false,
            IsColorSliderVisible = true,
            IsHexInputVisible = true,
        };
        var flyout = new Flyout { Content = picker };
        flyout.Closed += (_, _) =>
        {
            var c = picker.Color;
            var picked = UsageColors.Rgb(c.R, c.G, c.B);
            if (picked == colors[index]) return;
            colors[index] = picked;
            Prefs.Current.CustomColors = [.. colors.Select(UsageColors.Hex)];
            Prefs.Current.UsageColors = UsageColors.CustomId;
            SaveAndApply();
            FillColorsBox();
        };
        flyout.ShowAt(button);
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

    private void OnOpenDataFolder(object sender, RoutedEventArgs e) =>
        Process.Start(new ProcessStartInfo("explorer.exe", System.IO.Path.GetDirectoryName(AppPaths.Store)!) { UseShellExecute = true });
}
