using System.Diagnostics;
using System.Runtime.InteropServices;
using TokenWidget.Core.Activity;

namespace TokenWidget.UI;

/// The agent watchers on screen: a strip of small colored bars at the edge of the main display, one
/// per live Claude Code session, that opens into cards under the pointer (TokenEater's overlay).
/// A click on a card jumps to its session, a right click opens its menu, a drag moves the strip up
/// or down.
///
/// A borderless layered window above everything, never activated. Windows lets clicks through a
/// layered window wherever its pixels are fully transparent, so the strip takes the pointer only
/// where it draws: the bars and a thin zone by the edge while closed, the cards once open.
/// It lives on its own thread, which only draws, so a busy UI thread never makes it stutter. It hides
/// when no session runs and while an app is full screen, and it never exists in test runs.
///
/// A timer runs only while something moves: the cards opening or closing, the glow of a session at
/// work, the nudge of one that just finished. At rest with idle sessions it draws nothing.
internal sealed unsafe partial class WatcherOverlay : IDisposable
{
    /// OffsetEpx: how far the strip was dragged from the middle of the screen.
    public sealed record Content(IReadOnlyList<WatcherCard> Cards, WatcherLook Look, int OffsetEpx)
    {
        /// What it draws, so the same sessions in the same states redraw nothing.
        public string Key => string.Join("\n", Cards.Select(c =>
            $"{c.Session.Id}|{c.Session.State}|{c.Session.GitBranch}|{c.Session.UserName}|{c.Session.Title}|{c.Session.ProjectPath}|{c.Session.ContextTokens}|{c.Session.ContextMax}|{c.Session.Source}|{c.AccountColor}|{string.Join(',', c.Session.Subagents)}")) + $"\n{Look}";
    }

    private static WatcherOverlay? _live;          // one overlay per process; the window procedure finds it here
    private readonly Thread _thread;
    private readonly ManualResetEventSlim _ready = new();
    private Content? _content;
    private nint _hwnd;

    // Everything below belongs to the overlay's thread.
    private IReadOnlyList<WatcherCard> _cards = [];
    private WatcherLook _look = WatcherLook.Default;
    private string _key = "";
    private float _dpi = 1;
    private int _x, _y, _width, _height, _offset;
    private Win32.RECT _work;
    private bool _shown, _hover, _open, _animating;
    private Win32.POINT _pointer;                  // in the window
    private bool _pressed, _dragging;
    private Win32.POINT _pressAt;                  // on the screen
    private int _pressOffset;
    private string? _menuFor;
    private readonly Dictionary<string, float> _proximity = [];
    private readonly Dictionary<string, SessionState> _states = [];
    private readonly HashSet<string> _nudging = [];
    private WatcherBox[] _rects = [];
    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private double _lastStep;
    private PixelCanvas? _canvas;
    private nint _dibDc, _dibBitmap, _dibOld;
    private uint* _dibBits;

    /// A click on a session's card. Runs on the overlay's thread.
    public Action<WatchedSession>? Jump { get; set; }

    /// A right click on a session's card, at a screen point. Call MenuClosed when the menu is gone:
    /// the cards hold still until then.
    public Action<WatchedSession, int, int>? Menu { get; set; }

    /// The strip was dragged: its new distance from the middle of the screen, in epx.
    public Action<int>? Moved { get; set; }

    public WatcherOverlay()
    {
        _live = this;
        _thread = new Thread(Run) { IsBackground = true, Name = "Agent watchers" };
        _thread.SetApartmentState(ApartmentState.STA);
        _thread.Start();
        _ready.Wait(TimeSpan.FromSeconds(5));
    }

    /// What to show; null or no cards hides the strip. Any thread.
    public void Show(Content? content)
    {
        Volatile.Write(ref _content, content);
        if (_hwnd != 0) PostMessageW(_hwnd, WM_APP_UPDATE, 0, 0);
    }

    /// The card's menu closed. Any thread.
    public void MenuClosed()
    {
        if (_hwnd != 0) PostMessageW(_hwnd, WM_APP_MENU, 0, 0);
    }

    public void Dispose()
    {
        if (_hwnd != 0) PostMessageW(_hwnd, WM_CLOSE, 0, 0);
        _thread.Join(TimeSpan.FromSeconds(2));
        if (ReferenceEquals(_live, this)) _live = null;
    }

    private void Run()
    {
        var instance = GetModuleHandleW(null);
        fixed (char* name = "TokenWidgetAgentWatchers")
        {
            var wc = new WNDCLASSEXW { cbSize = (uint)sizeof(WNDCLASSEXW), lpfnWndProc = &WndProc, hInstance = instance, lpszClassName = name, hCursor = LoadCursorW(0, IDC_ARROW) };
            RegisterClassExW(in wc);
            _hwnd = CreateWindowExW(WS_EX_LAYERED | WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE | WS_EX_TOPMOST, name, null, WS_POPUP, 0, 0, 0, 0, 0, 0, instance, 0);
        }
        _ready.Set();
        if (_hwnd == 0) { AgentLog.Line($"WATCHERS window failed: {Marshal.GetLastPInvokeError()}"); return; }
        SetTimer(_hwnd, PlaceTimer, 1000, 0);
        PostMessageW(_hwnd, WM_APP_UPDATE, 0, 0);

        MSG msg;
        while (GetMessageW(&msg, 0, 0, 0) > 0)
        {
            TranslateMessage(&msg);
            DispatchMessageW(&msg);
        }
        _canvas?.Dispose();
        FreeDib();
    }

    [UnmanagedCallersOnly]
    private static nint WndProc(nint hwnd, uint message, nint wParam, nint lParam)
    {
        try
        {
            if (_live is { } overlay && overlay.OnMessage(hwnd, message, wParam, lParam)) return message == WM_MOUSEACTIVATE ? MA_NOACTIVATE : 0;
        }
        catch (Exception e) { AgentLog.Line($"WATCHERS failed: {e}"); }
        return DefWindowProcW(hwnd, message, wParam, lParam);
    }

    private bool OnMessage(nint hwnd, uint message, nint wParam, nint lParam)
    {
        switch (message)
        {
            case WM_TIMER when (nuint)wParam == StepTimer:
                Step(hwnd);
                return true;
            case WM_TIMER or WM_APP_UPDATE or WM_SETTINGCHANGE or WM_DISPLAYCHANGE:
                Place(hwnd);
                return true;
            case WM_APP_MENU:
                _menuFor = null;
                Place(hwnd);
                Repoint(hwnd);
                return true;
            case WM_MOUSEMOVE:
                _pointer = new Win32.POINT { X = (short)(lParam & 0xFFFF), Y = (short)((lParam >> 16) & 0xFFFF) };
                if (!_hover)
                {
                    _hover = true;
                    var track = new TRACKMOUSEEVENT { cbSize = (uint)sizeof(TRACKMOUSEEVENT), dwFlags = TME_LEAVE, hwndTrack = hwnd };
                    TrackMouseEvent(ref track);
                }
                if (_pressed) Drag(hwnd);
                if (!_dragging) Point(hwnd);
                return true;
            case WM_MOUSELEAVE:
                _hover = false;
                if (!_pressed) Point(hwnd);
                return true;
            case WM_LBUTTONDOWN:
                _pressed = true;
                _dragging = false;
                Win32.GetCursorPos(out _pressAt);
                _pressOffset = _offset;
                SetCapture(hwnd);
                return true;
            case WM_LBUTTONUP:
                if (!_pressed) return true;
                _pressed = false;
                ReleaseCapture();
                if (_dragging)
                {
                    _dragging = false;
                    Moved?.Invoke((int)MathF.Round(_offset / _dpi));
                }
                else if (CardAt(_pointer.X, _pointer.Y) is { } clicked) Jump?.Invoke(clicked.Session);
                Repoint(hwnd);
                return true;
            case WM_RBUTTONUP:
                if (_menuFor is null && CardAt((short)(lParam & 0xFFFF), (short)((lParam >> 16) & 0xFFFF)) is { } card && Menu is { } menu)
                {
                    // The cards hold as they are while the menu is up: the pointer is on the menu,
                    // off the strip, and a scan must not move the card it was opened on.
                    _menuFor = card.Session.Id;
                    Animate(hwnd);
                    Win32.GetCursorPos(out var at);
                    menu(card.Session, at.X, at.Y);
                }
                return true;
            case WM_MOUSEACTIVATE:
                return true;
            case WM_CLOSE:
                DestroyWindow(hwnd);
                return true;
            case WM_DESTROY:
                PostQuitMessage(0);
                return true;
        }
        return false;
    }

    /// Takes the content in, finds the main display's work area, and puts the strip at its edge.
    private void Place(nint hwnd)
    {
        var content = Volatile.Read(ref _content);
        if (content is null || content.Cards.Count == 0 || FullScreenAppRunning())
        {
            // An open menu keeps its card on screen until it closes.
            if (_menuFor is not null && _shown) return;
            Hide(hwnd);
            if (content is null || content.Cards.Count == 0) Forget([]);
            return;
        }

        var monitor = MonitorFromPoint(default, 1 /* MONITOR_DEFAULTTOPRIMARY */);
        var info = new MONITORINFO { cbSize = (uint)sizeof(MONITORINFO) };
        if (!GetMonitorInfoW(monitor, ref info)) return;
        var dpi = GetDpiForMonitor(monitor, 0 /* MDT_EFFECTIVE_DPI */, out var dpiX, out _) == 0 && dpiX > 0 ? dpiX / 96f : 1;
        var work = info.rcWork;

        var changed = false;
        if (_menuFor is null && !_dragging)
        {
            var look = content.Look;
            var cards = content.Cards;
            var fits = WatcherArt.Fits(work.Height, look, dpi);
            if (cards.Count > fits) cards = [.. cards.Take(fits)];
            var key = content.Key + $"|{cards.Count}";
            if (key != _key)
            {
                Notice(cards);
                (_cards, _look, _key) = (cards, look, key);
                changed = true;
            }
            if (!_pressed)
            {
                var offset = (int)MathF.Round(content.OffsetEpx * dpi);
                if (offset != _offset) (_offset, changed) = (offset, true);
            }
        }

        var (width, height) = WatcherArt.Box(_cards.Count, _look, dpi);
        var x = _look.LeftSide ? work.Left : work.Right - width;
        var y = Clamp(work, height, dpi);
        if (x != _x || y != _y || width != _width || height != _height || dpi != _dpi || !Same(work, _work)) changed = true;
        (_x, _y, _width, _height, _dpi, _work) = (x, y, width, height, dpi, work);

        if (!changed && _shown) return;
        var wasShown = _shown;
        _shown = true;
        Render(hwnd);
        if (!wasShown) ShowWindow(hwnd, SW_SHOWNOACTIVATE);
        Animate(hwnd);
    }

    private int Clamp(Win32.RECT work, int height, float dpi)
    {
        // Never dragged off the screen: at least a card's worth of the strip stays on it.
        var reach = Math.Max(0, work.Height / 2 - (int)(50 * dpi));
        _offset = Math.Clamp(_offset, -reach, reach);
        return work.Top + (work.Height - height) / 2 + _offset;
    }

    private static bool Same(Win32.RECT a, Win32.RECT b) => a.Left == b.Left && a.Top == b.Top && a.Right == b.Right && a.Bottom == b.Bottom;

    /// New cards: a session that just finished or started waiting nudges until looked at, and what is
    /// kept about sessions that ended is dropped.
    private void Notice(IReadOnlyList<WatcherCard> cards)
    {
        foreach (var card in cards)
        {
            var (id, state) = (card.Session.Id, card.Session.State);
            var rests = state is SessionState.Idle or SessionState.Waiting;
            if (_states.TryGetValue(id, out var was))
            {
                var rested = was is SessionState.Idle or SessionState.Waiting;
                if (!rested && rests && _proximity.GetValueOrDefault(id) <= 0.15f) _nudging.Add(id);
                else if (!rests) _nudging.Remove(id);
            }
            _states[id] = state;
        }
        Forget(cards);
    }

    private void Forget(IReadOnlyList<WatcherCard> cards)
    {
        var live = cards.Select(c => c.Session.Id).ToHashSet();
        foreach (var gone in _states.Keys.Where(id => !live.Contains(id)).ToList())
        {
            _states.Remove(gone);
            _proximity.Remove(gone);
            _nudging.Remove(gone);
        }
    }

    private void Hide(nint hwnd)
    {
        if (!_shown) return;
        KillTimer(hwnd, StepTimer);
        _animating = false;
        ShowWindow(hwnd, SW_HIDE);
        (_shown, _hover, _open, _pressed, _dragging) = (false, false, false, false, false);
        _key = "";
        _proximity.Clear();
    }

    /// The pointer moved (or left): is it where the strip takes it, and so open?
    private void Point(nint hwnd)
    {
        if (_menuFor is not null) return;
        var open = _hover && WatcherArt.Takes(_pointer.X, _pointer.Y, _open, _rects, _look, _dpi, _width);
        if (open && !_open) _nudging.Clear();   // looked at
        var redraw = open != _open;             // the zone that takes the pointer changes with it
        _open = open;
        if (redraw && !AnimationsOn()) Render(hwnd);
        Animate(hwnd);
    }

    /// After a click, a drag or a menu, the pointer may be anywhere: look where it is now.
    private void Repoint(nint hwnd)
    {
        Win32.GetCursorPos(out var at);
        _pointer = new Win32.POINT { X = at.X - _x, Y = at.Y - _y };
        _hover = WindowFromPoint(at) == hwnd;
        Point(hwnd);
    }

    /// A press that moves more than a few pixels drags the strip up or down.
    private void Drag(nint hwnd)
    {
        Win32.GetCursorPos(out var at);
        var moved = at.Y - _pressAt.Y;
        if (!_dragging && Math.Abs(moved) < 10 * _dpi) return;
        _dragging = true;
        _offset = _pressOffset + moved;
        _y = Clamp(_work, _height, _dpi);
        Render(hwnd);
    }

    /// The card at a point in the window, once it is open enough to read.
    private WatcherCard? CardAt(int x, int y)
    {
        for (var i = 0; i < _rects.Length && i < _cards.Count; i++)
            if (_rects[i].Has(x, y) && _proximity.GetValueOrDefault(_cards[i].Session.Id) > 0.3f) return _cards[i];
        return null;
    }

    /// How open each card should be right now.
    private float[] Targets()
    {
        if (_menuFor is { } menu) return [.. _cards.Select(c => c.Session.Id == menu ? 1f : WatcherArt.OpenProximity)];
        if (!_open) return new float[_cards.Count];
        return WatcherArt.Proximities(_cards.Count, _pointer.X, _pointer.Y, open: true, _look, _dpi, _width, _height);
    }

    /// Starts the frame timer when something has to move.
    private void Animate(nint hwnd)
    {
        if (!_shown) return;
        if (!_animating)
        {
            _animating = true;
            _lastStep = _clock.Elapsed.TotalSeconds;
        }
        Step(hwnd);
    }

    /// One frame: every card a step nearer to how open it should be, then the pulses. Stops the timer
    /// when nothing moves any more.
    private void Step(nint hwnd)
    {
        if (!_shown) { KillTimer(hwnd, StepTimer); _animating = false; return; }
        var now = _clock.Elapsed.TotalSeconds;
        var elapsed = Math.Clamp(now - _lastStep, 0, 0.1);
        _lastStep = now;
        var lively = _look.Animations && AnimationsOn();
        var targets = Targets();
        var moving = false;
        for (var i = 0; i < _cards.Count; i++)
        {
            var id = _cards[i].Session.Id;
            var at = _proximity.GetValueOrDefault(id);
            var to = targets[i];
            var next = lively ? at + (to - at) * (float)(1 - Math.Exp(-elapsed / 0.055)) : to;
            if (MathF.Abs(to - next) < 0.004f) next = to;
            else moving = true;
            _proximity[id] = next;
        }
        Render(hwnd);
        var pulsing = lively && Pulses();
        if (moving) SetTimer(hwnd, StepTimer, 15, 0);
        else if (pulsing) SetTimer(hwnd, StepTimer, 50, 0);
        else { KillTimer(hwnd, StepTimer); _animating = false; }
    }

    /// Whether anything on the strip pulses by itself: a bar glowing while its session is active, a
    /// card's bar breathing while it thinks, a bar nudging.
    private bool Pulses()
    {
        foreach (var card in _cards)
        {
            var id = card.Session.Id;
            var state = card.Session.State;
            var p = _proximity.GetValueOrDefault(id);
            if (_nudging.Contains(id) && p < 0.15f) return true;
            if (p < 0.3f && (_look.Detailed ? state is SessionState.Thinking or SessionState.ToolExec or SessionState.Waiting or SessionState.Subagent : state.IsWorking())) return true;
            if (p >= 0.3f && state == SessionState.Thinking && _look.Style == WatcherStyle.Frost) return true;
        }
        return false;
    }

    private WatcherPose[] Poses()
    {
        var lively = _look.Animations && AnimationsOn();
        var now = _clock.Elapsed.TotalSeconds;
        // The glow rises and falls over 1.2 s, the thinking bar over 1.8 s; a nudge springs out from
        // the edge and settles, every 1.6 s.
        var glow = lively ? (float)(0.5 - 0.5 * Math.Cos(now / 1.2 * Math.PI)) : 0.5f;
        var breath = lively ? (float)(0.5 - 0.5 * Math.Cos(now / 1.8 * Math.PI)) : 1;
        var beat = now % 1.6 / 1.6;
        var stretch = 1 + 0.8f * (float)(Math.Exp(-5 * beat) * Math.Cos(beat * 4 * Math.PI));
        return [.. _cards.Select(c => new WatcherPose(_proximity.GetValueOrDefault(c.Session.Id),
            lively && _nudging.Contains(c.Session.Id) ? MathF.Max(0.7f, stretch) : 1, glow, breath))];
    }

    /// Draws the strip as it stands and hands it to the window at its place.
    private void Render(nint hwnd)
    {
        if (_width <= 0 || _height <= 0) return;
        if (_canvas is null || _canvas.Width != _width || _canvas.Height != _height)
        {
            _canvas?.Dispose();
            _canvas = new PixelCanvas(_width, _height);
            FreeDib();
            var header = new Win32.BITMAPINFOHEADER { biSize = (uint)sizeof(Win32.BITMAPINFOHEADER), biWidth = _width, biHeight = -_height, biPlanes = 1, biBitCount = 32 };
            var dc = Win32.GetDC(0);
            _dibDc = Win32.CreateCompatibleDC(dc);
            Win32.ReleaseDC(0, dc);
            _dibBitmap = Win32.CreateDIBSection(_dibDc, ref header, 0, out var bits, 0, 0);
            _dibBits = (uint*)bits;
            _dibOld = Win32.SelectObject(_dibDc, _dibBitmap);
        }
        _rects = WatcherArt.Draw(_canvas, _cards, Poses(), _look, _dpi, _open || _menuFor is not null);
        _canvas.Flush();
        Buffer.MemoryCopy(_canvas.Pixels, _dibBits, _width * _height * 4L, _width * _height * 4L);

        var screen = Win32.GetDC(0);
        try
        {
            var position = new Win32.POINT { X = _x, Y = _y };
            var size = new SIZE { Width = _width, Height = _height };
            var source = new Win32.POINT();
            var blend = new BLENDFUNCTION { BlendOp = 0, SourceConstantAlpha = 255, AlphaFormat = 1 /* AC_SRC_ALPHA */ };
            UpdateLayeredWindow(hwnd, screen, &position, &size, _dibDc, &source, 0, &blend, 2 /* ULW_ALPHA */);
        }
        finally { Win32.ReleaseDC(0, screen); }
    }

    private void FreeDib()
    {
        if (_dibDc == 0) return;
        Win32.SelectObject(_dibDc, _dibOld);
        Win32.DeleteObject(_dibBitmap);
        Win32.DeleteDC(_dibDc);
        (_dibDc, _dibBitmap, _dibOld) = (0, 0, 0);
        _dibBits = null;
    }

    /// Windows' "Animation effects" (Settings > Accessibility > Visual effects).
    private static bool AnimationsOn()
    {
        int on = 1;
        return !SystemParametersInfoW(SPI_GETCLIENTAREAANIMATION, 0, &on, 0) || on != 0;
    }

    /// A full-screen app or a presentation: nothing floats over it.
    private static bool FullScreenAppRunning() =>
        SHQueryUserNotificationState(out var state) == 0 && state is 2 or 3 or 4;   // BUSY, D3D_FULL_SCREEN, PRESENTATION_MODE

    private const uint WS_POPUP = 0x80000000;
    private const uint WS_EX_LAYERED = 0x80000, WS_EX_TOOLWINDOW = 0x80, WS_EX_NOACTIVATE = 0x8000000, WS_EX_TOPMOST = 0x8;
    private const uint WM_DESTROY = 0x2, WM_CLOSE = 0x10, WM_SETTINGCHANGE = 0x1A, WM_DISPLAYCHANGE = 0x7E, WM_TIMER = 0x113;
    private const uint WM_MOUSEMOVE = 0x200, WM_LBUTTONDOWN = 0x201, WM_LBUTTONUP = 0x202, WM_RBUTTONUP = 0x205, WM_MOUSELEAVE = 0x2A3, WM_MOUSEACTIVATE = 0x21;
    private const uint WM_APP_UPDATE = 0x8001, WM_APP_MENU = 0x8002, TME_LEAVE = 0x2, SPI_GETCLIENTAREAANIMATION = 0x1042;
    private const nuint PlaceTimer = 1, StepTimer = 2;
    private const int SW_HIDE = 0, SW_SHOWNOACTIVATE = 4;
    private const nint MA_NOACTIVATE = 3, IDC_ARROW = 32512;

    [StructLayout(LayoutKind.Sequential)] private struct SIZE { public int Width, Height; }
    [StructLayout(LayoutKind.Sequential)] private struct BLENDFUNCTION { public byte BlendOp, BlendFlags, SourceConstantAlpha, AlphaFormat; }
    [StructLayout(LayoutKind.Sequential)] private struct MONITORINFO { public uint cbSize; public Win32.RECT rcMonitor, rcWork; public uint dwFlags; }
    [StructLayout(LayoutKind.Sequential)] private struct TRACKMOUSEEVENT { public uint cbSize, dwFlags; public nint hwndTrack; public uint dwHoverTime; }
    [StructLayout(LayoutKind.Sequential)] private struct MSG { public nint hwnd; public uint message; public nint wParam, lParam; public uint time; public Win32.POINT pt; public uint lPrivate; }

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

    [LibraryImport("kernel32.dll", StringMarshalling = StringMarshalling.Utf16)] private static partial nint GetModuleHandleW(string? name);
    [LibraryImport("user32.dll")] private static partial ushort RegisterClassExW(in WNDCLASSEXW wc);
    [LibraryImport("user32.dll", SetLastError = true)] private static partial nint CreateWindowExW(uint exStyle, char* className, char* windowName, uint style, int x, int y, int width, int height, nint parent, nint menu, nint instance, nint param);
    [LibraryImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool DestroyWindow(nint hwnd);
    [LibraryImport("user32.dll")] private static partial nint DefWindowProcW(nint hwnd, uint message, nint wParam, nint lParam);
    [LibraryImport("user32.dll")] private static partial int GetMessageW(MSG* msg, nint hwnd, uint min, uint max);
    [LibraryImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool TranslateMessage(MSG* msg);
    [LibraryImport("user32.dll")] private static partial nint DispatchMessageW(MSG* msg);
    [LibraryImport("user32.dll")] private static partial void PostQuitMessage(int code);
    [LibraryImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool PostMessageW(nint hwnd, uint message, nint wParam, nint lParam);
    [LibraryImport("user32.dll")] private static partial nuint SetTimer(nint hwnd, nuint id, uint ms, nint callback);
    [LibraryImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool KillTimer(nint hwnd, nuint id);
    [LibraryImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool SystemParametersInfoW(uint action, uint param, void* value, uint winIni);
    [LibraryImport("user32.dll")] private static partial nint MonitorFromPoint(Win32.POINT point, uint flags);
    [LibraryImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool GetMonitorInfoW(nint monitor, ref MONITORINFO info);
    [LibraryImport("shcore.dll")] private static partial int GetDpiForMonitor(nint monitor, int type, out uint dpiX, out uint dpiY);
    [LibraryImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool ShowWindow(nint hwnd, int command);
    [LibraryImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool UpdateLayeredWindow(nint hwnd, nint screenDc, Win32.POINT* position, SIZE* size, nint sourceDc, Win32.POINT* source, uint key, BLENDFUNCTION* blend, uint flags);
    [LibraryImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool TrackMouseEvent(ref TRACKMOUSEEVENT track);
    [LibraryImport("user32.dll")] private static partial nint SetCapture(nint hwnd);
    [LibraryImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool ReleaseCapture();
    [LibraryImport("user32.dll")] private static partial nint WindowFromPoint(Win32.POINT point);
    [LibraryImport("user32.dll")] private static partial nint LoadCursorW(nint instance, nint name);
    [LibraryImport("shell32.dll")] private static partial int SHQueryUserNotificationState(out int state);
}
