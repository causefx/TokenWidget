using TokenWidget.Core.Usage;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace TokenWidget.Controls;

/// The steady-pace mark: where usage would be by now at an even pace through the window, drawn as a
/// tick on a bar or a ring next to the usage itself. A bar's host is a Grid holding the ProgressBar
/// (both columns) and the tick (second column, left edge); a ring's mark is a ring-sized layer turned
/// to the pace's angle.
public static class PaceMark
{
    /// The steady pace by now, 0 to 100, or null when the window has no reset time.
    public static double? Expected(UsageMetric metric, DateTimeOffset now) => metric.Pacing(now)?.ExpectedUsage;

    public static string Tip(double expected) => $"The mark is a steady pace: {expected:0}% used by now";

    /// Puts the tick at the pace on a bar's host grid, or hides it.
    public static void PlaceOnBar(Grid host, FrameworkElement tick, double? expected)
    {
        tick.Visibility = expected is null ? Visibility.Collapsed : Visibility.Visible;
        // A tick at the very end would sit in a column 0 wide: keep it just inside.
        var e = Math.Clamp(expected ?? 0, 0, 99.5);
        if (host.ColumnDefinitions.Count != 2)
        {
            host.ColumnDefinitions.Clear();
            host.ColumnDefinitions.Add(new ColumnDefinition());
            host.ColumnDefinitions.Add(new ColumnDefinition());
        }
        host.ColumnDefinitions[0].Width = new GridLength(e, GridUnitType.Star);
        host.ColumnDefinitions[1].Width = new GridLength(100 - e, GridUnitType.Star);
        ToolTipService.SetToolTip(host, expected is { } x ? Tip(x) : null);
    }

    /// Turns a ring's mark layer to the pace (clockwise from the top, as the ring fills), or hides it.
    public static void PlaceOnRing(FrameworkElement layer, RotateTransform angle, double? expected)
    {
        layer.Visibility = expected is null ? Visibility.Collapsed : Visibility.Visible;
        angle.Angle = 3.6 * Math.Clamp(expected ?? 0, 0, 100);
    }
}
