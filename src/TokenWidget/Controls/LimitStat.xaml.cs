using TokenWidget.Core.Usage;
using TokenWidget.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;

namespace TokenWidget.Controls;

public sealed partial class LimitStat : UserControl
{
    public LimitStat() => InitializeComponent();

    /// The bar takes the warning color, then the critical one, at the levels in Settings.
    public void Show(string title, UsageMetric metric, string pace, DateTimeOffset now)
    {
        TitleText.Text = title;
        PercentText.Text = $"{metric.Percent}%";
        Bar.Value = metric.Fill;
        ResetText.Text = metric.ResetText(now);
        PaceText.Text = pace;
        VisualStateManager.GoToState(this, UsageColors.Of(metric).ToString(), false);
        AutomationProperties.SetName(this, $"{title}: {metric.Percent}%. {ResetText.Text}. {pace}");
    }
}
