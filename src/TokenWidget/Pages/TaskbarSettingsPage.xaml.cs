using System.Diagnostics;
using TokenWidget.Core.Usage;
using TokenWidget.UI;
using TokenWidget.Widgets;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace TokenWidget.Pages;

/// Settings › Taskbar: the label on the taskbar, its look with a live preview, and the tray icons.
public sealed partial class TaskbarSettingsPage : Page
{
    private bool _loading = true;

    public TaskbarSettingsPage()
    {
        InitializeComponent();

        Fill(LabelStyleBox, LabelStyles, Prefs.Current.LabelStyle);
        Fill(LabelShowBox, LabelShows, Prefs.Current.LabelShow);
        Fill(LabelNamesBox, LabelNameChoices, Prefs.Current.LabelNames);
        Fill(LabelSizeBox, LabelSizes, Prefs.Current.LabelSize);
        LabelPlateSwitch.IsOn = Prefs.Current.LabelPlate;
        LabelMascotSwitch.IsOn = Prefs.Current.LabelMascot;
        ClawdEachSwitch.IsOn = Prefs.Current.LabelMascotEach;
        ApprovalHookSwitch.IsOn = ApprovalHookSetup.IsOn;
        ApprovalHookCard.IsEnabled = LabelMascotSwitch.IsOn;
        ShowClawdEach();
        Loaded += (_, _) => DrawLabelPreview();
        ActualThemeChanged += (_, _) => DrawLabelPreview();
        App.Model.PropertyChanged += OnModelForPreview;
        Unloaded += (_, _) => App.Model.PropertyChanged -= OnModelForPreview;

        LabelSwitch.IsOn = Prefs.Current.TaskbarLabel;
        WeekIconSwitch.IsOn = Prefs.Current.WeekTrayIcon;
        _loading = false;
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

    private string? _approvalDescription;  // the card's own text, shown again once an error is fixed

    /// Adds or removes the hook in Claude Code's settings. If that fails, the switch goes back and the
    /// card says why.
    private void OnApprovalHookToggled(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        _approvalDescription ??= ApprovalHookCard.Description as string ?? "";
        var error = ApprovalHookSetup.Set(ApprovalHookSwitch.IsOn);
        ApprovalHookCard.Description = error ?? _approvalDescription;
        if (error is null) return;
        _loading = true;
        ApprovalHookSwitch.IsOn = ApprovalHookSetup.IsOn;
        _loading = false;
    }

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
        prefs.LabelMascot = LabelMascotSwitch.IsOn;
        prefs.LabelMascotEach = ClawdEachSwitch.IsOn;
        ApprovalHookCard.IsEnabled = LabelMascotSwitch.IsOn;
        ShowClawdEach();
        if (!AppPaths.IsOverridden) prefs.Save();
        App.UpdateTaskbar();
        DrawLabelPreview();
    }

    private void OnModelForPreview(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(AppModel.State) or nameof(AppModel.Selected)) DrawLabelPreview();
        if (e.PropertyName is nameof(AppModel.Accounts)) ShowClawdEach();
    }

    /// "A Clawd for each account" only means something with several accounts, and with Clawd on.
    private void ShowClawdEach()
    {
        var accounts = App.Model.Accounts.Count;
        ClawdEachCard.Visibility = accounts > 1 ? Visibility.Visible : Visibility.Collapsed;
        ClawdEachCard.IsEnabled = LabelMascotSwitch.IsOn;
        ClawdEachCard.Description = "Two Clawds side by side" + (accounts > 2 ? " (the shown account's and your first other account's)" : "")
            + ", each with his account's numbers, Claude Code sessions and color. Pick the colors in Settings › Accounts.";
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
        // Each Clawd holds the pose of his mood right now, in his account's color.
        var clawds = App.Clawds(look);
        look = look with { Mascots = Math.Max(1, clawds.Count) };
        IReadOnlyList<MascotPose> poses = [.. clawds.Select(c => new MascotPose(c.Mood, MascotArt.Clip(c.Mood).Still, c.Tint))];
        using (var flat = TaskbarArt.Label(items, palette, vertical: false, scale, 48 * scale, hover: false, look, poses)) Show(PreviewFlatImage, flat, scale);
        using (var side = TaskbarArt.Label(items, palette, vertical: true, scale, 48 * scale, hover: false, look, poses)) Show(PreviewSideImage, side, scale);
    }

    /// Pixels drawn at the screen's scale into an Image, at their size in epx.
    internal static void Show(Image image, PixelCanvas art, float scale)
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

    private void OnOpenTaskbarSettings(object sender, RoutedEventArgs e) =>
        Process.Start(new ProcessStartInfo("ms-settings:taskbar") { UseShellExecute = true });
}
