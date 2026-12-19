using System.Runtime.InteropServices;
using TokenWidget.Core.Usage;

namespace TokenWidget.UI;

/// Session and week drawn on the taskbar itself: left of the tray on a horizontal taskbar,
/// above it on a vertical one. Windows 11 has no API for this (deskbands are gone), so it is a
/// borderless layered window owned by the taskbar, which keeps it above the taskbar in z-order,
/// except when Explorer raises the taskbar alone: then the label lifts itself back over it (KeepAbove).
///
/// An owner in another process (Explorer) joins the two threads' input queues, so the window lives
/// on its own thread that only draws: a busy UI thread here can never make the taskbar wait.
/// It hides when there is nothing to show, when an app is full screen, and while an auto-hide
/// taskbar is out of sight. It checks where the taskbar and the tray are once a second.
///
/// With Clawd on, his frames play on a second timer: each tick lays the next frame over the label
/// drawn last and hands it to the window, nothing more. Between loops the timer waits out the rest;
/// while the label is hidden, or with Windows' animation effects off, it stops. With several accounts
/// each account's Clawd has his own player (his own mood and rests) and the timer wakes for whichever is due.
///
/// Several accounts side by side make one label of all of them; when that would cover the app buttons it
/// takes turns instead. Taking turns, each account's label is drawn once, in a box as large as the largest
/// so the label never moves; a third timer holds each for the interval and slides to the next (LabelRotation: an account asking
/// for an approval holds the label, and one resting an hour sits out while another is busy).
/// The turns pause while the pointer is on the label and while it is hidden.
internal sealed unsafe partial class TaskbarLabel : IDisposable
{
    /// Groups: one per account shown (LabelGroup), each with its Clawd when the look has him. Accounts:
    /// side by side or in turns, each held for Every.
    public sealed record Content(IReadOnlyList<LabelGroup> Groups, TaskbarPalette Palette, LabelLook Look, LabelAccounts Accounts = LabelAccounts.Shown, TimeSpan Every = default)
    {
        public bool IsEmpty => Groups.All(g => g.Items.Count == 0) && !Look.Mascot;
    }

    private static TaskbarLabel? _live;           // one label per process; the window procedure finds it here
    private readonly Thread _thread;
    private readonly ManualResetEventSlim _ready = new();
    private Content? _content;
    private nint _hwnd, _owner;
    private bool _hover, _shown;
    private (int X, int Y, int W, int H, object? Key) _last;
    /// One label of every group, or, taking turns, one per group. Places: where each group lies in it.
    private readonly List<(PixelCanvas Art, IReadOnlyList<GroupPlace> Places)> _arts = [];
    private bool _turning, _vertical;
    /// Side by side's size when it fell back to turns for want of room: each tick checks whether it fits again.
    private (int Width, int Height)? _sideBox;
    private int _boxWidth, _boxHeight;
    private TimeSpan _every;
    private readonly System.Diagnostics.Stopwatch _turnClock = new();
    /// Who is on the label taking turns, by account, kept across redraws (LabelRotation).
    private readonly LabelRotation _rotation = new();
    private IReadOnlyList<TurnMember> _members = [];
    private readonly List<(MascotPlayer Player, uint? Tint, long Due)> _players = [];
    private bool _animating;
    private nint _dibDc, _dibBitmap, _dibOld;
    private uint* _dibBits;
    private int _dibWidth, _dibHeight;

    /// Left click, with the account under the pointer (LabelGroup.Account). Runs on the label's thread:
    /// hand it to the UI thread.
    public Action<string?>? Open { get; set; }

    /// Right click, at a screen point. Runs on the label's thread.
    public Action<int, int>? Menu { get; set; }

    public TaskbarLabel()
    {
        _live = this;
        _thread = new Thread(Run) { IsBackground = true, Name = "Taskbar label" };
        _thread.SetApartmentState(ApartmentState.STA);
        _thread.Start();
        _ready.Wait(TimeSpan.FromSeconds(5));
    }

    /// What to show; null or no items hides the label. Any thread.
    public void Show(Content? content)
    {
        Volatile.Write(ref _content, content);
        if (_hwnd != 0) PostMessageW(_hwnd, WM_APP_UPDATE, 0, 0);
    }

    public void Dispose()
    {
        if (_hwnd != 0) PostMessageW(_hwnd, WM_CLOSE, 0, 0);
        _thread.Join(TimeSpan.FromSeconds(2));
    }

    private void Run()
    {
        var instance = GetModuleHandleW(null);
        fixed (char* name = "TokenWidgetTaskbarLabel")
        {
            var wc = new WNDCLASSEXW { cbSize = (uint)sizeof(WNDCLASSEXW), lpfnWndProc = &WndProc, hInstance = instance, lpszClassName = name, hCursor = LoadCursorW(0, IDC_ARROW) };
            RegisterClassExW(in wc);
            _owner = FindWindowW("Shell_TrayWnd", null);
            // WS_POPUP with an owner: an owned window always sits above its owner.
            _hwnd = CreateWindowExW(WS_EX_LAYERED | WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE | WS_EX_TOPMOST, name, null, WS_POPUP,
                0, 0, 0, 0, _owner, 0, instance, 0);
        }
        _ready.Set();
        if (_hwnd == 0) { AgentLog.Line($"TASKBAR label window failed: {Marshal.GetLastPInvokeError()}"); return; }
        SetTimer(_hwnd, 1, 1000, 0);

        MSG msg;
        while (GetMessageW(&msg, 0, 0, 0) > 0)
        {
            TranslateMessage(&msg);
            DispatchMessageW(&msg);
        }
        DisposeArts();
        FreeDib();
    }

    [UnmanagedCallersOnly]
    private static nint WndProc(nint hwnd, uint message, nint wParam, nint lParam)
    {
        try
        {
            if (_live is { } label && label.OnMessage(hwnd, message, wParam)) return message == WM_MOUSEACTIVATE ? MA_NOACTIVATE : 0;
        }
        catch (Exception e) { AgentLog.Line($"TASKBAR label failed: {e}"); }
        return DefWindowProcW(hwnd, message, wParam, lParam);
    }

    private bool OnMessage(nint hwnd, uint message, nint wParam)
    {
        switch (message)
        {
            case WM_TIMER when (nuint)wParam == AnimationTimer:
                Animate(hwnd);
                return true;
            case WM_TIMER when (nuint)wParam == TurnTimer:
                Turn(hwnd);
                return true;
            case WM_TIMER or WM_APP_UPDATE or WM_SETTINGCHANGE or WM_DISPLAYCHANGE:
                Place(hwnd, force: message != WM_TIMER);
                return true;
            case WM_MOUSEMOVE when !_hover:
                _hover = true;
                // A slide under way finishes first (ScheduleTurn stops the clock after it).
                if (!_turning || TurnNow().Progress == 0) _turnClock.Stop();
                var track = new TRACKMOUSEEVENT { cbSize = (uint)sizeof(TRACKMOUSEEVENT), dwFlags = TME_LEAVE, hwndTrack = hwnd };
                TrackMouseEvent(ref track);
                Place(hwnd, force: true);
                return true;
            case WM_MOUSELEAVE:
                _hover = false;
                if (_shown) _turnClock.Start();
                Place(hwnd, force: true);
                return true;
            case WM_LBUTTONUP:
                Open?.Invoke(AccountAtPointer());
                return true;
            case WM_RBUTTONUP:
                GetCursorPos(out var point);
                Menu?.Invoke(point.X, point.Y);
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

    /// Finds the taskbar and the tray, and draws the label next to the tray, or hides it.
    private void Place(nint hwnd, bool force)
    {
        var content = Volatile.Read(ref _content);
        var taskbar = FindWindowW("Shell_TrayWnd", null);
        if (content is null || content.IsEmpty || taskbar == 0 || FullScreenAppRunning()) { Hide(hwnd); return; }

        // Explorer restarted: a new taskbar window. Own that one instead.
        if (taskbar != _owner)
        {
            _owner = taskbar;
            SetWindowLongPtrW(hwnd, GWLP_HWNDPARENT, taskbar);
        }

        GetWindowRect(taskbar, out var bar);
        var monitor = MonitorFromWindow(taskbar, 2 /* MONITOR_DEFAULTTONEAREST */);
        var info = new MONITORINFO { cbSize = (uint)sizeof(MONITORINFO) };
        GetMonitorInfoW(monitor, ref info);
        var vertical = bar.Height > bar.Width;
        // An auto-hide taskbar slides off the screen: only a sliver stays on it.
        var onScreen = vertical
            ? Math.Min(bar.Right, info.rcMonitor.Right) - Math.Max(bar.Left, info.rcMonitor.Left)
            : Math.Min(bar.Bottom, info.rcMonitor.Bottom) - Math.Max(bar.Top, info.rcMonitor.Top);
        var thickness = vertical ? bar.Width : bar.Height;
        if (onScreen < thickness - 2) { Hide(hwnd); return; }

        var tray = FindWindowExW(taskbar, 0, "TrayNotifyWnd", null);
        RECT area = bar;
        if (tray != 0) GetWindowRect(tray, out area);
        else if (vertical) area.Top = bar.Bottom;
        else area.Left = bar.Right;

        var scale = GetDpiForWindow(taskbar) / 96f;
        var key = (content, vertical, scale, thickness, _hover);
        if (_arts.Count == 0 || force || !Equals(_last.Key, key))
            Draw(content, vertical, scale, thickness, turns: content.Accounts == LabelAccounts.Turns);
        var gap = (int)MathF.Round(8 * scale);
        RECT apps = default;
        var tasks = FindWindowExW(taskbar, 0, "ReBarWindow32", null);
        var hasApps = tasks != 0 && GetWindowRect(tasks, out apps) && apps.Width > 0 && apps.Height > 0;
        int x, y, w, h;
        bool Overlaps(int width, int height)
        {
            var left = vertical ? bar.Left + (bar.Width - width) / 2 : area.Left - gap - width;
            var top = vertical ? area.Top - gap - height : bar.Top + (bar.Height - height) / 2;
            return hasApps && (vertical ? top < apps.Bottom && top + height > apps.Top : left < apps.Right && left + width > apps.Left);
        }
        // Side by side that took turns for want of room comes back once the room is there.
        if (_turning && content.Accounts == LabelAccounts.Side && _sideBox is { } side && !Overlaps(side.Width, side.Height))
            Draw(content, vertical, scale, thickness, turns: false);
        while (true)
        {
            (w, h) = (_boxWidth, _boxHeight);
            x = vertical ? bar.Left + (bar.Width - w) / 2 : area.Left - gap - w;
            y = vertical ? area.Top - gap - h : bar.Top + (bar.Height - h) / 2;
            // Never over the app buttons: accounts side by side take turns instead, and with no room
            // even for one the label stays hidden.
            if (!Overlaps(w, h)) break;
            if (!_turning && content.Accounts == LabelAccounts.Side && content.Groups.Count > 1)
            {
                var sideBox = (w, h);
                Draw(content, vertical, scale, thickness, turns: true);
                _sideBox = sideBox;
                continue;
            }
            Hide(hwnd);
            return;
        }

        var wasShown = _shown;
        _shown = true;
        if (KeepAbove(hwnd, taskbar) && wasShown) AgentLog.Line("TASKBAR label was under the taskbar: raised");
        if (!_hover) _turnClock.Start();
        Mascot(hwnd, content.Look.Mascot ? [.. content.Groups.Select(g => g.Clawd)] : []);
        if (!force && wasShown && _last.X == x && _last.Y == y && _last.W == w && _last.H == h && Equals(_last.Key, key)) return;
        _last = (x, y, w, h, key);
        Present(hwnd);
        if (!wasShown) ShowWindow(hwnd, SW_SHOWNOACTIVATE);
        ScheduleTurn(hwnd);
    }

    /// The label's pictures: all groups in one, or each on its own to take turns in a shared box.
    private void Draw(Content content, bool vertical, float scale, float thickness, bool turns)
    {
        DisposeArts();
        _sideBox = null;
        _vertical = vertical;
        _turning = turns && content.Groups.Count > 1;
        _members = [.. content.Groups.Select(g => g.Member)];
        _every = content.Every > TimeSpan.Zero ? content.Every : TimeSpan.FromSeconds(LabelTurns.DefaultSeconds);
        if (_turning)
            foreach (var group in content.Groups)
            {
                var art = TaskbarArt.Label([group], content.Palette, vertical, scale, thickness, _hover, content.Look, out var places);
                _arts.Add((art, places));
            }
        else
        {
            var art = TaskbarArt.Label(content.Groups, content.Palette, vertical, scale, thickness, _hover, content.Look, out var places);
            _arts.Add((art, places));
        }
        _boxWidth = _arts.Max(a => a.Art.Width);
        _boxHeight = _arts.Max(a => a.Art.Height);
    }

    private void DisposeArts()
    {
        foreach (var (art, _) in _arts) art.Dispose();
        _arts.Clear();
    }

    /// Where the turns stand now: the account shown, the next, and how far the slide has come.
    private LabelTurn TurnNow() => _rotation.At(_turnClock.Elapsed, _members, _every, AnimationsOn());

    /// Wakes for the next change of the turns: the end of a hold, or the next frame of a slide.
    private void ScheduleTurn(nint hwnd)
    {
        if (!_turning || !_shown) { KillTimer(hwnd, TurnTimer); return; }
        // On hover the turns hold, but only once a slide under way has finished.
        if (_hover && TurnNow().Progress == 0)
        {
            _turnClock.Stop();
            KillTimer(hwnd, TurnTimer);
            return;
        }
        var wait = _rotation.Wait(_turnClock.Elapsed, _members, _every, TimeSpan.FromMilliseconds(16));
        // Holding alone (the account asking, or the only one busy): no timer; a change of content wakes it.
        if (wait == TimeSpan.MaxValue) { KillTimer(hwnd, TurnTimer); return; }
        SetTimer(hwnd, TurnTimer, (uint)Math.Clamp(wait.TotalMilliseconds, 10, 600_000), 0);
    }

    private void Turn(nint hwnd)
    {
        if (!_turning || !_shown) { KillTimer(hwnd, TurnTimer); return; }
        Present(hwnd);
        ScheduleTurn(hwnd);
    }

    /// The account under the pointer: the one showing (or sliding in past halfway) when taking turns,
    /// the part of the label under the pointer side by side.
    private string? AccountAtPointer()
    {
        var groups = Volatile.Read(ref _content)?.Groups ?? [];
        if (groups.Count == 0 || _arts.Count == 0) return null;
        if (_turning)
        {
            var (index, next, progress) = TurnNow();
            return groups[Math.Min(groups.Count - 1, progress > 0.5 ? next : index)].Account;
        }
        GetCursorPos(out var point);
        var along = _vertical ? point.Y - _last.Y : point.X - _last.X;
        var places = _arts[0].Places;
        for (var g = 0; g < places.Count && g < groups.Count; g++)
            if (along < places[g].To + (g + 1 < places.Count ? (places[g + 1].From - places[g].To) / 2 : int.MaxValue / 2)) return groups[g].Account;
        return groups[^1].Account;
    }

    /// Whether a window lies under another in the z-order.
    internal static bool IsBelow(nint hwnd, nint other)
    {
        var above = hwnd;
        for (var i = 0; i < 4096 && (above = GetWindow(above, GW_HWNDPREV)) != 0; i++)
            if (above == other) return true;
        return false;
    }

    /// Lifts a window back over its owner; true when it was under it. An owned window follows its
    /// owner up the z-order, but not when the owner is raised with SWP_NOOWNERZORDER, as Explorer
    /// raises the taskbar now and then: the label was then shown, in place, and unseen under the
    /// taskbar until a click on the taskbar brought its owned windows up again. The owner stays where it is.
    internal static bool KeepAbove(nint hwnd, nint owner)
    {
        if (owner == 0 || !IsBelow(hwnd, owner)) return false;
        SetWindowPos(hwnd, HWND_TOPMOST, 0, 0, 0, 0, SWP_NOSIZE | SWP_NOMOVE | SWP_NOACTIVATE | SWP_NOOWNERZORDER);
        return true;
    }

    /// For the self-test: two hidden windows, the owner raised alone as Explorer raises the taskbar.
    /// Fell: the owned one was left under its owner. Back: KeepAbove lifted it over the owner again.
    internal static (bool Fell, bool Back) OrderCheck()
    {
        fixed (char* name = "Static")
        {
            const uint style = WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE | WS_EX_TOPMOST;
            var owner = CreateWindowExW(style, name, null, WS_POPUP, 0, 0, 0, 0, 0, 0, 0, 0);
            var owned = CreateWindowExW(style, name, null, WS_POPUP, 0, 0, 0, 0, owner, 0, 0, 0);
            try
            {
                SetWindowPos(owner, HWND_TOPMOST, 0, 0, 0, 0, SWP_NOSIZE | SWP_NOMOVE | SWP_NOACTIVATE | SWP_NOOWNERZORDER);
                var fell = IsBelow(owned, owner);
                return (fell, KeepAbove(owned, owner) && !IsBelow(owned, owner) && !KeepAbove(owned, owner));
            }
            finally
            {
                DestroyWindow(owned);
                DestroyWindow(owner);
            }
        }
    }

    private void Hide(nint hwnd)
    {
        if (!_shown) return;
        _turnClock.Stop();
        KillTimer(hwnd, TurnTimer);
        StopAnimation(hwnd);
        ShowWindow(hwnd, SW_HIDE);
        _shown = false;
        _hover = false;
    }

    /// Follows each Clawd's mood: starts his loops, hands a new mood to his player, or stops them all.
    /// Cheap when nothing changed, so Place calls it every time.
    private void Mascot(nint hwnd, IReadOnlyList<ClawdShown?> clawds)
    {
        var count = clawds.Count;
        if (count == 0 || !MascotArt.Available)
        {
            StopAnimation(hwnd);
            _players.Clear();
            return;
        }
        if (_players.Count > count) _players.RemoveRange(count, _players.Count - count);
        var now = Environment.TickCount64;
        var changed = false;
        for (var i = 0; i < count; i++)
        {
            var wanted = clawds[i] ?? new ClawdShown(MascotMood.Calm, null);
            var fresh = i == _players.Count;
            if (fresh) _players.Add((new MascotPlayer(MascotArt.Clip, MascotArt.Fps), wanted.Tint, now));
            var (player, tint, due) = _players[i];
            // A new Clawd or a new mood plays at once, cutting his rest short, as one Clawd always did.
            if (fresh || player.Target != wanted.Mood || tint != wanted.Tint) { changed = true; due = now; }
            player.Set(wanted.Mood);
            _players[i] = (player, wanted.Tint, due);
        }
        if (!AnimationsOn())
        {
            if (changed || _animating)
            {
                foreach (var (player, _, _) in _players) player.Freeze();
                StopAnimation(hwnd);
            }
            return;
        }
        if (!_animating)
            for (var i = 0; i < _players.Count; i++) _players[i] = _players[i] with { Due = now };
        if (changed || !_animating) StartAnimation(hwnd, TimeSpan.FromSeconds(1.0 / MascotArt.Fps));
    }

    /// One tick: every Clawd whose time has come moves a frame; the timer then waits for the next one due.
    private void Animate(nint hwnd)
    {
        if (_players.Count == 0 || !_shown || _arts.Count == 0) { StopAnimation(hwnd); return; }
        var now = Environment.TickCount64;
        for (var i = 0; i < _players.Count; i++)
        {
            var (player, tint, due) = _players[i];
            if (due > now + 5) continue;
            _players[i] = (player, tint, now + (long)player.Advance().TotalMilliseconds);
        }
        Present(hwnd);
        StartAnimation(hwnd, TimeSpan.FromMilliseconds(Math.Max(1, _players.Min(p => p.Due) - now)));
    }

    private void StartAnimation(nint hwnd, TimeSpan wait)
    {
        SetTimer(hwnd, AnimationTimer, (uint)Math.Clamp(wait.TotalMilliseconds, 10, 60_000), 0);
        _animating = true;
    }

    private void StopAnimation(nint hwnd)
    {
        if (!_animating) return;
        KillTimer(hwnd, AnimationTimer);
        _animating = false;
    }

    /// Windows' "Animation effects" (Settings > Accessibility > Visual effects).
    private static bool AnimationsOn()
    {
        int on = 1;
        return !SystemParametersInfoW(SPI_GETCLIENTAREAANIMATION, 0, &on, 0) || on != 0;
    }

    /// The label drawn last with each Clawd's current frame over it (taking turns: the account shown,
    /// and the next sliding in), handed to the layered window at its place.
    private void Present(nint hwnd)
    {
        if (_arts.Count == 0) return;
        int width = _boxWidth, height = _boxHeight;
        EnsureDib(width, height);
        if (!_turning)
        {
            var (art, places) = _arts[0];
            Buffer.MemoryCopy(art.Pixels, _dibBits, width * height * 4L, width * height * 4L);
            for (var g = 0; g < places.Count; g++) DrawClawd(g, places[g].Clawd, 0, 0);
        }
        else
        {
            // Alpha 1 everywhere, like a label: the whole box takes clicks.
            new Span<uint>(_dibBits, width * height).Fill(0x01000000u);
            var (index, next, progress) = TurnNow();
            Lay(index, progress, incoming: false);
            if (progress > 0) Lay(next, progress, incoming: true);
        }

        void Lay(int group, double progress, bool incoming)
        {
            var (art, places) = _arts[group];
            var (dx, dy) = TaskbarArt.TurnOffset(width, height, art.Width, art.Height, progress, incoming, _vertical);
            PixelCanvas.Copy(_dibBits, width, height, art, dx, dy);
            DrawClawd(group, places[0].Clawd, dx, dy);
        }

        void DrawClawd(int group, MascotSlot? slot, int dx, int dy)
        {
            if (slot is not { } at || group >= _players.Count) return;
            var (player, tint, _) = _players[group];
            if (MascotArt.Frame(player.Shown, player.Frame, at.Height, tint) is { } frame)
                PixelCanvas.Blend(_dibBits, width, height, frame, at.Width, at.Height, at.X + dx, at.Y + dy);
        }
        var screen = Win32.GetDC(0);
        try
        {
            var position = new POINT { X = _last.X, Y = _last.Y };
            var size = new SIZE { Width = width, Height = height };
            var source = new POINT();
            var blend = new BLENDFUNCTION { BlendOp = 0, SourceConstantAlpha = 255, AlphaFormat = 1 /* AC_SRC_ALPHA */ };
            UpdateLayeredWindow(hwnd, screen, &position, &size, _dibDc, &source, 0, &blend, 2 /* ULW_ALPHA */);
        }
        finally { Win32.ReleaseDC(0, screen); }
    }

    /// One DIB for the label's pixels, kept from frame to frame and made again only when the size changes.
    private void EnsureDib(int width, int height)
    {
        if (_dibDc != 0 && _dibWidth == width && _dibHeight == height) return;
        FreeDib();
        var header = new Win32.BITMAPINFOHEADER
        {
            biSize = (uint)sizeof(Win32.BITMAPINFOHEADER), biWidth = width, biHeight = -height, biPlanes = 1, biBitCount = 32,
        };
        var screen = Win32.GetDC(0);
        _dibDc = Win32.CreateCompatibleDC(screen);
        Win32.ReleaseDC(0, screen);
        _dibBitmap = Win32.CreateDIBSection(_dibDc, ref header, 0, out var bits, 0, 0);
        _dibBits = (uint*)bits;
        _dibOld = Win32.SelectObject(_dibDc, _dibBitmap);
        (_dibWidth, _dibHeight) = (width, height);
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

    /// A full-screen app or a presentation: the taskbar is out of the way, so the label is too.
    private static bool FullScreenAppRunning() =>
        SHQueryUserNotificationState(out var state) == 0 && state is 2 or 3 or 4;   // BUSY, D3D_FULL_SCREEN, PRESENTATION_MODE

    private const uint WS_POPUP = 0x80000000;
    private const uint WS_EX_LAYERED = 0x80000, WS_EX_TOOLWINDOW = 0x80, WS_EX_NOACTIVATE = 0x8000000, WS_EX_TOPMOST = 0x8;
    private const uint WM_DESTROY = 0x2, WM_CLOSE = 0x10, WM_SETTINGCHANGE = 0x1A, WM_DISPLAYCHANGE = 0x7E, WM_TIMER = 0x113;
    private const uint WM_MOUSEMOVE = 0x200, WM_LBUTTONUP = 0x202, WM_RBUTTONUP = 0x205, WM_MOUSELEAVE = 0x2A3, WM_MOUSEACTIVATE = 0x21;
    private const uint WM_APP_UPDATE = 0x8001, TME_LEAVE = 0x2, SPI_GETCLIENTAREAANIMATION = 0x1042;
    private const nuint AnimationTimer = 2, TurnTimer = 3;
    private const int SW_HIDE = 0, SW_SHOWNOACTIVATE = 4, GWLP_HWNDPARENT = -8;
    private const uint GW_HWNDPREV = 3, SWP_NOSIZE = 0x1, SWP_NOMOVE = 0x2, SWP_NOACTIVATE = 0x10, SWP_NOOWNERZORDER = 0x200;
    private const nint HWND_TOPMOST = -1;
    private const nint MA_NOACTIVATE = 3, IDC_ARROW = 32512;

    [StructLayout(LayoutKind.Sequential)] private struct RECT { public int Left, Top, Right, Bottom; public readonly int Width => Right - Left; public readonly int Height => Bottom - Top; }
    [StructLayout(LayoutKind.Sequential)] private struct POINT { public int X, Y; }
    [StructLayout(LayoutKind.Sequential)] private struct SIZE { public int Width, Height; }
    [StructLayout(LayoutKind.Sequential)] private struct BLENDFUNCTION { public byte BlendOp, BlendFlags, SourceConstantAlpha, AlphaFormat; }
    [StructLayout(LayoutKind.Sequential)] private struct MONITORINFO { public uint cbSize; public RECT rcMonitor, rcWork; public uint dwFlags; }
    [StructLayout(LayoutKind.Sequential)] private struct TRACKMOUSEEVENT { public uint cbSize, dwFlags; public nint hwndTrack; public uint dwHoverTime; }
    [StructLayout(LayoutKind.Sequential)] private struct MSG { public nint hwnd; public uint message; public nint wParam, lParam; public uint time; public POINT pt; public uint lPrivate; }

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
    [LibraryImport("user32.dll", StringMarshalling = StringMarshalling.Utf16)] private static partial nint FindWindowW(string className, string? windowName);
    [LibraryImport("user32.dll", StringMarshalling = StringMarshalling.Utf16)] private static partial nint FindWindowExW(nint parent, nint after, string className, string? windowName);
    [LibraryImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool GetWindowRect(nint hwnd, out RECT rect);
    [LibraryImport("user32.dll")] private static partial uint GetDpiForWindow(nint hwnd);
    [LibraryImport("user32.dll")] private static partial nint MonitorFromWindow(nint hwnd, uint flags);
    [LibraryImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool GetMonitorInfoW(nint monitor, ref MONITORINFO info);
    [LibraryImport("user32.dll")] private static partial nint SetWindowLongPtrW(nint hwnd, int index, nint value);
    [LibraryImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool ShowWindow(nint hwnd, int command);
    [LibraryImport("user32.dll")] private static partial nint GetWindow(nint hwnd, uint command);
    [LibraryImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool SetWindowPos(nint hwnd, nint after, int x, int y, int width, int height, uint flags);
    [LibraryImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool UpdateLayeredWindow(nint hwnd, nint screenDc, POINT* position, SIZE* size, nint sourceDc, POINT* source, uint key, BLENDFUNCTION* blend, uint flags);
    [LibraryImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool TrackMouseEvent(ref TRACKMOUSEEVENT track);
    [LibraryImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool GetCursorPos(out POINT point);
    [LibraryImport("user32.dll")] private static partial nint LoadCursorW(nint instance, nint name);
    [LibraryImport("shell32.dll")] private static partial int SHQueryUserNotificationState(out int state);
}
