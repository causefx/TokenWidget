using TokenWidget.Core.Usage;
using TokenWidget.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;

namespace TokenWidget.Controls;

public sealed partial class MetricCard : UserControl
{
    public MetricCard() => InitializeComponent();

    public void Show(UsageMetric metric, DateTimeOffset now)
    {
        Ring.Value = metric.Fill;
        PercentText.Text = $"{metric.Percent}%";
        TitleText.Text = metric.Title;
        CaptionText.Text = metric.Caption;
        // "Resets in 1h24", then "at 6:47 PM" or "Thu 9:22 PM" on its own line.
        var relative = metric.ShortReset(now);
        ResetText.Text = relative switch { "" => "No reset scheduled", "now" => "Resets now", _ => $"Resets in {relative}" };
        var absolute = ResetCountdown.Absolute(metric.Bucket.ResetsAt, now);
        ResetAtText.Text = absolute.Length == 0 ? "" : char.IsDigit(absolute[0]) ? $"at {absolute}" : absolute;
        ResetAtText.Visibility = absolute.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        VisualStateManager.GoToState(this, UsageColors.Of(metric).ToString(), false);

        var pacing = metric.Pacing(now);
        PaceMark.PlaceOnRing(PaceLayer, PaceAngle, pacing?.ExpectedUsage);
        ToolTipService.SetToolTip(RingHost, pacing is null ? null : PaceMark.Tip(pacing.ExpectedUsage));
        ChipText.Text = pacing?.Label ?? "";
        PacingText.Text = pacing?.DeltaText ?? "";
        VisualStateManager.GoToState(this, pacing?.Zone switch
        {
            PacingZone.Chill => "Chill",
            PacingZone.OnTrack => "OnTrack",
            PacingZone.Warning => "WarningPace",
            PacingZone.Hot => "Hot",
            _ => "NoPacing",
        }, false);

        // Narrator reads the card as one sentence.
        AutomationProperties.SetName(this, $"{metric.Title}: {metric.Percent} percent used"
            + (pacing is null ? "" : $", {pacing.ExpectedUsage:0} percent at a steady pace") + $". {ResetText.Text}. {pacing?.Label}");
    }
}
