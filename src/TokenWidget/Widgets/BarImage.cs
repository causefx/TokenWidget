using System.IO.Compression;

namespace TokenWidget.Widgets;

/// Draws a rounded usage bar as a PNG data URI for an Adaptive Card. The Widgets board has no
/// progress bar element; images in data URIs are what other widget providers ship.
/// Colors are mid tones that read on both the light and the dark board.
public static class BarImage
{
    public readonly record struct Rgba(byte R, byte G, byte B, byte A);

    public static readonly Rgba Track = new(128, 128, 128, 72);
    public static readonly Rgba Blue = new(76, 154, 255, 255);
    public static readonly Rgba Green = new(46, 170, 98, 255);
    public static readonly Rgba Amber = new(230, 162, 26, 255);
    public static readonly Rgba Red = new(232, 72, 77, 255);
    public static readonly Rgba Gray = new(140, 140, 150, 255);

    private static readonly Dictionary<(int, int, int, Rgba, Rgba), string> Cache = [];
    private static readonly Lock CacheLock = new();

    /// fill 0..100. Width and height in pixels (draw at 2x the size it shows). track: the empty part, Track when null.
    public static string DataUri(double fill, Rgba color, Rgba? track = null, int width = 600, int height = 16)
    {
        var under = track ?? Track;
        var key = (width, height, (int)Math.Round(Math.Clamp(fill, 0, 100) * 2), color, under);
        lock (CacheLock)
        {
            if (Cache.TryGetValue(key, out var hit)) return hit;
            var uri = "data:image/png;base64," + Convert.ToBase64String(Png(Draw(fill, color, under, width, height), width, height));
            if (Cache.Count > 512) Cache.Clear();
            Cache[key] = uri;
            return uri;
        }
    }

    /// RGBA pixels: a full-width track and a filled part, both with round ends, 4x4 supersampled.
    private static byte[] Draw(double fill, Rgba color, Rgba track, int width, int height)
    {
        var pixels = new byte[width * height * 4];
        var radius = height / 2.0;
        var filledTo = Math.Clamp(fill, 0, 100) / 100 * width;
        // A sliver below one bar height still shows as a dot, so 1 % never looks like 0 %.
        if (fill > 0 && filledTo < height) filledTo = height;
        const int ss = 4;
        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                double trackCover = 0, fillCover = 0;
                for (var sy = 0; sy < ss; sy++)
                for (var sx = 0; sx < ss; sx++)
                {
                    var px = x + (sx + 0.5) / ss;
                    var py = y + (sy + 0.5) / ss;
                    if (InCapsule(px, py, 0, width, radius)) trackCover++;
                    if (filledTo > 0 && InCapsule(px, py, 0, filledTo, radius)) fillCover++;
                }
                trackCover /= ss * ss;
                fillCover /= ss * ss;
                // The fill sits over the track: source-over, straight alpha.
                var ta = track.A / 255.0 * trackCover;
                var fa = color.A / 255.0 * fillCover;
                var a = fa + ta * (1 - fa);
                var i = (y * width + x) * 4;
                if (a <= 0) continue;
                pixels[i] = (byte)Math.Round((color.R * fa + track.R * ta * (1 - fa)) / a);
                pixels[i + 1] = (byte)Math.Round((color.G * fa + track.G * ta * (1 - fa)) / a);
                pixels[i + 2] = (byte)Math.Round((color.B * fa + track.B * ta * (1 - fa)) / a);
                pixels[i + 3] = (byte)Math.Round(a * 255);
            }
        }
        return pixels;
    }

    /// A horizontal capsule from x0 to x1, as tall as the image.
    private static bool InCapsule(double px, double py, double x0, double x1, double r)
    {
        var cx = Math.Clamp(px, x0 + r, Math.Max(x0 + r, x1 - r));
        var dx = px - cx;
        var dy = py - r;
        return px >= x0 && px <= x1 && dx * dx + dy * dy <= r * r;
    }

    internal static byte[] Png(byte[] rgba, int width, int height)
    {
        using var raw = new MemoryStream();
        using (var z = new ZLibStream(raw, CompressionLevel.SmallestSize, leaveOpen: true))
        {
            for (var y = 0; y < height; y++)
            {
                z.WriteByte(0); // filter: none
                z.Write(rgba, y * width * 4, width * 4);
            }
        }
        using var png = new MemoryStream();
        png.Write([0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A]);
        var header = new byte[13];
        WriteBigEndian(header, 0, (uint)width);
        WriteBigEndian(header, 4, (uint)height);
        header[8] = 8;  // bit depth
        header[9] = 6;  // RGBA
        Chunk(png, "IHDR", header);
        Chunk(png, "IDAT", raw.ToArray());
        Chunk(png, "IEND", []);
        return png.ToArray();
    }

    private static void Chunk(Stream s, string type, byte[] data)
    {
        var length = new byte[4];
        WriteBigEndian(length, 0, (uint)data.Length);
        s.Write(length);
        var typed = new byte[4 + data.Length];
        for (var i = 0; i < 4; i++) typed[i] = (byte)type[i];
        data.CopyTo(typed, 4);
        s.Write(typed);
        var crc = new byte[4];
        WriteBigEndian(crc, 0, Crc32(typed));
        s.Write(crc);
    }

    private static void WriteBigEndian(byte[] b, int at, uint v)
    {
        b[at] = (byte)(v >> 24); b[at + 1] = (byte)(v >> 16); b[at + 2] = (byte)(v >> 8); b[at + 3] = (byte)v;
    }

    private static readonly uint[] CrcTable = Enumerable.Range(0, 256).Select(n =>
    {
        var c = (uint)n;
        for (var k = 0; k < 8; k++) c = (c & 1) != 0 ? 0xEDB88320 ^ (c >> 1) : c >> 1;
        return c;
    }).ToArray();

    private static uint Crc32(byte[] data)
    {
        var c = 0xFFFFFFFFu;
        foreach (var b in data) c = CrcTable[(c ^ b) & 0xFF] ^ (c >> 8);
        return c ^ 0xFFFFFFFFu;
    }
}
