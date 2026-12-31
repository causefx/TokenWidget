using TokenWidget.Core.Usage;
using TokenWidget.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;

namespace TokenWidget.Controls;

public sealed partial class MetricRow : UserControl
{
    public MetricRow() => InitializeComponent();

    /// A usage limit: the bar turns the warning color, then the critical one, at the levels in Settings.
    /// The tick marks a steady pace through the window. A limit that runs out before it resets says when on a second line.
    public void Show(UsageMetric metric, DateTimeOffset now)
    {
        var runOut = metric.RunOut(now, UsageColors.Of(metric)) is { } r ? $"\n{r.Text(now)}" : "";
        Show(metric.Title, metric.ResetText(now) + runOut, metric.Fill, $"{metric.Percent}%", UsageColors.Of(metric).ToString());
        if (PaceMark.Expected(metric, now) is not { } pace) return;
        PaceMark.PlaceOnBar(BarHost, PaceTick, pace);
        AutomationProperties.SetName(this, $"{metric.Title}: {metric.Percent}%, {pace:0}% at a steady pace. {DetailText.Text}");
    }

    /// Any row: a share of the week, the extra-credits pool.
    public void Show(string title, string detail, double fill, string percent, string state = "Normal", bool showBar = true)
    {
        TitleText.Text = title;
        DetailText.Text = detail;
        DetailText.Visibility = string.IsNullOrEmpty(detail) ? Visibility.Collapsed : Visibility.Visible;
        BarHost.Visibility = showBar ? Visibility.Visible : Visibility.Collapsed;
        PaceMark.PlaceOnBar(BarHost, PaceTick, null);
        Bar.Value = Math.Clamp(fill, 0, 100);
        PercentText.Text = percent;
        VisualStateManager.GoToState(this, state, false);
        AutomationProperties.SetName(this, $"{title}: {percent}. {detail}");
    }
}
