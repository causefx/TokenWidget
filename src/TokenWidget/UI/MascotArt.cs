using System.Collections.Concurrent;
using System.Text.Json;
using TokenWidget.Core.Usage;

namespace TokenWidget.UI;

/// Clawd's frames: one sprite sheet per mood in Assets\Mascot (made by art/mascot/extract.py from
/// the Higgsfield clips), described by mascot.json. Sheets are decoded once; a frame is scaled to the
/// size asked for once and kept, so the label's animation only copies pixels. Any thread.
internal static class MascotArt
{
    private sealed record Sheet(int Width, int Height, int Columns, int Fps, Dictionary<MascotMood, (MascotClip Clip, int SheetWidth, uint[] Pixels)> Moods);

    private static readonly Lazy<Sheet?> Loaded = new(Load);
    private static readonly ConcurrentDictionary<(MascotMood, int Frame, int Height), uint[]> Scaled = new();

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

    /// One frame, premultiplied BGRA, scaled to height pixels (and WidthFor(height) wide). Null without art.
    public static uint[]? Frame(MascotMood mood, int frame, int height)
    {
        if (Loaded.Value is not { } sheet || !sheet.Moods.TryGetValue(mood, out var art) || height < 1) return null;
        frame = Math.Clamp(frame, 0, art.Clip.Frames - 1);
        return Scaled.GetOrAdd((mood, frame, height), key =>
        {
            var left = frame % sheet.Columns * sheet.Width;
            var top = frame / sheet.Columns * sheet.Height;
            return Resample(art.Pixels, art.SheetWidth, left, top, sheet.Width, sheet.Height, WidthFor(height), height);
        });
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
