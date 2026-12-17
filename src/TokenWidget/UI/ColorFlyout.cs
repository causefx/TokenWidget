using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace TokenWidget.UI;

/// Every color button's flyout, in every Settings pane: a color picker over "Pick from screen" (Ctrl+E),
/// which hides the flyout, lets the person click any pixel on screen (Eyedropper), and opens the flyout
/// again on that color, or on the old one when they cancel. Closing the flyout applies a changed color.
public static class ColorFlyout
{
    /// The open flyout, for the snapshot and the self-test: its content holds "PickFromScreenButton".
    public static Flyout? Open { get; private set; }

    public static void Show(FrameworkElement anchor, uint start, Action<uint> apply)
    {
        var picker = new ColorPicker
        {
            Color = UsageColors.ToColor(start),
            IsAlphaEnabled = false,
            IsMoreButtonVisible = false,
            IsColorSliderVisible = true,
            IsHexInputVisible = true,
        };
        var label = new StackPanel { Orientation = Orientation.Horizontal, Spacing = Space.Sm };
        label.Children.Add(new FontIcon { Glyph = "", FontSize = 16 });
        label.Children.Add(new TextBlock { Text = "Pick from screen" });
        var drop = new Button { Name = "PickFromScreenButton", Content = label, HorizontalAlignment = HorizontalAlignment.Stretch };
        drop.KeyboardAccelerators.Add(new Microsoft.UI.Xaml.Input.KeyboardAccelerator { Key = Windows.System.VirtualKey.E, Modifiers = Windows.System.VirtualKeyModifiers.Control });
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(drop, "Pick a color from the screen");
        ToolTipService.SetToolTip(drop, "Click anywhere on screen to take its color (Ctrl+E)");
        var content = new StackPanel { Spacing = Space.Md };
        content.Children.Add(picker);
        content.Children.Add(drop);

        var flyout = new Flyout { Content = content };
        var dropping = false;
        flyout.Closed += (_, _) =>
        {
            if (Open == flyout) Open = null;
            if (dropping) return;
            var c = picker.Color;
            var picked = UsageColors.Rgb(c.R, c.G, c.B);
            if (picked != start) apply(picked);
        };
        drop.Click += async (_, _) =>
        {
            dropping = true;
            flyout.Hide();
            // The flyout fades out: wait for it, and for the next composed frame, so it is not in the picture.
            await Task.Delay(250);
            Win32.DwmFlush();
            var got = await Eyedropper.PickAsync();
            dropping = false;
            if (got is { } rgb) picker.Color = UsageColors.ToColor(rgb);
            // The overlay had the foreground: take it back, or the flyout opens behind nothing.
            Win32.ForceForeground(App.MainWindow.Handle());
            Open = flyout;
            flyout.ShowAt(anchor);
        };
        Open = flyout;
        flyout.ShowAt(anchor);
    }
}
