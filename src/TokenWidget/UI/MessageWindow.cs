using System.Runtime.InteropServices;

namespace TokenWidget.UI;

/// A hidden window that receives Win32 messages on the UI thread.
/// messageOnly: true for hotkeys and the clipboard. A tray icon needs false:
/// message-only windows get no broadcasts, and the tray sends "TaskbarCreated" as one.
internal sealed unsafe partial class MessageWindow : IDisposable
{
    private static readonly Dictionary<nint, MessageWindow> Live = [];
    private static ushort _atom;

    public nint Handle { get; }

    /// Return true when the message was handled.
    public Func<uint, nint, nint, bool>? Handler { get; set; }

    public MessageWindow(bool messageOnly = true)
    {
        var instance = GetModuleHandleW(null);
        if (_atom == 0)
        {
            fixed (char* name = "TokenWidgetMessageWindow")
            {
                var wc = new WNDCLASSEXW { cbSize = (uint)sizeof(WNDCLASSEXW), lpfnWndProc = &WndProc, hInstance = instance, lpszClassName = name };
                _atom = RegisterClassExW(in wc);
            }
        }
        Handle = CreateWindowExW(0, _atom, 0, 0, 0, 0, 0, 0, messageOnly ? HWND_MESSAGE : 0, 0, instance, 0);
        Live[Handle] = this;
    }

    public void Dispose()
    {
        Live.Remove(Handle);
        DestroyWindow(Handle);
    }

    [UnmanagedCallersOnly]
    private static nint WndProc(nint hwnd, uint message, nint wParam, nint lParam)
    {
        // An exception that leaves this method ends the process. Catch everything.
        try
        {
            if (Live.TryGetValue(hwnd, out var window) && window.Handler?.Invoke(message, wParam, lParam) == true) return 0;
        }
        catch (Exception e)
        {
            AgentLog.Line($"MessageWindow handler failed: {e}");
        }
        return DefWindowProcW(hwnd, message, wParam, lParam);
    }

    private const nint HWND_MESSAGE = -3;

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
    [LibraryImport("user32.dll", SetLastError = true)]
    private static partial nint CreateWindowExW(uint exStyle, nint className, nint windowName, uint style, int x, int y, int width, int height, nint parent, nint menu, nint instance, nint param);
    [LibraryImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool DestroyWindow(nint hwnd);
    [LibraryImport("user32.dll")] private static partial nint DefWindowProcW(nint hwnd, uint message, nint wParam, nint lParam);
}
