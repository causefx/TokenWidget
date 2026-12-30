using System.Runtime.InteropServices;

namespace TokenWidget.UI;

/// The Windows counterpart of TokenEater's menu bar item: an icon in the notification area
/// whose tooltip reads "Session 42% · Week 18%", with a menu. Shell_NotifyIcon on a hidden top-level window.
/// Never created in test runs: Windows remembers every icon it has seen, per exe path, for good.
internal sealed unsafe partial class TrayIcon : IDisposable
{
    private const uint WM_TRAY = 0x8001, NIM_ADD = 0, NIM_MODIFY = 1, NIM_DELETE = 2, NIM_SETVERSION = 4;
    private const uint NIF_MESSAGE = 0x1, NIF_ICON = 0x2, NIF_TIP = 0x4, NIF_SHOWTIP = 0x80;
    private const uint NIN_SELECT = 0x400, NIN_KEYSELECT = 0x401, WM_CONTEXTMENU = 0x7B;
    private readonly MessageWindow _window = new(messageOnly: false);   // must see "TaskbarCreated"
    private readonly uint _taskbarCreated = RegisterWindowMessageW("TaskbarCreated");
    private readonly nint _appIcon;
    private readonly uint _id;
    private nint _icon, _drawn;
    private string _tip;

    /// The taskbar's theme or accent changed (WM_SETTINGCHANGE): redraw what is drawn for it.
    public Action? SettingChanged { get; set; }

    /// Left click or Enter on the icon.
    public Action? Open { get; set; }

    /// Right-click menu, built when it opens.
    public Func<List<TrayMenuItem>>? Menu { get; set; }

    /// The size Windows draws tray icons at, in pixels.
    public static int IconSize => GetSystemMetricsForDpi(49 /* SM_CXSMICON */, GetDpiForSystem());

    /// id: one per icon of this app (1, 2, ...). Windows remembers "show on the taskbar" per id.
    public TrayIcon(string icoPath, string tip, uint id = 1)
    {
        _id = id;
        _appIcon = _icon = LoadImageW(0, icoPath, 1 /* IMAGE_ICON */, IconSize, IconSize, 0x10 /* LR_LOADFROMFILE */);
        _tip = tip;
        _window.Handler = OnMessage;
        Add();
    }

    private void Add()
    {
        var data = Data(NIF_MESSAGE | NIF_ICON | NIF_TIP | NIF_SHOWTIP);
        Shell_NotifyIconW(NIM_ADD, ref data);
        data.uVersion = 4;                                   // NOTIFYICON_VERSION_4
        Shell_NotifyIconW(NIM_SETVERSION, ref data);
    }

    /// Live status without opening anything. Up to 127 characters; newlines start new lines.
    public void SetTip(string tip)
    {
        if (tip == _tip) return;
        _tip = tip;
        var data = Data(NIF_TIP | NIF_SHOWTIP);
        Shell_NotifyIconW(NIM_MODIFY, ref data);
    }

    /// A drawn icon (the tray takes ownership and destroys the previous one), or 0 for the app icon.
    public void SetIcon(nint icon)
    {
        var previous = _drawn;
        _drawn = icon;
        _icon = icon != 0 ? icon : _appIcon;
        var data = Data(NIF_ICON);
        Shell_NotifyIconW(NIM_MODIFY, ref data);
        if (previous != 0) DestroyIcon(previous);
    }

    private NOTIFYICONDATAW Data(uint flags)
    {
        var data = new NOTIFYICONDATAW { cbSize = (uint)sizeof(NOTIFYICONDATAW), hWnd = _window.Handle, uID = _id, uFlags = flags, uCallbackMessage = WM_TRAY, hIcon = _icon };
        var text = _tip.AsSpan();
        text[..Math.Min(text.Length, 127)].CopyTo(new Span<char>(data.szTip, 128));
        return data;
    }

    private bool OnMessage(uint message, nint wParam, nint lParam)
    {
        if (message == _taskbarCreated) { Add(); return true; }    // Explorer restarted
        if (message == 0x1A /* WM_SETTINGCHANGE */) { SettingChanged?.Invoke(); return false; }
        if (message != WM_TRAY) return false;
        switch ((uint)(lParam & 0xFFFF))
        {
            case NIN_SELECT or NIN_KEYSELECT:
                Open?.Invoke();
                break;
            case WM_CONTEXTMENU:                                    // right click, Shift+F10, menu key
                ShowMenu((short)(wParam & 0xFFFF), (short)((wParam >> 16) & 0xFFFF));
                break;
        }
        return true;
    }

    /// The right-click menu at a screen point (the taskbar label shows it too). UI thread.
    public void ShowMenu(int x, int y) => ShowMenu(x, y, Menu?.Invoke() ?? []);

    /// Another menu at a screen point, such as an agent watcher's. True when a command was picked. UI thread.
    public bool ShowMenu(int x, int y, List<TrayMenuItem> items)
    {
        var menu = CreatePopupMenu();
        for (var i = 0; i < items.Count; i++)
        {
            var flags = items[i].Label == "-" ? 0x800u /* MF_SEPARATOR */
                : (items[i].Enabled ? 0u : 0x1u /* MF_GRAYED */) | (items[i].Checked ? 0x8u /* MF_CHECKED */ : 0u);
            AppendMenuW(menu, flags, (nuint)(i + 1), items[i].Label == "-" ? null : items[i].Label);
        }
        // Without these two calls the menu stays open when the user clicks elsewhere.
        SetForegroundWindow(_window.Handle);
        var chosen = TrackPopupMenuEx(menu, 0x100 /* TPM_RETURNCMD */ | 0x2 /* TPM_RIGHTBUTTON */, x, y, _window.Handle, 0);
        PostMessageW(_window.Handle, 0 /* WM_NULL */, 0, 0);
        DestroyMenu(menu);
        if (chosen > 0) items[chosen - 1].Run?.Invoke();
        return chosen > 0;
    }

    public void Dispose()
    {
        var data = Data(0);
        Shell_NotifyIconW(NIM_DELETE, ref data);
        DestroyIcon(_appIcon);
        if (_drawn != 0) DestroyIcon(_drawn);
        _window.Dispose();
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NOTIFYICONDATAW
    {
        public uint cbSize;
        public nint hWnd;
        public uint uID, uFlags, uCallbackMessage;
        public nint hIcon;
        public fixed char szTip[128];
        public uint dwState, dwStateMask;
        public fixed char szInfo[256];
        public uint uVersion;
        public fixed char szInfoTitle[64];
        public uint dwInfoFlags;
        public Guid guidItem;
        public nint hBalloonIcon;
    }

    [LibraryImport("shell32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool Shell_NotifyIconW(uint message, ref NOTIFYICONDATAW data);
    [LibraryImport("user32.dll", StringMarshalling = StringMarshalling.Utf16)] private static partial uint RegisterWindowMessageW(string name);
    [LibraryImport("user32.dll", StringMarshalling = StringMarshalling.Utf16)] private static partial nint LoadImageW(nint instance, string name, uint type, int cx, int cy, uint flags);
    [LibraryImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool DestroyIcon(nint icon);
    [LibraryImport("user32.dll")] private static partial int GetSystemMetricsForDpi(int index, uint dpi);
    [LibraryImport("user32.dll")] private static partial uint GetDpiForSystem();
    [LibraryImport("user32.dll")] private static partial nint CreatePopupMenu();
    [LibraryImport("user32.dll", StringMarshalling = StringMarshalling.Utf16)] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool AppendMenuW(nint menu, uint flags, nuint id, string? text);
    [LibraryImport("user32.dll")] private static partial int TrackPopupMenuEx(nint menu, uint flags, int x, int y, nint hwnd, nint tpm);
    [LibraryImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool DestroyMenu(nint menu);
    [LibraryImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool PostMessageW(nint hwnd, uint message, nint wParam, nint lParam);
    [LibraryImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool SetForegroundWindow(nint hwnd);
}

/// A line of the tray menu: "-" is a separator, a disabled line is a caption, a checked one has a check mark.
public readonly record struct TrayMenuItem(string Label, Action? Run = null, bool Enabled = true, bool Checked = false)
{
    public static readonly TrayMenuItem Separator = new("-", Enabled: false);
}
