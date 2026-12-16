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
    public void Show(UsageMetric metric, DateTimeOffset now) =>
        Show(metric.Title, metric.ResetText(now), metric.Fill, $"{metric.Percent}%", UsageColors.Of(metric).ToString());

    /// Any row: a share of the week, the extra-credits pool.
    public void Show(string title, string detail, double fill, string percent, string state = "Normal", bool showBar = true)
    {
        TitleText.Text = title;
        DetailText.Text = detail;
        DetailText.Visibility = string.IsNullOrEmpty(detail) ? Visibility.Collapsed : Visibility.Visible;
        Bar.Visibility = showBar ? Visibility.Visible : Visibility.Collapsed;
        Bar.Value = Math.Clamp(fill, 0, 100);
        PercentText.Text = percent;
        VisualStateManager.GoToState(this, state, false);
        AutomationProperties.SetName(this, $"{title}: {percent}. {detail}");
    }
}
