using System.Runtime.InteropServices;

namespace TokenWidget.UI;

/// A small drawing surface for pixels that live outside the window: the tray icons and the
/// taskbar label. GDI+ through its flat C API (no System.Drawing, so trimming and NativeAOT stay clean),
/// antialiased, drawing into premultiplied BGRA memory that becomes an icon or a layered window.
/// Colors are 0xAARRGGBB. One canvas per thread at a time; GDI+ objects never cross threads.
internal sealed unsafe partial class PixelCanvas : IDisposable
{
    public int Width { get; }
    public int Height { get; }
    /// Premultiplied BGRA, top-down rows, Width * Height pixels.
    public uint* Pixels { get; }

    private readonly nint _bitmap, _graphics;

    public PixelCanvas(int width, int height)
    {
        Startup();
        Width = Math.Max(1, width);
        Height = Math.Max(1, height);
        Pixels = (uint*)NativeMemory.AllocZeroed((nuint)(Width * Height * 4));
        Check(GdipCreateBitmapFromScan0(Width, Height, Width * 4, PixelFormat32bppPARGB, (nint)Pixels, out _bitmap));
        Check(GdipGetImageGraphicsContext(_bitmap, out _graphics));
        GdipSetSmoothingMode(_graphics, 4);       // AntiAlias
        GdipSetPixelOffsetMode(_graphics, 2);     // HighQuality: shapes land on pixel centers
        GdipSetTextRenderingHint(_graphics, 4);   // AntiAlias: on a transparent surface, no ClearType
    }

    /// Every pixel at once. A tiny alpha (0x01000000) keeps a layered window clickable where it looks empty.
    public void Clear(uint argb) => GdipGraphicsClear(_graphics, argb);

    public void FillRoundRect(float x, float y, float width, float height, float radius, uint argb)
    {
        if (width <= 0 || height <= 0) return;
        var path = RoundRect(x, y, width, height, radius);
        GdipCreateSolidFill(argb, out var brush);
        GdipFillPath(_graphics, brush, path);
        GdipDeleteBrush(brush);
        GdipDeletePath(path);
    }

    /// A rounded rectangle's outline, the stroke centered on its edge.
    public void StrokeRoundRect(float x, float y, float width, float height, float radius, float stroke, uint argb)
    {
        if (width <= 0 || height <= 0) return;
        var path = RoundRect(x, y, width, height, radius);
        GdipCreatePen1(argb, stroke, UnitPixel, out var pen);
        GdipDrawPath(_graphics, pen, path);
        GdipDeletePen(pen);
        GdipDeletePath(path);
    }

    private static nint RoundRect(float x, float y, float width, float height, float radius)
    {
        var d = Math.Min(radius * 2, Math.Min(width, height));
        GdipCreatePath(0, out var path);
        if (d <= 0) GdipAddPathRectangle(path, x, y, width, height);
        else
        {
            GdipAddPathArc(path, x, y, d, d, 180, 90);
            GdipAddPathArc(path, x + width - d, y, d, d, 270, 90);
            GdipAddPathArc(path, x + width - d, y + height - d, d, d, 0, 90);
            GdipAddPathArc(path, x, y + height - d, d, d, 90, 90);
            GdipClosePathFigure(path);
        }
        return path;
    }

    /// A circle's arc with round ends. Angles in degrees, 0 at three o'clock, clockwise.
    public void Arc(float cx, float cy, float radius, float stroke, float start, float sweep, uint argb)
    {
        if (Math.Abs(sweep) < 0.01f) return;
        WithPen(stroke, argb, sweep < 359.9f, pen =>
        {
            if (sweep >= 359.9f) GdipDrawEllipse(_graphics, pen, cx - radius, cy - radius, radius * 2, radius * 2);
            else GdipDrawArc(_graphics, pen, cx - radius, cy - radius, radius * 2, radius * 2, start, sweep);
        });
    }

    /// A straight line with round ends: the usage bars.
    public void Line(float x1, float y1, float x2, float y2, float stroke, uint argb) =>
        WithPen(stroke, argb, true, pen => GdipDrawLine(_graphics, pen, x1, y1, x2, y2));

    private void WithPen(float stroke, uint argb, bool roundCaps, Action<nint> draw)
    {
        GdipCreatePen1(argb, stroke, UnitPixel, out var pen);
        if (roundCaps) GdipSetPenLineCap197819(pen, 2, 2, 2);  // LineCapRound
        draw(pen);
        GdipDeletePen(pen);
    }

    /// The ink width and line height of a text in pixels.
    public (float Width, float Height) Measure(string text, float px, TextWeight weight, string? family = null)
    {
        using var font = new Font(px, weight, family);
        var layout = new RectF(0, 0, 10_000, 10_000);
        GdipMeasureString(_graphics, text, text.Length, font.Handle, in layout, font.Format, out var box, out _, out _);
        return (box.Width, box.Height);
    }

    /// Text in a box: align 0 left, 1 center, 2 right; vertically centered on the line box.
    /// family: another font than Segoe UI (the first one installed of a comma separated list).
    /// trim: a text wider than the box ends in "…" instead of running past it.
    public void Text(string text, float x, float y, float width, float height, float px, TextWeight weight, uint argb, int align = 1, string? family = null, bool trim = false)
    {
        using var font = new Font(px, weight, family);
        GdipSetStringFormatAlign(font.Format, align);
        GdipSetStringFormatLineAlign(font.Format, 1);
        if (trim)
        {
            GdipSetStringFormatFlags(font.Format, 0x1000);   // NoWrap, clipped to the box
            GdipSetStringFormatTrimming(font.Format, 3);     // EllipsisCharacter
        }
        GdipCreateSolidFill(argb, out var brush);
        var layout = new RectF(x, y, width, height);
        GdipDrawString(_graphics, text, text.Length, font.Handle, in layout, font.Format, brush);
        GdipDeleteBrush(brush);
    }

    /// An HICON for Shell_NotifyIcon (DestroyIcon it when replaced). Icons take straight alpha.
    public nint ToIcon()
    {
        GdipFlush(_graphics, 1);
        var header = new Win32.BITMAPINFOHEADER
        {
            biSize = (uint)sizeof(Win32.BITMAPINFOHEADER), biWidth = Width, biHeight = -Height, biPlanes = 1, biBitCount = 32,
        };
        var color = Win32.CreateDIBSection(0, ref header, 0, out var bits, 0, 0);
        var target = (uint*)bits;
        for (var i = 0; i < Width * Height; i++) target[i] = Straight(Pixels[i]);
        var mask = CreateBitmap(Width, Height, 1, 1, 0);
        var info = new ICONINFO { fIcon = 1, hbmMask = mask, hbmColor = color };
        var icon = CreateIconIndirect(in info);
        Win32.DeleteObject(color);
        Win32.DeleteObject(mask);
        return icon;
    }

    /// Straight RGBA bytes, for a PNG (snapshots).
    public byte[] ToRgba()
    {
        GdipFlush(_graphics, 1);
        var bytes = new byte[Width * Height * 4];
        for (var i = 0; i < Width * Height; i++)
        {
            var p = Straight(Pixels[i]);
            bytes[i * 4] = (byte)(p >> 16);
            bytes[i * 4 + 1] = (byte)(p >> 8);
            bytes[i * 4 + 2] = (byte)p;
            bytes[i * 4 + 3] = (byte)(p >> 24);
        }
        return bytes;
    }

    public void Flush() => GdipFlush(_graphics, 1);

    /// Premultiplied pixels laid over the canvas with their top left at (left, top), clipped to it.
    /// Writes memory directly: GDI+ drawing done before must be flushed first, which this does.
    public void Blend(uint[] source, int width, int height, int left, int top)
    {
        GdipFlush(_graphics, 1);
        Blend(Pixels, Width, Height, source, width, height, left, top);
    }

    /// The same, into any premultiplied BGRA buffer (the taskbar label's frame).
    public static void Blend(uint* target, int targetWidth, int targetHeight, uint[] source, int width, int height, int left, int top)
    {
        for (var y = Math.Max(0, -top); y < height && top + y < targetHeight; y++)
        {
            var row = target + (top + y) * targetWidth;
            for (var x = Math.Max(0, -left); x < width && left + x < targetWidth; x++)
            {
                var s = source[y * width + x];
                var sa = s >> 24;
                if (sa == 0) continue;
                if (sa == 255) { row[left + x] = s; continue; }
                var d = row[left + x];
                var inverse = 255 - sa;
                uint Channel(int shift) => Math.Min(255, ((s >> shift) & 0xFF) + (((d >> shift) & 0xFF) * inverse + 127) / 255);
                row[left + x] = (Channel(24) << 24) | (Channel(16) << 16) | (Channel(8) << 8) | Channel(0);
            }
        }
    }

    /// A whole canvas copied (not blended) into a premultiplied BGRA buffer with its top left at
    /// (left, top), clipped to it: the taskbar label's turns lay each account's label in its box.
    public static void Copy(uint* target, int targetWidth, int targetHeight, PixelCanvas source, int left, int top)
    {
        source.Flush();
        var from = Math.Max(0, -left);
        var to = Math.Min(source.Width, targetWidth - left);
        if (to <= from) return;
        for (var y = Math.Max(0, -top); y < source.Height && top + y < targetHeight; y++)
            Buffer.MemoryCopy(source.Pixels + y * source.Width + from, target + (top + y) * targetWidth + left + from, (to - from) * 4L, (to - from) * 4L);
    }

    /// An image file (PNG) decoded by GDI+ into premultiplied BGRA. Any thread: the GDI+ bitmap
    /// lives only inside this call.
    public static (int Width, int Height, uint[] Pixels) Decode(string path)
    {
        Startup();
        Check(GdipCreateBitmapFromFile(path, out var bitmap));
        try
        {
            Check(GdipGetImageWidth(bitmap, out var width));
            Check(GdipGetImageHeight(bitmap, out var height));
            var rect = new GpRect { Width = (int)width, Height = (int)height };
            var data = new BitmapData();
            Check(GdipBitmapLockBits(bitmap, in rect, 1 /* read */, PixelFormat32bppPARGB, ref data));
            try
            {
                var pixels = new uint[width * height];
                for (var y = 0; y < height; y++)
                    new ReadOnlySpan<uint>((byte*)data.Scan0 + y * data.Stride, (int)width).CopyTo(pixels.AsSpan(y * (int)width));
                return ((int)width, (int)height, pixels);
            }
            finally { GdipBitmapUnlockBits(bitmap, ref data); }
        }
        finally { GdipDisposeImage(bitmap); }
    }

    private static uint Straight(uint p)
    {
        var a = p >> 24;
        if (a is 0 or 255) return a == 0 ? 0 : p;
        uint Un(uint c) => Math.Min(255, (c * 255 + a / 2) / a);
        return (a << 24) | (Un((p >> 16) & 0xFF) << 16) | (Un((p >> 8) & 0xFF) << 8) | Un(p & 0xFF);
    }

    public void Dispose()
    {
        GdipDeleteGraphics(_graphics);
        GdipDisposeImage(_bitmap);
        NativeMemory.Free(Pixels);
    }

    /// A Segoe UI font and a typographic string format (no GDI+ padding around the ink).
    private sealed class Font : IDisposable
    {
        public nint Handle, Format;
        private readonly nint _family;

        public Font(float px, TextWeight weight, string? family = null)
        {
            // GDI+ sees the Semibold and Light cuts of Segoe UI as their own families.
            var (name, style) = weight switch
            {
                TextWeight.Semibold => ("Segoe UI Semibold", 0),
                TextWeight.Bold => ("Segoe UI", 1),
                _ => ("Segoe UI", 0),
            };
            var found = false;
            if (family is not null)
            {
                // Another family has its weights as styles: bold for semibold and bold.
                style = weight == TextWeight.Regular ? 0 : 1;
                foreach (var candidate in family.Split(','))
                    if (found = GdipCreateFontFamilyFromName(candidate.Trim(), 0, out _family) == 0) break;
            }
            if (!found && GdipCreateFontFamilyFromName(name, 0, out _family) != 0) GdipCreateFontFamilyFromName("Segoe UI", 0, out _family);
            GdipCreateFont(_family, px, style, UnitPixel, out Handle);
            GdipStringFormatGetGenericTypographic(out var generic);
            GdipCloneStringFormat(generic, out Format);
            GdipSetStringFormatFlags(Format, 0x4000 | 0x1000);   // NoClip, NoWrap
        }

        public void Dispose()
        {
            GdipDeleteStringFormat(Format);
            GdipDeleteFont(Handle);
            GdipDeleteFontFamily(_family);
        }
    }

    private static readonly Lock StartLock = new();
    private static bool _started;

    private static void Startup()
    {
        lock (StartLock)
        {
            if (_started) return;
            var input = new GdiplusStartupInput { GdiplusVersion = 1 };
            Check(GdiplusStartup(out _, in input, 0));
            _started = true;
        }
    }

    private static void Check(int status)
    {
        if (status != 0) throw new InvalidOperationException($"GDI+ status {status}");
    }

    private const int PixelFormat32bppPARGB = 0xE200B, UnitPixel = 2;

    [StructLayout(LayoutKind.Sequential)]
    private struct GdiplusStartupInput
    {
        public uint GdiplusVersion;
        public nint DebugEventCallback;
        public int SuppressBackgroundThread, SuppressExternalCodecs;
    }

    [StructLayout(LayoutKind.Sequential)]
    private readonly struct RectF(float x, float y, float width, float height)
    {
        public readonly float X = x, Y = y, Width = width, Height = height;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct GpRect { public int X, Y, Width, Height; }

    [StructLayout(LayoutKind.Sequential)]
    private struct BitmapData
    {
        public uint Width, Height;
        public int Stride, PixelFormat;
        public nint Scan0;
        public nuint Reserved;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ICONINFO
    {
        public int fIcon;
        public int xHotspot, yHotspot;
        public nint hbmMask, hbmColor;
    }

    [LibraryImport("gdiplus.dll")] private static partial int GdiplusStartup(out nuint token, in GdiplusStartupInput input, nint output);
    [LibraryImport("gdiplus.dll")] private static partial int GdipCreateBitmapFromScan0(int width, int height, int stride, int format, nint scan0, out nint bitmap);
    [LibraryImport("gdiplus.dll")] private static partial int GdipGetImageGraphicsContext(nint image, out nint graphics);
    [LibraryImport("gdiplus.dll")] private static partial int GdipSetSmoothingMode(nint graphics, int mode);
    [LibraryImport("gdiplus.dll")] private static partial int GdipSetPixelOffsetMode(nint graphics, int mode);
    [LibraryImport("gdiplus.dll")] private static partial int GdipSetTextRenderingHint(nint graphics, int hint);
    [LibraryImport("gdiplus.dll")] private static partial int GdipGraphicsClear(nint graphics, uint argb);
    [LibraryImport("gdiplus.dll")] private static partial int GdipFlush(nint graphics, int intention);
    [LibraryImport("gdiplus.dll")] private static partial int GdipDeleteGraphics(nint graphics);
    [LibraryImport("gdiplus.dll")] private static partial int GdipDisposeImage(nint image);
    [LibraryImport("gdiplus.dll")] private static partial int GdipCreateSolidFill(uint argb, out nint brush);
    [LibraryImport("gdiplus.dll")] private static partial int GdipDeleteBrush(nint brush);
    [LibraryImport("gdiplus.dll")] private static partial int GdipCreatePen1(uint argb, float width, int unit, out nint pen);
    [LibraryImport("gdiplus.dll")] private static partial int GdipSetPenLineCap197819(nint pen, int start, int end, int dash);
    [LibraryImport("gdiplus.dll")] private static partial int GdipDeletePen(nint pen);
    [LibraryImport("gdiplus.dll")] private static partial int GdipDrawArc(nint graphics, nint pen, float x, float y, float width, float height, float start, float sweep);
    [LibraryImport("gdiplus.dll")] private static partial int GdipDrawEllipse(nint graphics, nint pen, float x, float y, float width, float height);
    [LibraryImport("gdiplus.dll")] private static partial int GdipDrawLine(nint graphics, nint pen, float x1, float y1, float x2, float y2);
    [LibraryImport("gdiplus.dll")] private static partial int GdipCreatePath(int fillMode, out nint path);
    [LibraryImport("gdiplus.dll")] private static partial int GdipAddPathArc(nint path, float x, float y, float width, float height, float start, float sweep);
    [LibraryImport("gdiplus.dll")] private static partial int GdipClosePathFigure(nint path);
    [LibraryImport("gdiplus.dll")] private static partial int GdipAddPathRectangle(nint path, float x, float y, float width, float height);
    [LibraryImport("gdiplus.dll")] private static partial int GdipFillPath(nint graphics, nint brush, nint path);
    [LibraryImport("gdiplus.dll")] private static partial int GdipDrawPath(nint graphics, nint pen, nint path);
    [LibraryImport("gdiplus.dll")] private static partial int GdipSetStringFormatTrimming(nint format, int trimming);
    [LibraryImport("gdiplus.dll")] private static partial int GdipDeletePath(nint path);
    [LibraryImport("gdiplus.dll", StringMarshalling = StringMarshalling.Utf16)] private static partial int GdipCreateFontFamilyFromName(string name, nint collection, out nint family);
    [LibraryImport("gdiplus.dll")] private static partial int GdipDeleteFontFamily(nint family);
    [LibraryImport("gdiplus.dll")] private static partial int GdipCreateFont(nint family, float size, int style, int unit, out nint font);
    [LibraryImport("gdiplus.dll")] private static partial int GdipDeleteFont(nint font);
    [LibraryImport("gdiplus.dll")] private static partial int GdipStringFormatGetGenericTypographic(out nint format);
    [LibraryImport("gdiplus.dll")] private static partial int GdipCloneStringFormat(nint format, out nint clone);
    [LibraryImport("gdiplus.dll")] private static partial int GdipSetStringFormatFlags(nint format, int flags);
    [LibraryImport("gdiplus.dll")] private static partial int GdipSetStringFormatAlign(nint format, int align);
    [LibraryImport("gdiplus.dll")] private static partial int GdipSetStringFormatLineAlign(nint format, int align);
    [LibraryImport("gdiplus.dll")] private static partial int GdipDeleteStringFormat(nint format);
    [LibraryImport("gdiplus.dll", StringMarshalling = StringMarshalling.Utf16)] private static partial int GdipDrawString(nint graphics, string text, int length, nint font, in RectF layout, nint format, nint brush);
    [LibraryImport("gdiplus.dll", StringMarshalling = StringMarshalling.Utf16)] private static partial int GdipMeasureString(nint graphics, string text, int length, nint font, in RectF layout, nint format, out RectF box, out int codepoints, out int lines);
    [LibraryImport("gdiplus.dll", StringMarshalling = StringMarshalling.Utf16)] private static partial int GdipCreateBitmapFromFile(string path, out nint bitmap);
    [LibraryImport("gdiplus.dll")] private static partial int GdipGetImageWidth(nint image, out uint width);
    [LibraryImport("gdiplus.dll")] private static partial int GdipGetImageHeight(nint image, out uint height);
    [LibraryImport("gdiplus.dll")] private static partial int GdipBitmapLockBits(nint bitmap, in GpRect rect, uint flags, int format, ref BitmapData data);
    [LibraryImport("gdiplus.dll")] private static partial int GdipBitmapUnlockBits(nint bitmap, ref BitmapData data);
    [LibraryImport("gdi32.dll")] private static partial nint CreateBitmap(int width, int height, uint planes, uint bitsPerPixel, nint bits);
    [LibraryImport("user32.dll")] private static partial nint CreateIconIndirect(in ICONINFO info);
}

internal enum TextWeight { Regular, Semibold, Bold }
