using System.Diagnostics;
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

        AboutCard.Description = $"Reads your Claude Code sign-in and calls only api.anthropic.com/api/oauth/usage. Saved usage stays on this PC.";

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

        Fill(LabelStyleBox, LabelStyles, Prefs.Current.LabelStyle);
        Fill(LabelShowBox, LabelShows, Prefs.Current.LabelShow);
        Fill(LabelNamesBox, LabelNameChoices, Prefs.Current.LabelNames);
        Fill(LabelSizeBox, LabelSizes, Prefs.Current.LabelSize);
        LabelPlateSwitch.IsOn = Prefs.Current.LabelPlate;
        Loaded += (_, _) => DrawLabelPreview();
        ActualThemeChanged += (_, _) => DrawLabelPreview();
        App.Model.PropertyChanged += OnModelForPreview;
        Unloaded += (_, _) => App.Model.PropertyChanged -= OnModelForPreview;

        LabelSwitch.IsOn = Prefs.Current.TaskbarLabel;
        WeekIconSwitch.IsOn = Prefs.Current.WeekTrayIcon;
        LoginSwitch.IsOn = LoginItem.IsOn;
        LoginSwitch.IsEnabled = !AppPaths.IsOverridden;

        ShowWidgetState();
        ShowUpdates();
        AppUpdates.Changed += ShowUpdates;
        Unloaded += (_, _) => AppUpdates.Changed -= ShowUpdates;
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

    private static readonly (string Id, string Name)[] LabelStyles =
        [("rings", "Rings"), ("minimal", "Minimal"), ("compact", "Compact"), ("capsule", "Capsule"), ("classic", "Classic")];
    private static readonly (string Id, string Name)[] LabelShows = [("both", "Session and week"), ("session", "Session only"), ("week", "Week only")];
    private static readonly (string Id, string Name)[] LabelNameChoices = [("full", "Session, Week"), ("short", "5h, 7d"), ("none", "No names")];
    private static readonly (string Id, string Name)[] LabelSizes = [("small", "Small"), ("medium", "Medium"), ("large", "Large")];

    private static void Fill(ComboBox box, (string Id, string Name)[] choices, string current)
    {
        foreach (var (id, name) in choices) box.Items.Add(new ComboBoxItem { Content = name, Tag = id });
        box.SelectedIndex = Math.Max(0, Array.FindIndex(choices, c => c.Id == current));
    }

    private static string Chosen(ComboBox box, string fallback) => box.SelectedItem is ComboBoxItem { Tag: string id } ? id : fallback;

    private void OnLabelLookChanged(object sender, SelectionChangedEventArgs e) => SaveLabelLook();

    private void OnLabelLookToggled(object sender, RoutedEventArgs e) => SaveLabelLook();

    private void SaveLabelLook()
    {
        if (_loading) return;
        var prefs = Prefs.Current;
        prefs.LabelStyle = Chosen(LabelStyleBox, prefs.LabelStyle);
        prefs.LabelShow = Chosen(LabelShowBox, prefs.LabelShow);
        prefs.LabelNames = Chosen(LabelNamesBox, prefs.LabelNames);
        prefs.LabelSize = Chosen(LabelSizeBox, prefs.LabelSize);
        prefs.LabelPlate = LabelPlateSwitch.IsOn;
        if (!AppPaths.IsOverridden) prefs.Save();
        App.UpdateTaskbar();
        DrawLabelPreview();
    }

    private void OnModelForPreview(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(AppModel.State)) DrawLabelPreview();
    }

    /// The label drawn by the same code as the real one, on the taskbar's own color (not the app's):
    /// on a bottom taskbar and on a side one, at this screen's scale.
    private void DrawLabelPreview()
    {
        if (XamlRoot is null) return;
        var palette = TaskbarPalette.Current();
        var look = LabelLook.Current;
        var items = TaskbarArt.Items(App.Model.Summary, look);
        if (items.Count == 0) items = [new TaskbarItem("Session", "42%", 42, Severity.Normal), new TaskbarItem("Week", "68%", 68, Severity.Warning)];
        var scale = (float)XamlRoot.RasterizationScale;
        var taskbar = new SolidColorBrush(UsageColors.ToColor(palette.Dark ? UsageColors.TaskbarDark : UsageColors.TaskbarLight));
        PreviewFlat.Background = taskbar;
        PreviewSide.Background = taskbar;
        using (var flat = TaskbarArt.Label(items, palette, vertical: false, scale, 48 * scale, hover: false, look)) Show(PreviewFlatImage, flat, scale);
        using (var side = TaskbarArt.Label(items, palette, vertical: true, scale, 48 * scale, hover: false, look)) Show(PreviewSideImage, side, scale);
    }

    private static void Show(Image image, PixelCanvas art, float scale)
    {
        var bitmap = new Microsoft.UI.Xaml.Media.Imaging.BitmapImage();
        using var stream = new Windows.Storage.Streams.InMemoryRandomAccessStream();
        var png = BarImage.Png(art.ToRgba(), art.Width, art.Height);
        using (var writer = new Windows.Storage.Streams.DataWriter(stream.GetOutputStreamAt(0)))
        {
            writer.WriteBytes(png);
            writer.StoreAsync().AsTask().GetAwaiter().GetResult();
            writer.FlushAsync().AsTask().GetAwaiter().GetResult();
            writer.DetachStream();
        }
        stream.Seek(0);
        bitmap.SetSource(stream);
        image.Width = art.Width / scale;
        image.Height = art.Height / scale;
        image.Source = bitmap;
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
