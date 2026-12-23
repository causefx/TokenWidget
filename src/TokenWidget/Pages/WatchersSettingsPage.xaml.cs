using System.Globalization;
using TokenWidget.Core.Activity;
using TokenWidget.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;

namespace TokenWidget.Pages;

/// Settings › Agent watchers: the strip of live Claude Code sessions at the edge of the screen, its
/// look with a preview drawn by the overlay's own code, and how it behaves.
public sealed partial class WatchersSettingsPage : Page
{
    private bool _loading = true;

    private static readonly (string Id, string Name)[] Styles = [("frost", "Frost"), ("neon", "Neon")];
    private static readonly (string Id, string Name)[] Titles = [("branch", "Branch, or project"), ("project", "Project, then branch"), ("title", "Conversation title")];
    private static readonly (string Id, string Name)[] Sides = [("right", "Right"), ("left", "Left")];
    private static readonly (string Id, string Name)[] Sizes = [("0.9", "Small"), ("1.1", "Medium"), ("1.3", "Large"), ("1.5", "Extra large")];
    private static readonly (string Id, string Name)[] Zones = [("minimal", "At the edge"), ("narrow", "Narrow"), ("medium", "Medium"), ("wide", "Wide")];
    private static readonly (string Id, string Name)[] Intervals = [("2", "2 seconds"), ("5", "5 seconds"), ("10", "10 seconds")];

    public WatchersSettingsPage()
    {
        InitializeComponent();
        var prefs = Prefs.Current;
        WatchersSwitch.IsOn = prefs.Watchers;
        Fill(StyleBox, Styles, prefs.WatcherStyle);
        DetailedSwitch.IsOn = prefs.WatchersDetailed;
        Fill(TitlesBox, Titles, prefs.WatcherTitles);
        Fill(SideBox, Sides, prefs.WatchersLeft ? "left" : "right");
        // The size nearest the saved one, so a hand-edited value still shows a choice.
        Fill(SizeBox, Sizes, Sizes.MinBy(s => Math.Abs(double.Parse(s.Id, CultureInfo.InvariantCulture) - prefs.WatcherScale)).Id);
        DockSwitch.IsOn = prefs.WatcherDock;
        AnimationsSwitch.IsOn = prefs.WatcherAnimations;
        Fill(ZoneBox, Zones, prefs.WatcherZone);
        Fill(SecondsBox, Intervals, prefs.WatcherSeconds.ToString(CultureInfo.InvariantCulture));
        KeepAwakeSwitch.IsOn = prefs.WatchersKeepAwake;
        Loaded += (_, _) => DrawPreview();
        ActualThemeChanged += (_, _) => DrawPreview();
        _loading = false;
    }

    private static void Fill(ComboBox box, (string Id, string Name)[] choices, string current)
    {
        foreach (var (id, name) in choices) box.Items.Add(new ComboBoxItem { Content = name, Tag = id });
        box.SelectedIndex = Math.Max(0, Array.FindIndex(choices, c => c.Id == current));
    }

    private static string Chosen(ComboBox box, string fallback) => box.SelectedItem is ComboBoxItem { Tag: string id } ? id : fallback;

    private void OnChanged(object sender, SelectionChangedEventArgs e) => Save();

    private void OnToggled(object sender, RoutedEventArgs e) => Save();

    private void Save()
    {
        if (_loading) return;
        var prefs = Prefs.Current;
        prefs.Watchers = WatchersSwitch.IsOn;
        prefs.WatcherStyle = Chosen(StyleBox, prefs.WatcherStyle);
        prefs.WatchersDetailed = DetailedSwitch.IsOn;
        prefs.WatcherTitles = Chosen(TitlesBox, prefs.WatcherTitles);
        prefs.WatchersLeft = Chosen(SideBox, "right") == "left";
        if (double.TryParse(Chosen(SizeBox, ""), NumberStyles.Float, CultureInfo.InvariantCulture, out var scale)) prefs.WatcherScale = scale;
        prefs.WatcherDock = DockSwitch.IsOn;
        prefs.WatcherAnimations = AnimationsSwitch.IsOn;
        prefs.WatcherZone = Chosen(ZoneBox, prefs.WatcherZone);
        if (int.TryParse(Chosen(SecondsBox, ""), out var seconds)) prefs.WatcherSeconds = seconds;
        prefs.WatchersKeepAwake = KeepAwakeSwitch.IsOn;
        if (!AppPaths.IsOverridden) prefs.Save();
        App.ApplyWatcherPrefs();
        DrawPreview();
    }

    /// Sample sessions, one in each state, as the strip draws them: the bars at rest and the cards
    /// open, at this screen's scale, with what each color means next to them.
    private void DrawPreview()
    {
        if (XamlRoot is null) return;
        var look = WatcherLook.Current;
        var scale = (float)XamlRoot.RasterizationScale;
        var samples = WatcherArt.Samples(App.Model.HasSeveralAccounts);
        using (var closed = WatcherArt.Still(samples, look, scale, 0)) TaskbarSettingsPage.Show(PreviewClosedImage, closed, scale);
        using (var open = WatcherArt.Still(samples, look, scale, WatcherArt.OpenProximity)) TaskbarSettingsPage.Show(PreviewOpenImage, open, scale);

        LegendPanel.Children.Clear();
        foreach (var status in Watchers.Legend(look.Detailed))
        {
            var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = Space.Sm };
            row.Children.Add(new Ellipse
            {
                Width = Space.Sm, Height = Space.Sm, VerticalAlignment = VerticalAlignment.Center,
                Fill = new SolidColorBrush(UsageColors.ToColor(WatcherArt.Color(status, look.Style))),
            });
            row.Children.Add(new TextBlock { Text = status.Label(), Style = (Style)Application.Current.Resources["BodyStrongTextBlockStyle"] });
            row.Children.Add(new TextBlock { Text = status.Explain(), Style = (Style)Resources["LegendNoteStyle"] });
            LegendPanel.Children.Add(row);
        }

        // The marks beside a bar, drawn as they are there: a short column, one each.
        var marks = new StackPanel { Width = Space.Sm, Spacing = 2, VerticalAlignment = VerticalAlignment.Center };
        for (var i = 0; i < 2; i++)
            marks.Children.Add(new Rectangle
            {
                Width = 4, Height = 6, RadiusX = 2, RadiusY = 2, HorizontalAlignment = HorizontalAlignment.Center,
                Fill = new SolidColorBrush(UsageColors.ToColor(WatcherArt.Color(WatcherStatus.Subagent, look.Style))),
            });
        var marksRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = Space.Sm };
        marksRow.Children.Add(marks);
        marksRow.Children.Add(new TextBlock { Text = "Marks beside a bar", Style = (Style)Application.Current.Resources["BodyStrongTextBlockStyle"] });
        marksRow.Children.Add(new TextBlock { Text = $"One for each subagent at work, up to {WatcherArt.MaxMarks}", Style = (Style)Resources["LegendNoteStyle"] });
        LegendPanel.Children.Add(marksRow);
    }
}
