using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using TokenWidget.Controls;
using TokenWidget.Core.Usage;
using TokenWidget.Pages;
using TokenWidget.UI;

namespace TokenWidget;

public static partial class SelfTest
{
    /// The window's widths. A narrow one takes its room from the sidebar, which shrinks to icons, never from the
    /// page: so the ring cards keep their shape and show every text whole, for calm limits, for ones that run out,
    /// and for ones not used yet.
    private static async Task CheckWidthsAsync(MainWindow window, AppModel model)
    {
        window.Show(SidebarPage.Usage.Id());
        await Task.Delay(300);
        var nav = Find<NavigationView>(window.RootElement).First();
        var settings = nav.MenuItems.OfType<NavigationViewItem>().First(i => i.Tag as string == SettingsSections.ParentId);
        var page = (FrameworkElement)nav.Content;
        var good = model.State;
        UsageState[] states =
        [
            good,
            good with { Usage = UsageParser.Parse(SeedData.Json("hot", DateTimeOffset.UtcNow)) },
            good with { Usage = UsageParser.Parse("""{"five_hour":{"utilization":0,"resets_at":null},"seven_day":{"utilization":0,"resets_at":null}}""") },
        ];
        // What the cards cut off at a width, and how tall they get.
        async Task<(List<string> Cut, double Height)> CardsAt(double width)
        {
            window.SetWidth(width);
            await Task.Delay(600);
            List<string> cut = [];
            double height = 0;
            foreach (var state in states)
            {
                model.State = state;
                await Task.Delay(200);
                foreach (var card in Find<MetricCard>(window.RootElement).Where(c => c.Visibility == Visibility.Visible))
                {
                    cut.AddRange(CutOff(card));
                    height = Math.Max(height, card.ActualHeight);
                }
            }
            model.State = good;
            return (cut, height);
        }

        var full = await CardsAt(MainWindow.DefaultWidth);
        Check("the ring cards show every text whole in the default window", nav.IsPaneOpen && full.Cut.Count == 0,
            $"sidebar open {nav.IsPaneOpen}, {string.Join(" | ", full.Cut)}");
        var frame = window.AppWindow.Size.Width / window.Scale() - nav.ActualWidth;
        var least = nav.ExpandedModeThresholdWidth - nav.OpenPaneLength;
        var named = await CardsAt(Math.Ceiling(nav.ExpandedModeThresholdWidth + frame));
        Check("the ring cards show every text whole in the narrowest window with the sidebar's names",
            nav.IsPaneOpen && page.ActualWidth < least + 4 && named.Cut.Count == 0, $"sidebar open {nav.IsPaneOpen}, page {page.ActualWidth:0} epx, {string.Join(" | ", named.Cut)}");
        var small = await CardsAt(MainWindow.SmallestWidth);
        Check("the ring cards show every text whole in the smallest window, and get no taller", small.Cut.Count == 0 && small.Height <= full.Height + 1,
            $"{small.Height:0} epx tall, {full.Height:0} in the default window, {string.Join(" | ", small.Cut)}");
        Check("in the smallest window the sidebar shrinks to icons and the page keeps its width", !nav.IsPaneOpen && page.ActualWidth > least - 2,
            $"sidebar open {nav.IsPaneOpen}, page {page.ActualWidth:0} epx of {least:0}");

        // The Settings list closes with the names and opens with them again, on the pane that shows.
        window.SetWidth(MainWindow.DefaultWidth);
        await Task.Delay(800);
        window.Show("settings-taskbar");
        await Task.Delay(500);
        window.SetWidth(MainWindow.SmallestWidth);
        await Task.Delay(800);
        var closed = !nav.IsPaneOpen && !settings.IsExpanded;
        window.SetWidth(MainWindow.DefaultWidth);
        await Task.Delay(800);
        Check("the Settings list closes with the sidebar's names and is open again with them",
            closed && nav.IsPaneOpen && settings.IsExpanded && window.ShownSettings?.Id == "settings-taskbar",
            $"closed {closed}, then sidebar open {nav.IsPaneOpen}, list open {settings.IsExpanded}");

        // Next to the icons, a pane opened from code shows without the list popping up; the sidebar then opens on it.
        window.SetWidth(MainWindow.SmallestWidth);
        await Task.Delay(800);
        window.Show("settings-accounts");
        await Task.Delay(500);
        Check("a Settings pane opened from code shows next to the icons without the list popping up",
            window.ShownSettings?.Id == "settings-accounts" && !settings.IsExpanded, $"{window.ShownSettings?.Id}, list open {settings.IsExpanded}");

        // The title bar's button opens the sidebar over the page and closes it.
        var toggle = Find<Button>(Find<TitleBar>(window.RootElement).First()).First(b => b.Name.Contains("PaneToggle", StringComparison.Ordinal));
        var room = page.ActualWidth;
        new ButtonAutomationPeer(toggle).Invoke();
        await Task.Delay(600);
        var opened = nav.IsPaneOpen && settings.IsExpanded && Math.Abs(page.ActualWidth - room) < 1;
        new ButtonAutomationPeer(toggle).Invoke();
        await Task.Delay(600);
        Check("the title bar's button opens the sidebar over the page and closes it", opened && !nav.IsPaneOpen && !settings.IsExpanded,
            $"opened {opened}, then sidebar open {nav.IsPaneOpen}, list open {settings.IsExpanded}");

        window.SetWidth(MainWindow.DefaultWidth);
        nav.IsPaneOpen = true;   // closed by its button, it stays closed in a wider window
        await Task.Delay(500);
    }

    /// The shown texts of a card that need more room than they have: trimmed, or running past its padding.
    private static IEnumerable<string> CutOff(MetricCard card)
    {
        var edge = card.ActualWidth - Space.Lg - 1;   // the padding and the border
        foreach (var text in Find<TextBlock>(card).Where(t => t.Text.Length > 0 && IsShown(t, card)))
        {
            var whole = new TextBlock { Text = text.Text, Style = text.Style, FontWeight = text.FontWeight };
            whole.Measure(new(double.PositiveInfinity, double.PositiveInfinity));
            var over = text.TransformToVisual(card).TransformPoint(default).X + whole.DesiredSize.Width - edge;
            if (over > 0.5) yield return $"{text.Text} (+{over:0} epx)";
        }
    }

    private static bool IsShown(DependencyObject element, DependencyObject root)
    {
        for (var e = element; e is not null && e != root; e = VisualTreeHelper.GetParent(e))
            if (e is UIElement { Visibility: Visibility.Collapsed }) return false;
        return true;
    }
}
