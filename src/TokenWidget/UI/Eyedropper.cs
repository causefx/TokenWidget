using System.Runtime.InteropServices;

namespace TokenWidget.UI;

/// Picks a color from anywhere on screen. The screen is frozen first (one GDI copy of every display,
/// in physical pixels), then shown full screen with a loupe that follows the pointer, so the picker is
/// never in its own picture and the screen holds still while the person aims. Click (on release) or
/// Enter picks; Escape, a right-click, or switching away cancels. Arrow keys move one pixel (Shift: ten).
/// Runs on its own thread with its own message loop; one pick at a time.
internal static unsafe partial class Eyedropper
{
    /// A copy of part of the screen: top-down BGRA from (X, Y), selected into a memory DC for drawing.
    internal sealed class Frozen : IDisposable
    {
        public int X { get; }
        public int Y { get; }
        public int Width { get; }
        public int Height { get; }
        public nint Dc { get; }
        private readonly nint _bitmap, _old;
        private readonly uint* _bits;

        public Frozen(int x, int y, int width, int height)
        {
            (X, Y, Width, Height) = (x, y, width, height);
            var header = new Win32.BITMAPINFOHEADER
            {
                biSize = (uint)sizeof(Win32.BITMAPINFOHEADER),
                biWidth = width,
                biHeight = -height,   // top-down rows
                biPlanes = 1,
                biBitCount = 32,
            };
            var screen = Win32.GetDC(0);
            try
            {
                Dc = Win32.CreateCompatibleDC(screen);
                _bitmap = Win32.CreateDIBSection(screen, ref header, 0, out var bits, 0, 0);
                if (_bitmap == 0) throw new InvalidOperationException("CreateDIBSection failed");
                _bits = (uint*)bits;
                _old = Win32.SelectObject(Dc, _bitmap);
            }
            finally { Win32.ReleaseDC(0, screen); }
        }

        /// The screen as it is now, every display at once. CAPTUREBLT keeps menus and tooltips.
        public static Frozen Screen(int x, int y, int width, int height)
        {
            var frozen = new Frozen(x, y, width, height);
            var screen = Win32.GetDC(0);
            try
            {
                if (!BitBlt(frozen.Dc, 0, 0, width, height, screen, x, y, SRCCOPY | CAPTUREBLT))
                {
                    frozen.Dispose();
                    throw new InvalidOperationException("BitBlt failed");
                }
            }
            finally { Win32.ReleaseDC(0, screen); }
            return frozen;
        }

        /// 0xRRGGBB at a screen point, or null outside the copy. The DIB holds B, G, R, A.
        public uint? ColorAt(int screenX, int screenY)
        {
            int x = screenX - X, y = screenY - Y;
            if (x < 0 || y < 0 || x >= Width || y >= Height) return null;
            return _bits[y * Width + x] & 0xFFFFFFu;
        }

        /// Sets a pixel (0xRRGGBB): sample images for the snapshot and the self-test.
        public void Set(int x, int y, uint rgb) => _bits[y * Width + x] = 0xFF000000u | rgb;

        /// The pixels as RGBA, opaque: for a PNG.
        public byte[] ToRgba()
        {
            var rgba = new byte[Width * Height * 4];
            for (var i = 0; i < Width * Height; i++)
            {
                var p = _bits[i];
                rgba[i * 4] = (byte)(p >> 16);
                rgba[i * 4 + 1] = (byte)(p >> 8);
                rgba[i * 4 + 2] = (byte)p;
                rgba[i * 4 + 3] = 255;
            }
            return rgba;
        }

        public void Dispose()
        {
            Win32.SelectObject(Dc, _old);
            Win32.DeleteObject(_bitmap);
            Win32.DeleteDC(Dc);
        }
    }

    /// Every display together, in physical pixels. The origin is negative when a display sits left of or above the main one.
    public static (int X, int Y, int Width, int Height) VirtualScreen() =>
        (GetSystemMetrics(76), GetSystemMetrics(77), GetSystemMetrics(78), GetSystemMetrics(79));

    // The loupe, in epx at 100 %: Cells x Cells screen pixels, each Cell epx wide, over a label.
    private const int Cells = 11, Cell = 16, LabelHeight = 48, Offset = 24;

    /// Where the loupe and its label go for a pointer at (px, py), all in the frozen image's pixels:
    /// below right of the pointer, flipped to stay inside the display (bounds) the pointer is on.
    public static Win32.RECT PanelAt(int px, int py, float scale, Win32.RECT bounds)
    {
        var cell = Math.Max(1, (int)MathF.Round(Cell * scale));
        var width = Cells * cell;
        var height = width + (int)MathF.Round(LabelHeight * scale);
        var offset = (int)MathF.Round(Offset * scale);
        var x = px + offset + width <= bounds.Right ? px + offset : px - offset - width;
        var y = py + offset + height <= bounds.Bottom ? py + offset : py - offset - height;
        x = Math.Clamp(x, bounds.Left, Math.Max(bounds.Left, bounds.Right - width));
        y = Math.Clamp(y, bounds.Top, Math.Max(bounds.Top, bounds.Bottom - height));
        return new Win32.RECT { Left = x, Top = y, Right = x + width, Bottom = y + height };
    }

    /// Draws the loupe for a pointer at (px, py) of the frozen image onto dc, whose coordinates are the image's.
    public static void DrawPanel(nint dc, Frozen frozen, int px, int py, float scale, Win32.RECT bounds, string hint)
    {
        var panel = PanelAt(px, py, scale, bounds);
        var cell = Math.Max(1, (int)MathF.Round(Cell * scale));
        var size = Cells * cell;
        var color = frozen.ColorAt(frozen.X + px, frozen.Y + py) ?? 0;

        // The label's dark plate, then the zoomed pixels, nearest neighbor; black where the screen ends.
        Fill(dc, panel, 0x202020);
        var zoom = new Win32.RECT { Left = panel.Left, Top = panel.Top, Right = panel.Left + size, Bottom = panel.Top + size };
        Fill(dc, zoom, 0x000000);
        int sx0 = Math.Max(0, px - Cells / 2), sy0 = Math.Max(0, py - Cells / 2);
        int sx1 = Math.Min(frozen.Width, px + Cells / 2 + 1), sy1 = Math.Min(frozen.Height, py + Cells / 2 + 1);
        if (sx1 > sx0 && sy1 > sy0)
        {
            SetStretchBltMode(dc, 3 /* COLORONCOLOR */);
            StretchBlt(dc, zoom.Left + (sx0 - (px - Cells / 2)) * cell, zoom.Top + (sy0 - (py - Cells / 2)) * cell, (sx1 - sx0) * cell, (sy1 - sy0) * cell,
                frozen.Dc, sx0, sy0, sx1 - sx0, sy1 - sy0, SRCCOPY);
        }
        // The pixel that will be picked: a black frame with a white one inside reads on any color.
        var line = Math.Max(1, (int)MathF.Round(scale));
        var middle = new Win32.RECT { Left = zoom.Left + Cells / 2 * cell, Top = zoom.Top + Cells / 2 * cell };
        middle.Right = middle.Left + cell;
        middle.Bottom = middle.Top + cell;
        Frame(dc, middle, 0x000000, line);
        Frame(dc, Inset(middle, line), 0xFFFFFF, line);

        // Swatch, "#RRGGBB", and the hint under the loupe.
        var pad = (int)MathF.Round(8 * scale);
        var swatchSize = (int)MathF.Round(16 * scale);
        var labelTop = zoom.Bottom;
        var swatch = new Win32.RECT { Left = panel.Left + pad, Top = labelTop + pad, Right = panel.Left + pad + swatchSize, Bottom = labelTop + pad + swatchSize };
        Fill(dc, swatch, color);
        Frame(dc, swatch, 0x808080, line);
        Text(dc, UsageColors.Hex(color), swatch.Right + pad, swatch.Top + swatchSize / 2, (int)MathF.Round(14 * scale), 600, 0xFFFFFF, centerY: true);
        Text(dc, hint, panel.Left + pad, labelTop + pad + swatchSize + (int)MathF.Round(4 * scale), (int)MathF.Round(12 * scale), 400, 0xC8C8C8, centerY: false);
        Frame(dc, panel, 0x707070, line);
    }

    public const string Hint = "Click to pick, Esc to cancel";

    /// A sample "screen" (stripes and a gradient) with the loupe at 100 % in the middle, at 150 %, and
    /// pushed against the bottom-right corner, as RGBA. The snapshot writes it; the self-test reads it.
    internal static (byte[] Rgba, int Width, int Height, Frozen Sample, (int X, int Y, float Scale)[] Pointers) PreviewSheet()
    {
        const int w = 1100, h = 420;
        var sample = new Frozen(0, 0, w, h);
        for (var y = 0; y < h; y++)
        for (var x = 0; x < w; x++)
        {
            var stripe = (x / 6 + y / 6) % 2 == 0;
            var rgb = x < 300 ? (stripe ? 0x3A2B1Cu : 0xE8D5B0u) : UsageColors.Mix(0x0F6CBDu, 0xC42B1Cu, (double)x / w) ^ (stripe ? 0x000000u : 0x101010u);
            sample.Set(x, y, rgb);
        }
        (int X, int Y, float Scale)[] pointers = [(150, 120, 1f), (450, 60, 1.5f), (1090, 410, 1f)];
        using var target = new Frozen(0, 0, w, h);
        BitBlt(target.Dc, 0, 0, w, h, sample.Dc, 0, 0, SRCCOPY);
        var bounds = new Win32.RECT { Right = w, Bottom = h };
        foreach (var (x, y, scale) in pointers) DrawPanel(target.Dc, sample, x, y, scale, bounds, Hint);
        GdiFlush();
        return (target.ToRgba(), w, h, sample, pointers);
    }

    /// The color drawn at a point of a preview sheet (RGBA), 0xRRGGBB.
    internal static uint At(byte[] rgba, int width, int x, int y)
    {
        var i = (y * width + x) * 4;
        return ((uint)rgba[i] << 16) | ((uint)rgba[i + 1] << 8) | rgba[i + 2];
    }

    private static int _busy;
    private static Session? _session;

    private sealed class Session
    {
        public required Frozen Frozen { get; init; }
        public nint Window;
        public int Px, Py;          // pointer, in the frozen image's pixels
        public Win32.RECT Shown;    // the panel's rect last painted
        public bool Down, Done, Active;
        public uint? Result;
    }

    /// Freezes the screen, lets the person pick, and returns 0xRRGGBB, or null when they cancel.
    /// Hide the app's own flyouts first: whatever is on screen now is what they pick from.
    public static Task<uint?> PickAsync()
    {
        if (Interlocked.Exchange(ref _busy, 1) == 1) return Task.FromResult<uint?>(null);
        var done = new TaskCompletionSource<uint?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            uint? result = null;
            try { result = Run(); }
            catch (Exception e) { AgentLog.Line($"Eyedropper failed: {e.Message}"); }
            finally
            {
                _session = null;
                Volatile.Write(ref _busy, 0);
                done.TrySetResult(result);
            }
        }) { IsBackground = true, Name = "Eyedropper" };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        return done.Task;
    }

    private static ushort _atom;

    private static uint? Run()
    {
        var (x, y, w, h) = VirtualScreen();
        using var frozen = Frozen.Screen(x, y, w, h);
        var session = new Session { Frozen = frozen };
        _session = session;
        var instance = GetModuleHandleW(null);
        if (_atom == 0)
        {
            fixed (char* name = "TokenWidgetEyedropper")
            {
                var wc = new WNDCLASSEXW
                {
                    cbSize = (uint)sizeof(WNDCLASSEXW),
                    lpfnWndProc = &WndProc,
                    hInstance = instance,
                    hCursor = LoadCursorW(0, 32515 /* IDC_CROSS */),
                    lpszClassName = name,
                };
                _atom = RegisterClassExW(in wc);
            }
        }
        if (GetCursorPos(out var at)) (session.Px, session.Py) = (at.X - x, at.Y - y);
        fixed (char* title = "Pick a color")
            session.Window = CreateWindowExW(WS_EX_TOPMOST | WS_EX_TOOLWINDOW, _atom, title, WS_POPUP, x, y, w, h, 0, 0, instance, 0);
        if (session.Window == 0) throw new InvalidOperationException($"CreateWindowEx failed: {Marshal.GetLastPInvokeError()}");
        try
        {
            ShowWindow(session.Window, 5 /* SW_SHOW */);
            Win32.ForceForeground(session.Window);
            SetFocus(session.Window);
            MSG msg;
            while (!session.Done && GetMessageW(&msg, 0, 0, 0) > 0)
            {
                TranslateMessage(&msg);
                DispatchMessageW(&msg);
            }
        }
        finally
        {
            if (IsWindow(session.Window)) DestroyWindow(session.Window);
        }
        return session.Result;
    }

    private static void Finish(Session s, uint? result)
    {
        if (s.Done) return;
        s.Result = result;
        s.Done = true;
        if (GetCapture() == s.Window) ReleaseCapture();
        DestroyWindow(s.Window);
    }

    /// The pointer moved: repaint where the loupe was and where it goes.
    private static void Move(Session s)
    {
        if (!GetCursorPos(out var at)) return;
        s.Px = at.X - s.Frozen.X;
        s.Py = at.Y - s.Frozen.Y;
        var old = s.Shown;
        InvalidateRect(s.Window, &old, false);
        var (bounds, scale) = Display(s);
        var next = PanelAt(s.Px, s.Py, scale, bounds);
        InvalidateRect(s.Window, &next, false);
    }

    /// The display the pointer is on, in the frozen image's pixels, and its scale: the overlay spans
    /// every display, so the loupe takes the size of the one under the pointer, not the window's.
    private static (Win32.RECT Bounds, float Scale) Display(Session s)
    {
        var monitor = MonitorFromPoint(new POINT { X = s.Px + s.Frozen.X, Y = s.Py + s.Frozen.Y }, 2 /* MONITOR_DEFAULTTONEAREST */);
        var info = new MONITORINFO { cbSize = (uint)sizeof(MONITORINFO) };
        if (monitor == 0 || !GetMonitorInfoW(monitor, ref info)) return (new Win32.RECT { Right = s.Frozen.Width, Bottom = s.Frozen.Height }, 1f);
        var scale = GetDpiForMonitor(monitor, 0 /* MDT_EFFECTIVE_DPI */, out var dpi, out _) == 0 && dpi >= 96 ? dpi / 96f : 1f;
        var r = info.rcMonitor;
        return (new Win32.RECT { Left = r.Left - s.Frozen.X, Top = r.Top - s.Frozen.Y, Right = r.Right - s.Frozen.X, Bottom = r.Bottom - s.Frozen.Y }, scale);
    }

    private static void Paint(Session s)
    {
        PAINTSTRUCT ps;
        var hdc = BeginPaint(s.Window, &ps);
        try
        {
            var r = ps.rcPaint;
            if (r.Width <= 0 || r.Height <= 0) return;
            // Compose in a buffer the size of the dirty part, in the frozen image's coordinates, then copy once: no flicker.
            var buffer = Win32.CreateCompatibleDC(hdc);
            var bitmap = CreateCompatibleBitmap(hdc, r.Width, r.Height);
            var old = Win32.SelectObject(buffer, bitmap);
            SetViewportOrgEx(buffer, -r.Left, -r.Top, 0);
            BitBlt(buffer, r.Left, r.Top, r.Width, r.Height, s.Frozen.Dc, r.Left, r.Top, SRCCOPY);
            var (bounds, scale) = Display(s);
            DrawPanel(buffer, s.Frozen, s.Px, s.Py, scale, bounds, Hint);
            s.Shown = PanelAt(s.Px, s.Py, scale, bounds);
            BitBlt(hdc, r.Left, r.Top, r.Width, r.Height, buffer, r.Left, r.Top, SRCCOPY);
            Win32.SelectObject(buffer, old);
            Win32.DeleteObject(bitmap);
            Win32.DeleteDC(buffer);
        }
        finally { EndPaint(s.Window, &ps); }
    }

    [UnmanagedCallersOnly]
    private static nint WndProc(nint hwnd, uint message, nint wParam, nint lParam)
    {
        // An exception that leaves this method ends the process: catch everything, and cancel.
        try
        {
            if (_session is { } s && s.Window == hwnd && !s.Done)
            {
                switch (message)
                {
                    case 0x0014: return 1;                                  // WM_ERASEBKGND: the paint covers it
                    case 0x000F: Paint(s); return 0;                        // WM_PAINT
                    case 0x0200: Move(s); return 0;                         // WM_MOUSEMOVE
                    case 0x0201: s.Down = true; SetCapture(hwnd); return 0; // WM_LBUTTONDOWN
                    case 0x0202:                                            // WM_LBUTTONUP: pick on release, so it never lands on the app below
                        if (s.Down) { Move(s); Finish(s, s.Frozen.ColorAt(s.Px + s.Frozen.X, s.Py + s.Frozen.Y)); }
                        return 0;
                    case 0x0204: return 0;                                  // WM_RBUTTONDOWN: cancel on release instead
                    case 0x0205: Finish(s, null); return 0;                 // WM_RBUTTONUP
                    case 0x001F: Finish(s, null); return 0;                 // WM_CANCELMODE
                    case 0x0006:                                            // WM_ACTIVATE: switching away cancels, once it was in front
                        if ((wParam & 0xFFFF) != 0) s.Active = true;
                        else if (s.Active) Finish(s, null);
                        return 0;
                    case 0x02E0: return 0;                                  // WM_DPICHANGED: keep covering every display
                    case 0x0100:                                            // WM_KEYDOWN
                    {
                        var step = (GetKeyState(0x10) & 0x8000) != 0 ? 10 : 1;
                        switch ((int)wParam)
                        {
                            case 0x1B: Finish(s, null); return 0;          // Escape
                            case 0x0D or 0x20: Move(s); Finish(s, s.Frozen.ColorAt(s.Px + s.Frozen.X, s.Py + s.Frozen.Y)); return 0;
                            case 0x25 or 0x26 or 0x27 or 0x28:
                                if (GetCursorPos(out var p))
                                {
                                    var (dx, dy) = (int)wParam switch { 0x25 => (-step, 0), 0x27 => (step, 0), 0x26 => (0, -step), _ => (0, step) };
                                    SetCursorPos(p.X + dx, p.Y + dy);
                                    Move(s);
                                }
                                return 0;
                        }
                        break;
                    }
                }
            }
            if (message == 0x0002 /* WM_DESTROY */ && _session is { } ended && ended.Window == hwnd)
            {
                ended.Done = true;
                PostQuitMessage(0);
                return 0;
            }
        }
        catch (Exception e)
        {
            AgentLog.Line($"Eyedropper message failed: {e.Message}");
            if (_session is { } broken && broken.Window == hwnd) { broken.Done = true; DestroyWindow(hwnd); }
        }
        return DefWindowProcW(hwnd, message, wParam, lParam);
    }

    private static Win32.RECT Inset(Win32.RECT r, int by) => new() { Left = r.Left + by, Top = r.Top + by, Right = r.Right - by, Bottom = r.Bottom - by };

    /// GDI colors are 0x00BBGGRR.
    private static uint ColorRef(uint rgb) => ((rgb & 0xFF) << 16) | (rgb & 0xFF00) | ((rgb >> 16) & 0xFF);

    private static void Fill(nint dc, Win32.RECT r, uint rgb)
    {
        var brush = CreateSolidBrush(ColorRef(rgb));
        FillRect(dc, &r, brush);
        Win32.DeleteObject(brush);
    }

    /// A border `width` pixels thick just inside r.
    private static void Frame(nint dc, Win32.RECT r, uint rgb, int width)
    {
        Fill(dc, new Win32.RECT { Left = r.Left, Top = r.Top, Right = r.Right, Bottom = r.Top + width }, rgb);
        Fill(dc, new Win32.RECT { Left = r.Left, Top = r.Bottom - width, Right = r.Right, Bottom = r.Bottom }, rgb);
        Fill(dc, new Win32.RECT { Left = r.Left, Top = r.Top, Right = r.Left + width, Bottom = r.Bottom }, rgb);
        Fill(dc, new Win32.RECT { Left = r.Right - width, Top = r.Top, Right = r.Right, Bottom = r.Bottom }, rgb);
    }

    private static void Text(nint dc, string text, int x, int y, int px, int weight, uint rgb, bool centerY)
    {
        fixed (char* face = "Segoe UI")
        {
            var font = CreateFontW(-px, 0, 0, 0, weight, 0, 0, 0, 1 /* DEFAULT_CHARSET */, 0, 0, 5 /* CLEARTYPE_QUALITY */, 0, face);
            var old = Win32.SelectObject(dc, font);
            SetBkMode(dc, 1 /* TRANSPARENT */);
            SetTextColor(dc, ColorRef(rgb));
            SetTextAlign(dc, centerY ? 0x18u /* TA_BASELINE */ : 0u /* TA_TOP */);
            fixed (char* chars = text)
                TextOutW(dc, x, centerY ? y + px * 35 / 100 : y, chars, text.Length);
            Win32.SelectObject(dc, old);
            Win32.DeleteObject(font);
        }
    }

    private const uint SRCCOPY = 0x00CC0020, CAPTUREBLT = 0x40000000;
    private const uint WS_POPUP = 0x80000000, WS_EX_TOPMOST = 0x8, WS_EX_TOOLWINDOW = 0x80;

    [StructLayout(LayoutKind.Sequential)] private struct POINT { public int X, Y; }
    [StructLayout(LayoutKind.Sequential)] private struct MSG { public nint hwnd; public uint message; public nint wParam, lParam; public uint time; public POINT pt; public uint lPrivate; }
    [StructLayout(LayoutKind.Sequential)] private struct MONITORINFO { public uint cbSize; public Win32.RECT rcMonitor, rcWork; public uint dwFlags; }
    [StructLayout(LayoutKind.Sequential)] private struct PAINTSTRUCT { public nint hdc; public int fErase; public Win32.RECT rcPaint; public int fRestore, fIncUpdate; public fixed byte rgbReserved[32]; }

    [StructLayout(LayoutKind.Sequential)]
    private struct WNDCLASSEXW
    {
        public uint cbSize, style;
        public delegate* unmanaged<nint, uint, nint, nint, nint> lpfnWndProc;
        public int cbClsExtra, cbWndExtra;
        public nint hInstance, hIcon, hCursor, hbrBackground;
        public char* lpszMenuName, lpszClassName;
        public nint hIconSm;
    }

    [LibraryImport("user32.dll")] private static partial int GetSystemMetrics(int index);
    [LibraryImport("gdi32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool BitBlt(nint dest, int x, int y, int w, int h, nint source, int sx, int sy, uint rop);
    [LibraryImport("gdi32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool StretchBlt(nint dest, int x, int y, int w, int h, nint source, int sx, int sy, int sw, int sh, uint rop);
    [LibraryImport("gdi32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool GdiFlush();
    [LibraryImport("gdi32.dll")] private static partial int SetStretchBltMode(nint dc, int mode);
    [LibraryImport("gdi32.dll")] private static partial nint CreateCompatibleBitmap(nint dc, int w, int h);
    [LibraryImport("gdi32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool SetViewportOrgEx(nint dc, int x, int y, nint old);
    [LibraryImport("gdi32.dll")] private static partial nint CreateSolidBrush(uint colorRef);
    [LibraryImport("gdi32.dll")] private static partial nint CreateFontW(int height, int width, int escapement, int orientation, int weight, uint italic, uint underline, uint strikeOut, uint charSet, uint outPrecision, uint clipPrecision, uint quality, uint pitchAndFamily, char* face);
    [LibraryImport("gdi32.dll")] private static partial int SetBkMode(nint dc, int mode);
    [LibraryImport("gdi32.dll")] private static partial uint SetTextColor(nint dc, uint colorRef);
    [LibraryImport("gdi32.dll")] private static partial uint SetTextAlign(nint dc, uint align);
    [LibraryImport("gdi32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool TextOutW(nint dc, int x, int y, char* text, int length);
    [LibraryImport("user32.dll")] private static partial int FillRect(nint dc, Win32.RECT* rect, nint brush);
    [LibraryImport("kernel32.dll", StringMarshalling = StringMarshalling.Utf16)] private static partial nint GetModuleHandleW(string? name);
    [LibraryImport("user32.dll")] private static partial ushort RegisterClassExW(in WNDCLASSEXW wc);
    [LibraryImport("user32.dll")] private static partial nint LoadCursorW(nint instance, nint name);
    [LibraryImport("user32.dll", SetLastError = true)] private static partial nint CreateWindowExW(uint exStyle, nint className, char* title, uint style, int x, int y, int w, int h, nint parent, nint menu, nint instance, nint param);
    [LibraryImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool ShowWindow(nint hwnd, int command);
    [LibraryImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool DestroyWindow(nint hwnd);
    [LibraryImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool IsWindow(nint hwnd);
    [LibraryImport("user32.dll")] private static partial nint SetFocus(nint hwnd);
    [LibraryImport("user32.dll")] private static partial int GetMessageW(MSG* msg, nint hwnd, uint min, uint max);
    [LibraryImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool TranslateMessage(MSG* msg);
    [LibraryImport("user32.dll")] private static partial nint DispatchMessageW(MSG* msg);
    [LibraryImport("user32.dll")] private static partial void PostQuitMessage(int code);
    [LibraryImport("user32.dll")] private static partial nint DefWindowProcW(nint hwnd, uint message, nint wParam, nint lParam);
    [LibraryImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool GetCursorPos(out POINT point);
    [LibraryImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool SetCursorPos(int x, int y);
    [LibraryImport("user32.dll")] private static partial short GetKeyState(int key);
    [LibraryImport("user32.dll")] private static partial nint SetCapture(nint hwnd);
    [LibraryImport("user32.dll")] private static partial nint GetCapture();
    [LibraryImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool ReleaseCapture();
    [LibraryImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool InvalidateRect(nint hwnd, Win32.RECT* rect, [MarshalAs(UnmanagedType.Bool)] bool erase);
    [LibraryImport("user32.dll")] private static partial nint BeginPaint(nint hwnd, PAINTSTRUCT* paint);
    [LibraryImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool EndPaint(nint hwnd, PAINTSTRUCT* paint);
    [LibraryImport("shcore.dll")] private static partial int GetDpiForMonitor(nint monitor, int type, out uint dpiX, out uint dpiY);
    [LibraryImport("user32.dll")] private static partial nint MonitorFromPoint(POINT point, uint flags);
    [LibraryImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool GetMonitorInfoW(nint monitor, ref MONITORINFO info);
}
