using Microsoft.UI.Xaml.Controls;
using TokenWidget.Core.Usage;

namespace TokenWidget.UI;

/// Clawd standing calm in a color, as an Image: the color buttons in Settings › Accounts show him
/// in his account's color rather than a plain swatch. Cropped to him: his frames leave room above
/// for the props, which would make him a speck in a button.
internal static class ClawdPicture
{
    public static void Show(Image image, uint? tint, double height, float scale)
    {
        var still = MascotArt.Clip(MascotMood.Calm).Still;
        // Where he stands in his frame, measured on the full-size frame.
        const int full = 96;
        if (MascotArt.Frame(MascotMood.Calm, still, full) is not { } big) return;
        var fullWidth = MascotArt.WidthFor(full);
        int top = full, bottom = -1, left = fullWidth, right = -1;
        for (var y = 0; y < full; y++)
        for (var x = 0; x < fullWidth; x++)
        {
            if (big[y * fullWidth + x] >> 24 <= 16) continue;
            top = Math.Min(top, y); bottom = Math.Max(bottom, y);
            left = Math.Min(left, x); right = Math.Max(right, x);
        }
        if (bottom < top) return;

        // Drawn so that his body is height epx tall, then cut out of the frame.
        var k = height * scale / (bottom - top + 1);
        var px = Math.Max(1, (int)Math.Round(full * k));
        if (MascotArt.Frame(MascotMood.Calm, still, px, tint) is not { } frame) return;
        var width = MascotArt.WidthFor(px);
        int cx = (int)Math.Floor(left * k), cy = (int)Math.Floor(top * k);
        int cw = Math.Min(width - cx, (int)Math.Ceiling((right + 1) * k) - cx), ch = Math.Min(px - cy, (int)Math.Ceiling((bottom + 1) * k) - cy);
        using var canvas = new PixelCanvas(cw, ch);
        canvas.Clear(0);
        canvas.Blend(frame, width, px, -cx, -cy);
        Pages.TaskbarSettingsPage.Show(image, canvas, scale);
    }
}
