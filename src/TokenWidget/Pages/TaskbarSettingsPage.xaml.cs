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
    private readonly DispatcherTimer _previewTurns;
    private int _previewTurn;

    private static readonly (string Id, string Name)[] LabelAccountChoices = [("shown", "The shown account"), ("side", "Side by side"), ("turns", "Take turns")];

    private static string AccountsId(LabelAccounts mode) => mode switch { LabelAccounts.Side => "side", LabelAccounts.Turns => "turns", _ => "shown" };

    public TaskbarSettingsPage()
    {
        InitializeComponent();

        Fill(LabelStyleBox, LabelStyles, Prefs.Current.LabelStyle);
        Fill(LabelShowBox, LabelShows, Prefs.Current.LabelShow);
        Fill(LabelNamesBox, LabelNameChoices, Prefs.Current.LabelNames);
        Fill(LabelSizeBox, LabelSizes, Prefs.Current.LabelSize);
        LabelPlateSwitch.IsOn = Prefs.Current.LabelPlate;
        LabelMascotSwitch.IsOn = Prefs.Current.LabelMascot;
        Fill(LabelAccountsBox, LabelAccountChoices, AccountsId(App.LabelMode()));
        Fill(LabelTurnsBox, [.. LabelTurns.Choices.Select(s => (s.ToString(System.Globalization.CultureInfo.InvariantCulture), s < 60 ? $"{s} seconds" : "1 minute"))],
            Prefs.Current.LabelTurnSeconds.ToString(System.Globalization.CultureInfo.InvariantCulture));
        ApprovalHookSwitch.IsOn = ApprovalHookSetup.IsOn;
        ApprovalHookCard.IsEnabled = LabelMascotSwitch.IsOn;
        ShowAccountChoices();
        // Taking turns, the preview turns too (without the slide), at the interval picked.
        _previewTurns = new DispatcherTimer();
        _previewTurns.Tick += (_, _) => { _previewTurn++; DrawLabelPreview(); };
        Loaded += (_, _) => DrawLabelPreview();
        ActualThemeChanged += (_, _) => DrawLabelPreview();
        App.Model.PropertyChanged += OnModelForPreview;
        Unloaded += (_, _) =>
        {
            App.Model.PropertyChanged -= OnModelForPreview;
            _previewTurns.Stop();
        };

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
        if (App.Model.HasSeveralAccounts)
        {
            prefs.LabelAccounts = Chosen(LabelAccountsBox, prefs.LabelAccounts ?? "shown");
            prefs.LabelMascotEach = false;
            prefs.LabelTurnSeconds = int.TryParse(Chosen(LabelTurnsBox, ""), out var seconds) ? seconds : prefs.LabelTurnSeconds;
        }
        ApprovalHookCard.IsEnabled = LabelMascotSwitch.IsOn;
        ShowAccountChoices();
        if (!AppPaths.IsOverridden) prefs.Save();
        App.UpdateTaskbar();
        DrawLabelPreview();
    }

    private void OnModelForPreview(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(AppModel.State) or nameof(AppModel.Selected)) DrawLabelPreview();
        if (e.PropertyName is nameof(AppModel.Accounts))
        {
            ShowAccountChoices();
            DrawLabelPreview();
        }
    }

    /// The accounts choices only mean something with several accounts; the interval only for turns.
    private void ShowAccountChoices()
    {
        var several = App.Model.HasSeveralAccounts ? Visibility.Visible : Visibility.Collapsed;
        LabelAccountsCard.Visibility = several;
        LabelTurnsCard.Visibility = several;
        LabelTurnsCard.IsEnabled = App.LabelMode() == LabelAccounts.Turns;
    }

    /// The label drawn by the same code as the real one, on the taskbar's own color (not the app's):
    /// on a bottom taskbar and on a side one, at this screen's scale.
    private void DrawLabelPreview()
    {
        if (XamlRoot is null) return;
        var palette = TaskbarPalette.Current();
        var look = LabelLook.Current;
        var mode = App.LabelMode();
        // Every account the label shows, each Clawd in the pose of his mood right now, in his color.
        var groups = App.LabelGroups(look, mode);
        IReadOnlyList<TaskbarItem> sample = [new TaskbarItem("Session", "42%", 42, Severity.Normal), new TaskbarItem("Week", "68%", 68, Severity.Warning)];
        groups = [.. groups.Select(g => g.Items.Count == 0 ? g with { Items = sample } : g)];
        if (mode == LabelAccounts.Turns && groups.Count > 1)
        {
            // The same turns as the label: the account asking for an approval, or the busy ones.
            var inTurn = LabelTurns.InTurn([.. groups.Select(g => g.Member)]);
            groups = [groups[inTurn[_previewTurn % inTurn.Count]]];
            _previewTurns.Interval = TimeSpan.FromSeconds(Prefs.Current.LabelTurnSeconds);
            if (!_previewTurns.IsEnabled) _previewTurns.Start();
        }
        else _previewTurns.Stop();
        var scale = (float)XamlRoot.RasterizationScale;
        var taskbar = new SolidColorBrush(UsageColors.ToColor(palette.Dark ? UsageColors.TaskbarDark : UsageColors.TaskbarLight));
        PreviewFlat.Background = taskbar;
        PreviewSide.Background = taskbar;
        using (var flat = TaskbarArt.Label(groups, palette, vertical: false, scale, 48 * scale, hover: false, look, poses: null)) Show(PreviewFlatImage, flat, scale);
        using (var side = TaskbarArt.Label(groups, palette, vertical: true, scale, 48 * scale, hover: false, look, poses: null)) Show(PreviewSideImage, side, scale);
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
