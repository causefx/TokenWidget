using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using TokenWidget.Core.Activity;
using TokenWidget.Core.Usage;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace TokenWidget.Pages;

/// Claude Code's activity on this PC beside the plan limits: spend over the session, week, 90 days and
/// year; today's cost by model at API prices; top projects; running sessions; tips; the week in a line.
/// Everything comes from Claude Code's local session logs (ActivityService), never from the network.
public sealed partial class ActivityPage : Page
{
    public ActivityPage()
    {
        InitializeComponent();
        Model.PropertyChanged += OnModelChanged;
        Loaded += (_, _) => Render();
    }

    public AppModel Model => App.Model;

    private void OnModelChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(AppModel.Activity) or nameof(AppModel.State) or nameof(AppModel.Now) or nameof(AppModel.IsScanningActivity)) Render();
    }

    private void Render()
    {
        var report = Model.Activity;
        var now = Model.Now;
        RescanButton.IsEnabled = !Model.IsScanningActivity;
        StatusText.Text = Status(report);
        var hasData = report is { Answers: > 0 };
        Dashboard.Visibility = hasData ? Visibility.Visible : Visibility.Collapsed;
        EmptyState.Visibility = report is not null && !hasData ? Visibility.Visible : Visibility.Collapsed;
        if (!hasData) return;

        var summary = Model.Summary;
        ShowLimit(SessionRow, SessionPace, summary?.Session, now);
        // Claude Ultra has no 5-hour limit: the card keeps Claude Code's last 5 hours.
        SessionHeader.Text = summary?.Session is null ? "Last 5 hours" : "Session";
        ShowLimit(WeekRow, WeekPace, summary?.Weekly, now);
        HourChart.Show(report!.LastHours);
        WeekChart.Show(report.LastWeek);
        DaysChart.Show(report.LastDays);
        YearChart.Show(report.Year);
        YearCaption.Text = report.Since is { } since
            ? $"Last 52 weeks. Saved since {since.ToLocalTime().ToString("MMM d, yyyy", CultureInfo.CurrentCulture)}."
            : "Last 52 weeks";

        ShowCost(report);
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
        return "Claude Code on this PC. Costs are what the API would charge, pay as you go.";
    }

    /// A plan limit with its pace: hidden when the plan has no such window (Claude Ultra has no session).
    private static void ShowLimit(Controls.MetricRow row, TextBlock pace, UsageMetric? metric, DateTimeOffset now)
    {
        row.Visibility = metric is null ? Visibility.Collapsed : Visibility.Visible;
        pace.Visibility = metric is null ? Visibility.Collapsed : Visibility.Visible;
        if (metric is null) return;
        row.Show(metric, now);
        pace.Text = Pacing.TimeToLimit(metric.Bucket, metric.Window, now) switch
        {
            null when metric.Percent == 0 => "Not used yet in this window.",
            null => "At this pace you stay under the limit until it resets.",
            { } left when left <= TimeSpan.Zero => "At the limit until it resets.",
            { } left => $"At this pace you reach the limit in {Duration(left)}, before it resets.",
        };
    }

    private void ShowCost(ActivityReport r)
    {
        CostText.Text = ActivityReport.Money(r.TodayCost);
        var plan = AppModel.PlanName(Model.State.Plan);
        var note = plan is null ? "What today's answers would cost on the API, pay as you go." : $"What today's answers would cost on the API, pay as you go. Included in your {plan}.";
        if (r.TodaySaved >= 0.01) note += $" The cache saved {ActivityReport.Money(r.TodaySaved)}.";
        if (r.TodayHasUnpriced) note += " Answers from a model without a price here count as $0.";
        CostNote.Text = note;
        TokensText.Text = r.TodayModels.Count == 0 ? "No answers today yet."
            : $"Tokens: {ActivityReport.Tokens(r.TodayInput)} in · {ActivityReport.Tokens(r.TodayOutput)} out · "
              + $"{ActivityReport.Tokens(r.TodayCacheRead)} cache read · {ActivityReport.Tokens(r.TodayCacheWrite)} cache write";
        var rows = new List<UIElement>();
        foreach (var m in r.TodayModels)
        {
            var c = m.Costs;
            string Part(string name, long tokens, double? dollars) =>
                $"{name} {ActivityReport.Tokens(tokens)}{(dollars is { } d ? $", {ActivityReport.Money(d)}" : "")}";
            var detail = string.Join(" · ",
                Part("Input", m.Input, c?.Input), Part("Output", m.Output, c?.Output),
                Part("Cache read", m.CacheRead, c?.CacheRead), Part("Cache write", m.CacheWrite, c?.CacheWrite));
            if (m.Price is { } p) detail += $"\n{Rate(p.Input)} in, {Rate(p.Output)} out, {Rate(p.CacheRead)} cache read per million tokens";
            rows.Add(Row(m.Name, detail, m.Cost is { } cost ? ActivityReport.Money(cost) : "No price"));
        }
        Fill(ModelsList, rows, dividerFirst: true);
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
        if (ActivityService.Folder is { } folder && Directory.Exists(folder))
            Process.Start(new ProcessStartInfo("explorer.exe", folder) { UseShellExecute = true });
    }
}
