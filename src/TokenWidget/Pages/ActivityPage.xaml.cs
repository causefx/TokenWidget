using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using TokenWidget.Core.Activity;
using TokenWidget.Core.Usage;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Shapes;

namespace TokenWidget.Pages;

/// Claude Code's activity on this PC under the plan limits in short: today in four numbers, today's
/// cost by model split into its parts, spend over 5 hours, 7 days, 90 days and a year (with the
/// streak), top projects, running sessions, tips, and the week in a line.
/// Everything comes from Claude Code's local session logs (ActivityService), never from the network.
public sealed partial class ActivityPage : Page
{
    public ActivityPage()
    {
        InitializeComponent();
        Model.PropertyChanged += OnModelChanged;
        Loaded += (_, _) => Render();
        // "All accounts" picked or left: the answers of every account, or of the one picked.
        AccountBar.AllChanged += () => _ = App.Activity.RebuildAsync();
        // Four tiles across, two by two below 760 epx (each tile keeps 180 for its words); the two charts side by side from 720.
        TilesGrid.SizeChanged += (_, e) => Arrange(TilesGrid, e.NewSize.Width >= 760 ? 4 : 2);
        ChartsGrid.SizeChanged += (_, e) => Arrange(ChartsGrid, e.NewSize.Width >= 720 ? 2 : 1);
        Arrange(TilesGrid, 4);
        Arrange(ChartsGrid, 2);
    }

    public AppModel Model => App.Model;

    private void OnModelChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(AppModel.Activity) or nameof(AppModel.State) or nameof(AppModel.Now) or nameof(AppModel.IsScanningActivity) or nameof(AppModel.Selected)) Render();
    }

    private void Render()
    {
        var report = Model.Activity;
        var now = Model.Now;
        RescanButton.IsEnabled = !Model.IsScanningActivity;
        StatusText.Text = Status(report);
        var whose = Model.HasSeveralAccounts && !ActivityService.ShowsAll(Model) ? $" for {Model.Selected.Name}" : "";
        EmptyTitle.Text = $"No Claude Code activity{whose} yet";
        var hasData = report is { Answers: > 0 };
        Dashboard.Visibility = hasData ? Visibility.Visible : Visibility.Collapsed;
        EmptyState.Visibility = report is not null && !hasData ? Visibility.Visible : Visibility.Collapsed;
        if (!hasData) return;

        ShowLimits(now);
        ShowToday(report!);
        ShowModels(report!);

        HourChart.Show(report!.LastHours);
        WeekChart.Show(report.LastWeek);
        DaysChart.Show(report.LastDays);
        HoursTotal.Text = ActivityReport.Money(report.LastHours.Sum());
        WeekTotal.Text = ActivityReport.Money(report.LastWeek.Sum());
        DaysTotal.Text = ActivityReport.Money(report.LastDays.Sum());
        ShowYear(report);

        ShowProjects(report);
        ShowSessions(report, now);
        Fill(TipsList, report.Tips.Select(Tip));
        TipsGroup.Visibility = report.Tips.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        StoryText.Text = report.WeekStory ?? "";
        StoryGroup.Visibility = report.WeekStory is null ? Visibility.Collapsed : Visibility.Visible;
    }

    private string Status(ActivityReport? report)
    {
        if (report is null || (Model.IsScanningActivity && report.Answers == 0)) return "Reading Claude Code's session logs…";
        if (report.Answers == 0) return "Checked Claude Code's session logs on this PC.";
        var whose = !Model.HasSeveralAccounts ? "Claude Code on this PC"
            : ActivityService.ShowsAll(Model) ? "Claude Code on this PC, every account"
            : $"Claude Code on this PC, {Model.Selected.Name}";
        return $"{whose}. Costs are what the API would charge, pay as you go.";
    }

    /// The plan's limits in short. Claude Ultra has no 5-hour limit: the week takes the whole card.
    /// With every account's activity shown there is no one plan to show: the card hides.
    private void ShowLimits(DateTimeOffset now)
    {
        var summary = ActivityService.ShowsAll(Model) ? null : Model.Summary;
        var session = summary?.Session;
        var week = summary?.Weekly;
        LimitsCard.Visibility = session is null && week is null ? Visibility.Collapsed : Visibility.Visible;
        var both = session is not null && week is not null;
        SessionLimitBox.Visibility = session is null ? Visibility.Collapsed : Visibility.Visible;
        LimitsDivider.Visibility = both ? Visibility.Visible : Visibility.Collapsed;
        SessionColumn.Width = session is null ? new GridLength(0) : new GridLength(1, GridUnitType.Star);
        if (session is not null) SessionLimit.Show("Session", session, Pace(session, now), now);
        if (week is not null) WeekLimit.Show("Weekly", week, Pace(week, now), now);
        WeekLimit.Visibility = week is null ? Visibility.Collapsed : Visibility.Visible;
        TodayHeader.Margin = LimitsCard.Visibility == Visibility.Visible
            ? (Thickness)Application.Current.Resources["GroupHeaderMargin"]
            : new Thickness(0, 0, 0, UI.Space.Sm);
    }

    /// Where the pace leads before the window resets.
    public static string Pace(UsageMetric metric, DateTimeOffset now) => Pacing.TimeToLimit(metric.Bucket, metric.Window, now) switch
    {
        null when metric.Percent == 0 => "Not used yet in this window",
        null => "At this pace you stay under the limit",
        { } left when left <= TimeSpan.Zero => "At the limit until it resets",
        { } left => $"At this pace you reach the limit in {Duration(left)}",
    };

    private void ShowToday(ActivityReport r)
    {
        CostText.Text = ActivityReport.Money(r.TodayCost);
        CostNote.Text = ActivityService.ShowsAll(Model) ? "At API prices, every account"
            : AppModel.PlanName(Model.State.Plan) is { } plan ? $"At API prices. Included in your {plan}." : "At API prices, pay as you go";
        SavedText.Text = ActivityReport.Money(r.TodaySaved);
        SavedNote.Text = r.TodayCacheHitRate is { } hit
            ? $"{hit.ToString("0%", CultureInfo.CurrentCulture)} of prompt tokens read from the cache"
            : "No prompts today yet";
        AnswersText.Text = r.TodayAnswers.ToString("N0", CultureInfo.CurrentCulture);
        OutputText.Text = ActivityReport.Tokens(r.TodayOutput);
        // Before the day's first answer: say so, not "In 0 sessions".
        if (r.TodayAnswers == 0)
        {
            AnswersNote.Text = OutputNote.Text = SavedNote.Text = "No answers yet today";
            return;
        }
        AnswersNote.Text = r.TodaySessions == 1 ? "In 1 session" : $"In {r.TodaySessions} sessions";
        OutputNote.Text = $"{ActivityReport.Tokens(r.TodayInput)} in · {ActivityReport.Tokens(r.TodayCacheWrite)} cache write · {ActivityReport.Tokens(r.TodayCacheRead)} cache read";
    }

    /// A model's cost parts, strongest first: the bar and the legend both use this order and shade.
    private static IEnumerable<(string Name, long Tokens, double? Dollars, int Step)> Parts(ModelTotal m) =>
    [
        ("Output", m.Output, m.Costs?.Output, 4),
        ("Cache write", m.CacheWrite, m.Costs?.CacheWrite, 3),
        ("Cache read", m.CacheRead, m.Costs?.CacheRead, 2),
        ("Input", m.Input, m.Costs?.Input, 1),
    ];

    private void ShowModels(ActivityReport r)
    {
        UnpricedNote.Visibility = r.TodayHasUnpriced ? Visibility.Visible : Visibility.Collapsed;
        if (r.TodayModels.Count == 0)
        {
            Fill(ModelsList, [new TextBlock { Text = "No answers today yet.", Padding = (Thickness)Application.Current.Resources["CardPadding"], Style = (Style)Resources["SecondaryTextStyle"] }]);
            return;
        }
        Fill(ModelsList, r.TodayModels.Select(m => ModelRow(m, r.TodayCost)));
    }

    /// A model's row: name and cost, a bar of its share of today's cost split into parts, and a legend.
    private Grid ModelRow(ModelTotal m, double total)
    {
        var row = new Grid { Padding = (Thickness)Application.Current.Resources["CardPadding"], RowSpacing = UI.Space.Md };
        row.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        row.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        row.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        var head = new Grid { ColumnSpacing = UI.Space.Lg };
        head.ColumnDefinitions.Add(new ColumnDefinition());
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        head.Children.Add(new TextBlock { Text = m.Name, TextTrimming = TextTrimming.CharacterEllipsis });
        var share = m.Cost is { } c && total > 0 ? c / total : 0;
        var value = new TextBlock
        {
            Text = m.Cost is { } cost ? $"{ActivityReport.Money(cost)}  ·  {share.ToString("0%", CultureInfo.CurrentCulture)}" : "No price",
            Style = (Style)Application.Current.Resources["BodyStrongTextBlockStyle"],
        };
        Grid.SetColumn(value, 1);
        head.Children.Add(value);
        row.Children.Add(head);

        var parts = Parts(m).ToList();
        if (m.Costs is not null && share > 0)
        {
            var bar = new Grid { Height = UI.Space.Sm, Name = "CostBar" };
            bar.Children.Add(new Rectangle { Style = (Style)Resources["PartTrackStyle"] });
            var segments = new Grid { ColumnSpacing = 2 };
            foreach (var part in parts.Where(p => p.Dollars > 0))
            {
                segments.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(part.Dollars!.Value, GridUnitType.Star) });
                var rect = new Rectangle { Style = (Style)Resources["PartStyle"], Opacity = Controls.ActivityChart.StepOpacity(part.Step) };
                ToolTipService.SetToolTip(rect, $"{part.Name}: {ActivityReport.Money(part.Dollars.Value)}");
                Grid.SetColumn(rect, segments.ColumnDefinitions.Count - 1);
                segments.Children.Add(rect);
            }
            if (share < 1) segments.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(m.Cost!.Value * (1 - share) / share, GridUnitType.Star) });
            bar.Children.Add(segments);
            Grid.SetRow(bar, 1);
            row.Children.Add(bar);
        }

        var legend = new Grid { ColumnSpacing = UI.Space.Lg, RowSpacing = UI.Space.Md };
        for (var i = 0; i < parts.Count; i++)
        {
            legend.ColumnDefinitions.Add(new ColumnDefinition());
            var (name, tokens, dollars, step) = parts[i];
            var item = new StackPanel { Spacing = UI.Space.Xs };
            var label = new StackPanel { Orientation = Orientation.Horizontal, Spacing = UI.Space.Sm };
            label.Children.Add(new Rectangle
            {
                Style = (Style)Resources["PartStyle"], Width = UI.Space.Sm, Height = UI.Space.Sm,
                Opacity = Controls.ActivityChart.StepOpacity(step), VerticalAlignment = VerticalAlignment.Center,
            });
            label.Children.Add(new TextBlock { Text = name, Style = (Style)Resources["SecondaryCaptionStyle"] });
            item.Children.Add(label);
            item.Children.Add(new TextBlock { Text = dollars is { } d ? ActivityReport.Money(d) : "No price" });
            item.Children.Add(new TextBlock { Text = $"{ActivityReport.Tokens(tokens)} tokens", Style = (Style)Resources["SecondaryCaptionStyle"] });
            Grid.SetColumn(item, i);
            legend.Children.Add(item);
        }
        Grid.SetRow(legend, 2);
        row.Children.Add(legend);

        if (m.Price is { } p)
            ToolTipService.SetToolTip(head, $"{m.Name}: {Rate(p.Input)} in, {Rate(p.Output)} out, {Rate(p.CacheRead)} cache read per million tokens");
        AutomationProperties.SetName(row, $"{m.Name}: {value.Text}. " + string.Join(", ", parts.Select(x => $"{x.Name} {(x.Dollars is { } d ? ActivityReport.Money(d) : "no price")}")));
        return row;
    }

    private void ShowYear(ActivityReport r)
    {
        var days = r.Year.TakeWhile(v => v is not null).Count();
        YearChart.Start = DateOnly.FromDateTime(r.Now.ToLocalTime().Date).AddDays(1 - days);
        YearChart.Show(r.Year);
        var streak = r.Streak;
        StreakText.Text = streak.Current switch
        {
            0 => $"Longest streak: {Days(streak.Longest)}",
            _ when streak.Current >= streak.Longest => $"{Days(streak.Current)} in a row, your longest",
            _ => $"{Days(streak.Current)} in a row · longest {Days(streak.Longest)}",
        };
        StreakIcon.Visibility = streak.Current > 0 ? Visibility.Visible : Visibility.Collapsed;
        var active = $"{Days(streak.ActiveDays)} with answers";
        YearCaption.Text = r.Since is { } since
            ? $"{active}. Saved since {since.ToLocalTime().ToString("MMM d, yyyy", CultureInfo.CurrentCulture)}."
            : $"{active}.";
    }

    private static string Days(int n) => n == 1 ? "1 day" : $"{n.ToString("N0", CultureInfo.CurrentCulture)} days";

    /// Places a grid's children in rows of the given number of equal columns.
    private static void Arrange(Grid grid, int columns)
    {
        if (grid.ColumnDefinitions.Count == columns && grid.RowDefinitions.Count > 0) return;
        grid.ColumnDefinitions.Clear();
        grid.RowDefinitions.Clear();
        for (var c = 0; c < columns; c++) grid.ColumnDefinitions.Add(new ColumnDefinition());
        var rows = (grid.Children.Count + columns - 1) / columns;
        for (var r = 0; r < rows; r++) grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        for (var i = 0; i < grid.Children.Count; i++)
        {
            Grid.SetColumn((FrameworkElement)grid.Children[i], i % columns);
            Grid.SetRow((FrameworkElement)grid.Children[i], i / columns);
        }
    }

    private void ShowProjects(ActivityReport r)
    {
        ProjectsGroup.Visibility = r.TodayProjects.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        Fill(ProjectsList, r.TodayProjects.Select(p =>
            Row(ShortPath(p.Project), $"{ActivityReport.Tokens(p.Tokens)} tokens, not counting cache reads", ActivityReport.Money(p.Cost))));
    }

    private void ShowSessions(ActivityReport r, DateTimeOffset now)
    {
        // The report is built every two minutes: drop sessions that went quiet since.
        var active = r.Active.Where(s => now - s.LastAnswer <= ActivityReport.ActiveFor).ToList();
        SessionsGroup.Visibility = active.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        SessionsHeader.Text = active.Count == 1 ? "1 session running" : $"{active.Count} sessions running";
        Fill(SessionsList, active.Select(s =>
            Row(ShortPath(s.Project),
                $"Started {s.Started.ToLocalTime().ToString("t", CultureInfo.CurrentCulture)}, last answer {AppModel.Ago(now - s.LastAnswer)}",
                Duration(now - s.Started))));
    }

    private Grid Tip(string text)
    {
        var grid = new Grid { Padding = (Thickness)Application.Current.Resources["CardPadding"], ColumnSpacing = UI.Space.Md };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition());
        grid.Children.Add(new FontIcon { Glyph = "\uE82F", Style = (Style)Resources["TipIconStyle"], VerticalAlignment = VerticalAlignment.Top, FontSize = UI.Space.Lg });  // Lightbulb
        var tb = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap };
        Grid.SetColumn(tb, 1);
        grid.Children.Add(tb);
        return grid;
    }

    /// A list row: a title and a secondary line on the left, a value on the right.
    private Grid Row(string title, string detail, string value)
    {
        var grid = new Grid { Padding = (Thickness)Application.Current.Resources["CardPadding"], ColumnSpacing = UI.Space.Lg };
        grid.ColumnDefinitions.Add(new ColumnDefinition());
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var left = new StackPanel();
        left.Children.Add(new TextBlock { Text = title, TextTrimming = TextTrimming.CharacterEllipsis });
        left.Children.Add(new TextBlock { Text = detail, Style = (Style)Resources["SecondaryCaptionStyle"], TextWrapping = TextWrapping.Wrap });
        grid.Children.Add(left);
        var right = new TextBlock { Text = value, Style = (Style)Application.Current.Resources["BodyStrongTextBlockStyle"], VerticalAlignment = VerticalAlignment.Center };
        Grid.SetColumn(right, 1);
        grid.Children.Add(right);
        return grid;
    }

    /// Rows with a divider between them (and above the first, when the card has a header).
    private void Fill(StackPanel list, IEnumerable<UIElement> rows, bool dividerFirst = false)
    {
        list.Children.Clear();
        foreach (var row in rows)
        {
            if (list.Children.Count > 0 || dividerFirst) list.Children.Add(new Border { Style = (Style)Resources["DividerStyle"] });
            list.Children.Add(row);
        }
    }

    /// "$4", "$0.20": a price per million tokens.
    private static string Rate(double dollars) =>
        dollars.ToString(dollars >= 1 && dollars == Math.Floor(dollars) ? "$0" : "$0.00", CultureInfo.InvariantCulture);

    /// "C:\Users\me\projects\api" -> "~\projects\api".
    public static string ShortPath(string path)
    {
        if (string.IsNullOrEmpty(path)) return "Unknown folder";
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        return path.StartsWith(home, StringComparison.OrdinalIgnoreCase) ? "~" + path[home.Length..] : path;
    }

    /// "12 min", "2 h 14 min", "3 d 4 h".
    public static string Duration(TimeSpan span) => span.TotalMinutes switch
    {
        < 1 => "under a minute",
        < 60 => $"{(int)span.TotalMinutes} min",
        < 60 * 24 => span.Minutes == 0 ? $"{(int)span.TotalHours} h" : $"{(int)span.TotalHours} h {span.Minutes} min",
        _ => $"{(int)span.TotalDays} d {span.Hours} h",
    };

    private async void OnRescan(object sender, RoutedEventArgs e) => await App.Activity.ScanAsync();

    private void OnOpenLogs(object sender, RoutedEventArgs e)
    {
        // The shown account's logs, or the first folder that exists.
        var folders = ActivityService.Folders;
        var own = ActivityService.ShowsAll(Model) ? null : folders.FirstOrDefault(f => f.Account == Model.Selected.Account.Id).Folder;
        if ((own is not null && Directory.Exists(own) ? own : folders.Select(f => f.Folder).FirstOrDefault(Directory.Exists)) is { } folder)
            Process.Start(new ProcessStartInfo("explorer.exe", folder) { UseShellExecute = true });
    }
}
