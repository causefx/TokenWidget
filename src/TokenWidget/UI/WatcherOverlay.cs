using System.Diagnostics;
using System.Runtime.InteropServices;
using TokenWidget.Core.Activity;

namespace TokenWidget.UI;

/// The agent watchers on screen: a strip of small colored bars at the edge of the main display, one
/// per live Claude Code session, that opens into cards under the pointer (TokenEater's overlay).
/// A click on a card jumps to its session, a right click opens its menu, a drag moves the strip up
/// or down. Resting on a card with subagents opens a list of them beside it: a second window of the
/// same kind, whose pointer messages feed the same rules, so the pointer moves freely between the two.
/// A subagent with a thread of its own in T3 Code lights up under the pointer, and a click opens that.
///
/// A borderless layered window above everything, never activated. Windows lets clicks through a
/// layered window wherever its pixels are fully transparent, so the strip takes the pointer only
/// where it draws: the bars and a thin zone by the edge while closed, the cards once open.
/// It lives on its own thread, which only draws, so a busy UI thread never makes it stutter. It hides
/// when no session runs and while an app is full screen. Test runs have none, but for the self-test's
/// own for a few seconds, with a pointer that is not the real one (Cursor).
///
/// A timer runs only while something moves: the cards opening or closing, the glow of a session at
/// work, the nudge of one that just finished. At rest with idle sessions it draws nothing.
internal sealed unsafe partial class WatcherOverlay : IDisposable
{
    /// OffsetEpx: how far the strip was dragged from the middle of the screen.
    public sealed record Content(IReadOnlyList<WatcherCard> Cards, WatcherLook Look, int OffsetEpx)
    {
        /// What it draws, and the process a click goes to (T3 Code changes a session's with nothing else
        /// about it changed), so the same sessions in the same states redraw nothing.
        public string Key => string.Join("\n", Cards.Select(c =>
            $"{c.Session.Id}|{c.Session.Pid}|{c.Session.State}|{c.Session.GitBranch}|{c.Session.UserName}|{c.Session.Title}|{c.Session.ProjectPath}|{c.Session.ContextTokens}|{c.Session.ContextMax}|{c.Session.Source}|{c.AccountColor}|{string.Join(',', c.Session.Subagents)}")) + $"\n{Look}";
    }

    private static WatcherOverlay? _live;          // one overlay per process; the window procedure finds it here
    private readonly Thread _thread;
    private readonly ManualResetEventSlim _ready = new();
    private Content? _content;
    private nint _hwnd, _listHwnd;

    // Everything below belongs to the overlay's thread.
    private IReadOnlyList<WatcherCard> _cards = [];
    private WatcherLook _look = WatcherLook.Default;
    private string _key = "";
    private float _dpi = 1;
    private int _x, _y, _width, _height, _offset;
    private Win32.RECT _work;
    private bool _shown, _animating;
    private bool _hover, _onList;                  // the pointer is on the strip or its list; on the list
    private Win32.POINT _pointer;                  // in the strip's window
    private readonly WatcherHover _over = new();   // what that does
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
    private readonly Surface _strip = new(), _panel = new();

    // The list of one card's subagents.
    private WatcherList? _list;                    // what it shows; null: it is not on screen
    private string? _listFor;                      // whose subagents those are
    private WatcherCard _listCard;                 // and the card, as listed
    private int? _lit;                             // the row drawn as the one a click opens
    private int _listX, _listY;
    private float _listIn;                         // 0 to 1 as it fades in
    private bool _listShown;
    private string? _listPress;                    // what the button went down on

    /// A click on a session's card, or on one of its subagents that has a thread of its own (null: the
    /// session itself). Runs on the overlay's thread.
    public Action<WatchedSession, WatchedSubagent?>? Jump { get; set; }

    /// A right click on a session's card, at a screen point. Call MenuClosed when the menu is gone:
    /// the cards hold still until then.
    public Action<WatchedSession, int, int>? Menu { get; set; }

    /// The strip was dragged: its new distance from the middle of the screen, in epx.
    public Action<int>? Moved { get; set; }

    /// Where the pointer is on the screen. The self-test moves one of its own, never the real one.
    internal Func<Win32.POINT> Cursor { get; init; } = () => { Win32.GetCursorPos(out var at); return at; };

    /// The two windows, whose subagents are listed and which row is lit, for the self-test. A list that only
    /// fades out is none.
    internal (nint Strip, nint List, string? Listed, int? Lit) Probe => (_hwnd, _listHwnd, _list is not null && _listFor == _over.Listed ? _listFor : null, _lit);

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

    /// The card's menu closed. picked: with a command, which may have brought up a window. Any thread.
    public void MenuClosed(bool picked)
    {
        if (_hwnd != 0) PostMessageW(_hwnd, WM_APP_MENU, picked ? 1 : 0, 0);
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
            const uint style = WS_EX_LAYERED | WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE | WS_EX_TOPMOST;
            _hwnd = CreateWindowExW(style, name, null, WS_POPUP, 0, 0, 0, 0, 0, 0, instance, 0);
            // Owned by the strip: always above it, and gone with it.
            if (_hwnd != 0) _listHwnd = CreateWindowExW(style, name, null, WS_POPUP, 0, 0, 0, 0, _hwnd, 0, instance, 0);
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
        _strip.Dispose();
        _panel.Dispose();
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
        if (hwnd != _hwnd) return hwnd == _listHwnd && hwnd != 0 && OnListMessage(message, lParam);
        switch (message)
        {
            case WM_TIMER when (nuint)wParam == StepTimer:
                Step(hwnd);
                return true;
            case WM_TIMER when (nuint)wParam == ListTimer:
                KillTimer(hwnd, ListTimer);
                Repoint(hwnd);
                return true;
            case WM_TIMER or WM_APP_UPDATE or WM_SETTINGCHANGE or WM_DISPLAYCHANGE:
                Place(hwnd);
                // Open, it may have moved under the pointer; and once a second, a leave that got lost must
                // not keep the cards on the screen.
                if (_over.Open && !_pressed) Repoint(hwnd);
                return true;
            case WM_APP_MENU:
                if (wParam != 0 && _menuFor is { } asked) _over.Clicked(asked);
                _menuFor = null;
                Place(hwnd);
                Repoint(hwnd);
                return true;
            case WM_MOUSEMOVE:
                _pointer = new Win32.POINT { X = (short)(lParam & 0xFFFF), Y = (short)((lParam >> 16) & 0xFFFF) };
                (_hover, _onList) = (true, false);
                Track(hwnd);
                if (_pressed) Drag(hwnd);
                if (!_dragging) Animate(hwnd);
                return true;
            case WM_MOUSELEAVE:
                // Off the strip, or only over to its list.
                if (!_pressed) Repoint(hwnd);
                return true;
            case WM_LBUTTONDOWN:
                _pressed = true;
                _dragging = false;
                _pressAt = Cursor();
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
                else if (CardAt(_pointer.X, _pointer.Y) is { } clicked) Go(clicked);
                Repoint(hwnd);
                return true;
            case WM_RBUTTONUP:
                if (CardAt((short)(lParam & 0xFFFF), (short)((lParam >> 16) & 0xFFFF)) is { } card) OpenMenu(card);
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

    /// A click on a lit row opens that subagent. The rest of the list stands for its card: a click jumps to
    /// the session, and a right click anywhere on it opens the menu. The unseen margin around it only keeps
    /// it open: a click there was meant for what lies under it.
    private bool OnListMessage(uint message, nint lParam)
    {
        switch (message)
        {
            case WM_MOUSEMOVE:
                (_hover, _onList) = (true, true);
                Track(_listHwnd);
                Animate(_hwnd);
                return true;
            case WM_MOUSELEAVE:
                _listPress = null;
                if (!_pressed) Repoint(_hwnd);
                return true;
            case WM_LBUTTONDOWN:
                _listPress = Clicked() is { } pressed ? Name(pressed) : null;
                return true;
            case WM_LBUTTONUP:
                // Where it went down: the rows move up when a subagent above them is done.
                if (Clicked() is { } clicked && Name(clicked) == _listPress)
                {
                    Go(clicked.Card, clicked.Subagent);
                    Repoint(_hwnd);
                }
                _listPress = null;
                return true;
            case WM_RBUTTONUP:
                if (Clicked() is { } asked) OpenMenu(asked.Card);
                return true;
            case WM_MOUSEACTIVATE:
            case WM_CLOSE:   // the strip's to close
                return true;
        }
        return false;

        (WatcherCard Card, WatchedSubagent? Subagent)? Clicked()
        {
            int x = (short)(lParam & 0xFFFF), y = (short)((lParam >> 16) & 0xFFFF);
            if (_list is not { } list || _listFor != _over.Listed || !WatcherArt.OnPanel(list, _dpi, x, y)) return null;
            return (_listCard, RowAt(x, y) is { } row ? _listCard.Session.Subagents[row] : null);
        }

        static string Name((WatcherCard Card, WatchedSubagent? Subagent) on) => $"{on.Card.Session.Id}|{on.Subagent?.Thread?.Id ?? on.Subagent?.Id}";
    }

    /// The row at a point of the list's window, if that subagent has a thread of its own to open.
    private int? RowAt(int x, int y) =>
        _list is { } list && WatcherArt.RowAt(list, _look, _dpi, x, y) is { } row && T3CodeThreads.HasThread(_listCard.Session, _listCard.Session.Subagents[row]) ? row : null;

    /// The row to light: the one under the pointer. None while the menu is up, which is the card's.
    private int? Lit()
    {
        if (!_onList || _menuFor is not null) return null;
        var at = Cursor();
        return RowAt(at.X - _listX, at.Y - _listY);
    }

    /// To the card's session, or to one of its subagents, the list out of the way of the window that comes up.
    private void Go(WatcherCard card, WatchedSubagent? subagent = null)
    {
        _over.Clicked(card.Session.Id);
        Jump?.Invoke(card.Session, subagent);
    }

    /// Asks for one WM_MOUSELEAVE once the pointer leaves the window. Only for a pointer that is on it:
    /// Windows answers at once otherwise.
    private static void Track(nint hwnd)
    {
        var track = new TRACKMOUSEEVENT { cbSize = (uint)sizeof(TRACKMOUSEEVENT), dwFlags = TME_LEAVE, hwndTrack = hwnd };
        TrackMouseEvent(ref track);
    }

    private void OpenMenu(WatcherCard card)
    {
        if (_menuFor is not null || Menu is not { } menu) return;
        // The cards hold as they are while the menu is up, and so does this card's list: the pointer is
        // on the menu, off the strip, and a scan must not move the card it was opened on.
        _menuFor = card.Session.Id;
        if (_over.Listed != _menuFor) _over.CloseList();
        KillTimer(_hwnd, ListTimer);
        Animate(_hwnd);
        var at = Cursor();
        menu(card.Session, at.X, at.Y);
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
                _over.Keep(_cards, _rects, _height, cards);
                (_cards, _look, _key) = (cards, look, key);
                changed = true;
            }
            if (!_pressed)
            {
                var offset = (int)MathF.Round(content.OffsetEpx * dpi);
                if (offset != _offset) (_offset, changed) = (offset, true);
            }
        }

        var (width, height) = _over.Box(_cards, _look, dpi);
        var x = _look.LeftSide ? work.Left : work.Right - width;
        var y = Clamp(work, height, dpi);
        if (x != _x || y != _y || width != _width || height != _height || dpi != _dpi || !Same(work, _work)) changed = true;
        // The window goes to another place, not the pointer: where it is in there now.
        _pointer = new Win32.POINT { X = _pointer.X + _x - x, Y = _pointer.Y + _y - y };
        (_x, _y, _width, _height, _dpi, _work) = (x, y, width, height, dpi, work);

        if (!changed && _shown)
        {
            // Its times go on.
            if (_list is not null) PlaceList();
            return;
        }
        // Its session ended, or the last of its subagents did.
        if (_over.Listed is { } listed && !_cards.Any(c => c.Session.Id == listed && c.Session.Subagents.Count > 0)) _over.CloseList();
        var wasShown = _shown;
        _shown = true;
        Render(hwnd);
        if (!wasShown) ShowWindow(hwnd, SW_SHOWNOACTIVATE);
        if (_list is not null) PlaceList();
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
        CloseList();
        ShowWindow(hwnd, SW_HIDE);
        _over.Reset();
        (_shown, _hover, _onList, _pressed, _dragging) = (false, false, false, false, false);
        _key = "";
        _proximity.Clear();
    }

    /// What the pointer is on, and what follows: whether the cards are open, and whose subagents to list.
    private void Look(nint hwnd)
    {
        if (_menuFor is not null || _dragging) return;
        var was = _over.Open;
        if (_over.Look(_hover && !_onList ? _pointer : null, _onList, _cards, _rects, _look, _dpi, _width, _height, _clock.Elapsed) is { } wait) SetTimer(hwnd, ListTimer, (uint)wait.TotalMilliseconds + 1, 0);
        else KillTimer(hwnd, ListTimer);
        if (_over.Open && !was) _nudging.Clear();   // looked at
    }

    /// After a click, a drag or a menu, and when it left a window, the pointer may be anywhere: look
    /// where it is now. While a menu is up it is on that, and everything holds until MenuClosed.
    private void Repoint(nint hwnd)
    {
        if (_menuFor is not null) return;
        var at = Cursor();
        _pointer = new Win32.POINT { X = at.X - _x, Y = at.Y - _y };
        var under = Win32.WindowFromPoint(at);
        var was = _onList;
        _onList = under == _listHwnd && under != 0 && _listFor is not null && _listFor == _over.Listed;
        _hover = _onList || under == hwnd;
        // Off the list and not toward the strip, where it may be on its way to a card: done with it.
        if (was && !_hover && (_pointer.X < 0 || _pointer.X >= _width)) _over.CloseList();
        Animate(hwnd);
    }

    /// A press that moves more than a few pixels drags the strip up or down.
    private void Drag(nint hwnd)
    {
        var moved = Cursor().Y - _pressAt.Y;
        if (!_dragging && Math.Abs(moved) < 10 * _dpi) return;
        _dragging = true;
        CloseList();
        _offset = _pressOffset + moved;
        _y = Clamp(_work, _height, _dpi);
        Render(hwnd);
    }

    /// The card at a point in the window, or whose marks are there, once it is open enough to read.
    private WatcherCard? CardAt(int x, int y)
    {
        if (WatcherArt.Under(x, y, open: true, _cards, _rects, _look, _dpi, _width) is not { } i || _proximity.GetValueOrDefault(_cards[i].Session.Id) <= 0.3f) return null;
        var r = _rects[i];   // not between two, nor between it and the edge of the screen
        return y >= r.Y && y < r.Bottom && (_look.LeftSide ? x >= r.X : x < r.Right) ? _cards[i] : null;
    }

    /// How open each card should be right now.
    private float[] Targets() =>
        // The card a menu was opened on stands out, unless its list is beside it: then nothing moves.
        _menuFor is { } one && _over.Listed is null
            ? [.. _cards.Select(c => c.Session.Id == one ? 1f : WatcherArt.OpenProximity)]
            : _over.Targets(_cards.Count, _look, _dpi);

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
        Look(hwnd);
        var targets = Targets();
        var share = lively ? (float)(1 - Math.Exp(-elapsed / 0.055)) : 1;
        var (moving, closed) = (false, true);
        for (var i = 0; i < _cards.Count; i++)
        {
            var id = _cards[i].Session.Id;
            var at = _proximity.GetValueOrDefault(id);
            var to = targets[i];
            var next = at + (to - at) * share;
            if (MathF.Abs(to - next) < 0.004f) next = to;
            else moving = true;
            closed &= next == 0;
            _proximity[id] = next;
        }
        _over.Settle(_cards, _look, _dpi, share, closed);
        Render(hwnd);
        moving |= StepList(elapsed, lively);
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
        var poses = Poses();
        _rects = WatcherArt.Draw(_strip.Canvas(_width, _height), _cards, poses, _look, _dpi, _over.Open || _menuFor is not null, _over.Shift(_cards, poses, _look, _dpi));
        _strip.Show(hwnd, _x, _y);
    }

    /// One frame of the list: it fades in sliding out of its card, and fades out. True while it does.
    private bool StepList(double elapsed, bool lively)
    {
        if (_over.Listed is { } open && _listFor != open)
        {
            HideList();   // another card's
            _listFor = open;
            PlaceList();
        }
        if (_list is null) return false;
        var relit = Lit() != _lit;
        if (relit) DrawList();
        var to = _listFor == _over.Listed ? 1f : 0f;
        if (_listIn == to && to > 0)
        {
            if (relit) ShowList();
            return false;
        }
        var step = lively ? (float)(elapsed / 0.12) : 1;
        _listIn = to > _listIn ? MathF.Min(to, _listIn + step) : MathF.Max(to, _listIn - step);
        if (_listIn <= 0 && to <= 0) { HideList(); return false; }   // its first frame may be at 0 as well
        ShowList();
        return _listIn != to;
    }

    /// Lays the list out beside its card, and draws it when anything it says changed.
    private void PlaceList()
    {
        if (_listFor != _over.Listed) return;   // on its way out
        var index = -1;
        for (var i = 0; i < _cards.Count; i++)
            if (_cards[i].Session.Id == _listFor) index = i;
        if (index < 0 || _cards[index].Session.Subagents.Count == 0) return;
        // The panel stays 8 epx clear of the screen's edges; its window reaches past that, unseen.
        var past = (int)((WatcherArt.ListMargin - WatcherArt.PadEdge) * _dpi);
        var list = WatcherArt.List(_cards[index], _look, _dpi, _work.Height + 2 * past, DateTimeOffset.Now);
        // It never gets narrower while it is read, nor shorter under the pointer: with a row less at each
        // end, a pointer on the first would be off it.
        if (_list is not null) list = list with { Width = Math.Max(list.Width, _list.Width), Height = _onList ? Math.Max(list.Height, _list.Height) : list.Height };
        WatcherPose[] poses = [.. Targets().Select(p => new WatcherPose(p))];
        var (left, top) = WatcherArt.ListAt(index, _cards, poses, list, _look, _dpi, _width, _height, _over.Shift(_cards, poses, _look, _dpi));
        var x = _x + (int)MathF.Round(left);
        var y = Math.Clamp(_y + (int)MathF.Round(top), _work.Top - past, Math.Max(_work.Top - past, _work.Bottom + past - list.Height));
        _listCard = _cards[index];
        if (list.Same(_list) && x == _listX && y == _listY) return;
        var redraw = !list.Same(_list);
        (_list, _listX, _listY) = (list, x, y);
        if (redraw) DrawList();
        if (_listIn > 0) ShowList();
    }

    private void DrawList()
    {
        if (_list is not { } list) return;
        _lit = Lit();
        WatcherArt.DrawList(_panel.Canvas(list.Width, list.Height), _listCard, list, _look, _dpi, _lit);
    }

    private void ShowList()
    {
        var eased = 1 - (1 - _listIn) * (1 - _listIn);
        var slide = (int)MathF.Round((1 - eased) * 8 * _dpi);
        _panel.Show(_listHwnd, _look.LeftSide ? _listX - slide : _listX + slide, _listY, (byte)MathF.Round(eased * 255));
        if (!_listShown) ShowWindow(_listHwnd, SW_SHOWNOACTIVATE);
        _listShown = true;
    }

    /// Takes the list off the screen, once it has faded out.
    private void HideList()
    {
        if (_listShown) ShowWindow(_listHwnd, SW_HIDE);
        if (_onList) _hover = false;   // nothing is left under the pointer
        (_list, _listFor, _listIn, _listShown, _onList, _listPress, _lit) = (null, null, 0, false, false, null, null);
    }

    /// No list any more, at once: the strip is dragged or hidden.
    private void CloseList()
    {
        _over.CloseList();
        KillTimer(_hwnd, ListTimer);
        HideList();
    }

    /// A layered window's picture: a canvas to draw on, and the bitmap Windows takes it from.
    private sealed class Surface : IDisposable
    {
        private PixelCanvas? _canvas;
        private nint _dc, _bitmap, _old;
        private uint* _bits;

        /// The canvas at this size: the one there is, or a new one.
        public PixelCanvas Canvas(int width, int height)
        {
            if (_canvas is { } same && same.Width == width && same.Height == height) return same;
            Dispose();
            var header = new Win32.BITMAPINFOHEADER { biSize = (uint)sizeof(Win32.BITMAPINFOHEADER), biWidth = width, biHeight = -height, biPlanes = 1, biBitCount = 32 };
            var dc = Win32.GetDC(0);
            _dc = Win32.CreateCompatibleDC(dc);
            Win32.ReleaseDC(0, dc);
            _bitmap = Win32.CreateDIBSection(_dc, ref header, 0, out var bits, 0, 0);
            _bits = (uint*)bits;
            _old = Win32.SelectObject(_dc, _bitmap);
            return _canvas = new PixelCanvas(width, height);
        }

        /// Hands what was drawn to a window, at a place on the screen.
        public void Show(nint hwnd, int x, int y, byte alpha = 255)
        {
            if (_canvas is not { } canvas) return;
            canvas.Flush();
            var bytes = canvas.Width * canvas.Height * 4L;
            Buffer.MemoryCopy(canvas.Pixels, _bits, bytes, bytes);
            var screen = Win32.GetDC(0);
            try
            {
                var position = new Win32.POINT { X = x, Y = y };
                var size = new SIZE { Width = canvas.Width, Height = canvas.Height };
                var source = new Win32.POINT();
                var blend = new BLENDFUNCTION { BlendOp = 0, SourceConstantAlpha = alpha, AlphaFormat = 1 /* AC_SRC_ALPHA */ };
                UpdateLayeredWindow(hwnd, screen, &position, &size, _dc, &source, 0, &blend, 2 /* ULW_ALPHA */);
            }
            finally { Win32.ReleaseDC(0, screen); }
        }

        public void Dispose()
        {
            _canvas?.Dispose();
            _canvas = null;
            if (_dc == 0) return;
            Win32.SelectObject(_dc, _old);
            Win32.DeleteObject(_bitmap);
            Win32.DeleteDC(_dc);
            (_dc, _bitmap, _old) = (0, 0, 0);
            _bits = null;
        }
    }

    /// Windows' "Animation effects" (Settings > Accessibility > Visual effects).
    private static bool AnimationsOn()
    {
        int on = 1;
        return !SystemParametersInfoW(SPI_GETCLIENTAREAANIMATION, 0, &on, 0) || on != 0;
    }

    /// A full-screen app or a presentation: nothing floats over it.
    internal static bool FullScreenAppRunning() =>
        SHQueryUserNotificationState(out var state) == 0 && state is 2 or 3 or 4;   // BUSY, D3D_FULL_SCREEN, PRESENTATION_MODE

    private const uint WS_POPUP = 0x80000000;
    private const uint WS_EX_LAYERED = 0x80000, WS_EX_TOOLWINDOW = 0x80, WS_EX_NOACTIVATE = 0x8000000, WS_EX_TOPMOST = 0x8;
    private const uint WM_DESTROY = 0x2, WM_CLOSE = 0x10, WM_SETTINGCHANGE = 0x1A, WM_DISPLAYCHANGE = 0x7E, WM_TIMER = 0x113;
    private const uint WM_MOUSEMOVE = 0x200, WM_LBUTTONDOWN = 0x201, WM_LBUTTONUP = 0x202, WM_RBUTTONUP = 0x205, WM_MOUSELEAVE = 0x2A3, WM_MOUSEACTIVATE = 0x21;
    private const uint WM_APP_UPDATE = 0x8001, WM_APP_MENU = 0x8002, TME_LEAVE = 0x2, SPI_GETCLIENTAREAANIMATION = 0x1042;
    private const nuint PlaceTimer = 1, StepTimer = 2, ListTimer = 3;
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
    [LibraryImport("user32.dll")] private static partial nint LoadCursorW(nint instance, nint name);
    [LibraryImport("shell32.dll")] private static partial int SHQueryUserNotificationState(out int state);
}
