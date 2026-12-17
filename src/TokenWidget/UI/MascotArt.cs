using System.Collections.Concurrent;
using System.Text.Json;
using TokenWidget.Core.Usage;

namespace TokenWidget.UI;

/// Clawd's frames: one sprite sheet per mood in Assets\Mascot (made by art/mascot/extract.py from
/// the Higgsfield clips), described by mascot.json. Sheets are decoded once; a frame is scaled to the
/// size asked for once and kept, so the label's animation only copies pixels. Any thread.
///
/// Clawd can wear another color (one per account, ClawdColors): Recolor gives his coral body the
/// color's hue, keeping its shading, and leaves his eyes and his props (the red "!", the bell, sweat
/// drops, Z's, speech bubbles) as drawn.
internal static class MascotArt
{
    private sealed record Sheet(int Width, int Height, int Columns, int Fps, Dictionary<MascotMood, (MascotClip Clip, int SheetWidth, uint[] Pixels)> Moods);

    private static readonly Lazy<Sheet?> Loaded = new(Load);
    private static readonly ConcurrentDictionary<(MascotMood, int Frame, int Height, uint? Tint), uint[]> Scaled = new();

    public static string Folder => Path.Combine(AppContext.BaseDirectory, "Assets", "Mascot");

    /// Every mood's sheet is there and decodes.
    public static bool Available => Loaded.Value is not null;

    public static int Fps => Loaded.Value?.Fps ?? 12;

    /// Width over height of a frame.
    public static float Aspect => Loaded.Value is { } s ? s.Width / (float)s.Height : 1;

    public static MascotClip Clip(MascotMood mood) =>
        Loaded.Value is { } s && s.Moods.TryGetValue(mood, out var m) ? m.Clip : new MascotClip(1, 0);

    /// Width of a frame drawn this many pixels tall.
    public static int WidthFor(int height) => Math.Max(1, (int)MathF.Round(height * Aspect));

    /// One frame, premultiplied BGRA, scaled to height pixels (and WidthFor(height) wide), in Clawd's own
    /// coral or, with tint (0xRRGGBB), in that color. Null without art.
    public static uint[]? Frame(MascotMood mood, int frame, int height, uint? tint = null)
    {
        if (Loaded.Value is not { } sheet || !sheet.Moods.TryGetValue(mood, out var art) || height < 1) return null;
        frame = Math.Clamp(frame, 0, art.Clip.Frames - 1);
        return Scaled.GetOrAdd((mood, frame, height, tint), key =>
        {
            var left = frame % sheet.Columns * sheet.Width;
            var top = frame / sheet.Columns * sheet.Height;
            if (tint is not { } color) return Resample(art.Pixels, art.SheetWidth, left, top, sheet.Width, sheet.Height, WidthFor(height), height);
            // Recolored at full size, where his outline is sharp, then scaled.
            var own = new uint[sheet.Width * sheet.Height];
            for (var y = 0; y < sheet.Height; y++) Array.Copy(art.Pixels, (top + y) * art.SheetWidth + left, own, y * sheet.Width, sheet.Width);
            Recolor(own, sheet.Width, sheet.Height, color);
            return Resample(own, sheet.Width, 0, 0, sheet.Width, sheet.Height, WidthFor(height), height);
        });
    }

    /// Clawd's coral, the color the sheets draw his body in (hue, saturation, lightness).
    private const float BodyHue = 22, BodySaturation = 0.6f, BodyLightness = 0.6f;

    /// The lightness range a picked color's body is held to (his coral is 0.6).
    private const float MinLightness = 0.36f, MaxLightness = 0.72f;

    /// Gives Clawd's body the color's hue and saturation, in place, keeping each pixel's shading.
    /// Only pieces that are mostly coral change: his body with its arms, legs and motion streaks. A piece
    /// apart from him that is partly pure red or yellow (the "!" has a coral rim inside its outline) is a
    /// prop and keeps its colors, and inside him the eyes (near black), the bell and drops are out of the
    /// coral band. Premultiplied BGRA.
    internal static void Recolor(uint[] pixels, int width, int height, uint color)
    {
        var (th, ts, tl) = Hsl((color >> 16) & 0xFF, (color >> 8) & 0xFF, color & 0xFF);
        // Black, navy or white would hide his near-black eyes or blend into his white bubbles: the body
        // keeps a lightness the eyes and the props stand out from, whatever color is picked.
        tl = Math.Clamp(tl, MinLightness, MaxLightness);
        var weight = new float[pixels.Length];
        var strong = new bool[pixels.Length];
        for (var i = 0; i < pixels.Length; i++)
        {
            var p = pixels[i];
            var a = p >> 24;
            if (a == 0) continue;
            var (h, s, _) = Hsl(Straight((p >> 16) & 0xFF, a), Straight((p >> 8) & 0xFF, a), Straight(p & 0xFF, a));
            weight[i] = CoralWeight(h, s);
            strong[i] = a > 128 && s >= 0.85f && HueDistance(h, BodyHue) > 14;
        }

        // Pieces: pixels that show (alpha over 8), touching in 8 directions.
        var piece = new int[pixels.Length];
        var keep = new bool[pixels.Length + 1];
        var queue = new List<int>();
        var count = 0;
        for (var start = 0; start < pixels.Length; start++)
        {
            if (piece[start] != 0 || pixels[start] >> 24 <= 8) continue;
            var id = ++count;
            if (keep.Length <= id) Array.Resize(ref keep, id * 2);
            queue.Clear();
            queue.Add(start);
            piece[start] = id;
            int coral = 0, props = 0;
            for (var q = 0; q < queue.Count; q++)
            {
                var i = queue[q];
                if (weight[i] > 0.5f) coral++;
                if (strong[i]) props++;
                int x = i % width, y = i / width;
                for (var dy = -1; dy <= 1; dy++)
                for (var dx = -1; dx <= 1; dx++)
                {
                    int nx = x + dx, ny = y + dy;
                    if (nx < 0 || ny < 0 || nx >= width || ny >= height) continue;
                    var n = ny * width + nx;
                    if (piece[n] != 0 || pixels[n] >> 24 <= 8) continue;
                    piece[n] = id;
                    queue.Add(n);
                }
            }
            keep[id] = coral * 2 >= queue.Count && props * 10 < queue.Count;
        }

        for (var i = 0; i < pixels.Length; i++)
        {
            var w = weight[i];
            if (w <= 0 || piece[i] == 0 || !keep[piece[i]]) continue;
            var p = pixels[i];
            var a = p >> 24;
            float r = Straight((p >> 16) & 0xFF, a), g = Straight((p >> 8) & 0xFF, a), b = Straight(p & 0xFF, a);
            var (_, s, l) = Hsl(r, g, b);
            var s2 = MathF.Min(1, s * ts / BodySaturation);
            var l2 = l <= BodyLightness ? l * tl / BodyLightness : tl + (l - BodyLightness) * (1 - tl) / (1 - BodyLightness);
            var (nr, ng, nb) = Rgb(th, s2, l2);
            uint C(float from, float to) => (uint)Math.Clamp(MathF.Round((from + (to - from) * w) * a / 255f), 0, a);
            pixels[i] = (a << 24) | (C(r, nr) << 16) | (C(g, ng) << 8) | C(b, nb);
        }
    }

    /// How much a color is Clawd's coral: 1 inside the band around his hue, fading out past it; none
    /// for grays (his eyes) or for colors as saturated as the props' red and yellow.
    private static float CoralWeight(float hue, float saturation)
    {
        var d = HueDistance(hue, BodyHue);
        var byHue = d <= 20 ? 1 : MathF.Max(0, 1 - (d - 20) / 8);
        var bySaturation = saturation < 0.15f ? 0 : saturation >= 0.28f ? 1 : (saturation - 0.15f) / 0.13f;
        if (saturation > 0.92f) bySaturation *= MathF.Max(0, 1 - (saturation - 0.92f) / 0.05f);
        return byHue * bySaturation;
    }

    /// Hue (degrees), saturation and lightness (0 to 1) of a premultiplied pixel, for the self-test.
    internal static (float H, float S, float L) HslOf(uint p)
    {
        var a = p >> 24;
        return Hsl(Straight((p >> 16) & 0xFF, a), Straight((p >> 8) & 0xFF, a), Straight(p & 0xFF, a));
    }

    internal static float CoralDistance(float hue) => HueDistance(hue, BodyHue);

    private static float HueDistance(float a, float b) => MathF.Abs((a - b + 540) % 360 - 180);

    private static float Straight(uint channel, uint alpha) => alpha == 0 ? 0 : MathF.Min(255, channel * 255f / alpha);

    /// Hue in degrees, saturation and lightness 0 to 1, from 0-255 channels.
    private static (float H, float S, float L) Hsl(float r, float g, float b)
    {
        r /= 255; g /= 255; b /= 255;
        float max = MathF.Max(r, MathF.Max(g, b)), min = MathF.Min(r, MathF.Min(g, b));
        var l = (max + min) / 2;
        if (max - min < 1e-6f) return (0, 0, l);
        var d = max - min;
        var s = l > 0.5f ? d / (2 - max - min) : d / (max + min);
        var h = max == r ? (g - b) / d + (g < b ? 6 : 0) : max == g ? (b - r) / d + 2 : (r - g) / d + 4;
        return (h * 60, s, l);
    }

    /// 0-255 channels from hue in degrees, saturation and lightness 0 to 1.
    private static (float R, float G, float B) Rgb(float h, float s, float l)
    {
        if (s <= 0) return (l * 255, l * 255, l * 255);
        var q = l < 0.5f ? l * (1 + s) : l + s - l * s;
        var p = 2 * l - q;
        float Channel(float t)
        {
            t = (t % 1 + 1) % 1;
            return 255 * (t < 1 / 6f ? p + (q - p) * 6 * t : t < 0.5f ? q : t < 2 / 3f ? p + (q - p) * (2 / 3f - t) * 6 : p);
        }
        var hue = h / 360;
        return (Channel(hue + 1 / 3f), Channel(hue), Channel(hue - 1 / 3f));
    }

    private static Sheet? Load()
    {
        try
        {
            using var meta = JsonDocument.Parse(File.ReadAllText(Path.Combine(Folder, "mascot.json")));
            var root = meta.RootElement;
            int width = root.GetProperty("width").GetInt32(), height = root.GetProperty("height").GetInt32();
            var moods = new Dictionary<MascotMood, (MascotClip, int, uint[])>();
            foreach (var mood in Enum.GetValues<MascotMood>())
            {
                var name = mood.ToString().ToLowerInvariant();
                var state = root.GetProperty("states").GetProperty(name);
                var (sheetWidth, _, pixels) = PixelCanvas.Decode(Path.Combine(Folder, $"{name}.png"));
                moods[mood] = (new MascotClip(state.GetProperty("frames").GetInt32(), state.GetProperty("still").GetInt32()), sheetWidth, pixels);
            }
            return new Sheet(width, height, root.GetProperty("columns").GetInt32(), root.GetProperty("fps").GetInt32(), moods);
        }
        catch (Exception e)
        {
            AgentLog.Line($"MASCOT art not loaded: {e.Message}");
            return null;
        }
    }

    /// Area-weighted resampling of premultiplied pixels: each target pixel averages the source area
    /// it covers, so a downscale keeps Clawd's edges soft and his eyes dark instead of dropping pixels.
    private static uint[] Resample(uint[] source, int stride, int left, int top, int width, int height, int targetWidth, int targetHeight)
    {
        var columns = Weights(width, targetWidth);
        var rows = Weights(height, targetHeight);
        var result = new uint[targetWidth * targetHeight];
        Span<float> sum = stackalloc float[4];
        for (var ty = 0; ty < targetHeight; ty++)
        for (var tx = 0; tx < targetWidth; tx++)
        {
            sum.Clear();
            float total = 0;
            foreach (var (sy, wy) in rows[ty])
            foreach (var (sx, wx) in columns[tx])
            {
                var p = source[(top + sy) * stride + left + sx];
                var w = wx * wy;
                sum[0] += (p >> 24) * w;
                sum[1] += ((p >> 16) & 0xFF) * w;
                sum[2] += ((p >> 8) & 0xFF) * w;
                sum[3] += (p & 0xFF) * w;
                total += w;
            }
            uint C(float v) => (uint)Math.Clamp(MathF.Round(v / total), 0, 255);
            var a = C(sum[0]);
            // Premultiplied: no channel may pass alpha.
            result[ty * targetWidth + tx] = (a << 24) | (Math.Min(a, C(sum[1])) << 16) | (Math.Min(a, C(sum[2])) << 8) | Math.Min(a, C(sum[3]));
        }
        return result;
    }

    /// For each target pixel along one axis, the source pixels it covers and by how much.
    private static List<(int Index, float Weight)>[] Weights(int source, int target)
    {
        var lists = new List<(int, float)>[target];
        var step = source / (float)target;
        for (var t = 0; t < target; t++)
        {
            float from = t * step, to = from + step;
            var list = new List<(int, float)>();
            for (var s = (int)MathF.Floor(from); s < Math.Min(source, (int)MathF.Ceiling(to)); s++)
            {
                var w = MathF.Min(to, s + 1) - MathF.Max(from, s);
                if (w > 0) list.Add((s, w));
            }
            if (list.Count == 0) list.Add((Math.Min(source - 1, (int)from), 1));
            lists[t] = list;
        }
        return lists;
    }
}
