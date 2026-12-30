using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32;
using TokenWidget.Core.Activity;

namespace TokenWidget.UI;

/// The processes running on this PC, as far as the agent watchers need them: whether a session's
/// process is still there, and what started it.
internal static unsafe partial class Processes
{
    /// When a process started, or null when no process has the pid (or it can't be asked).
    public static DateTimeOffset? Started(int pid)
    {
        var handle = OpenProcess(0x1000 /* PROCESS_QUERY_LIMITED_INFORMATION */, false, (uint)pid);
        if (handle == 0) return null;
        try
        {
            if (!GetProcessTimes(handle, out var created, out var exited, out _, out _)) return null;
            // A handle someone else holds keeps an ended process around: it has an exit time.
            if (GetExitCodeProcess(handle, out var code) && code != 259 /* STILL_ACTIVE */ && exited != 0) return null;
            return DateTimeOffset.FromFileTime(created);
        }
        catch (ArgumentOutOfRangeException) { return null; }
        finally { CloseHandle(handle); }
    }

    /// Every process: its parent and its exe's name ("Code.exe").
    public static Dictionary<int, (int Parent, string Exe)> All()
    {
        var all = new Dictionary<int, (int, string)>();
        var snapshot = CreateToolhelp32Snapshot(0x2 /* TH32CS_SNAPPROCESS */, 0);
        if (snapshot == -1) return all;
        try
        {
            var entry = new PROCESSENTRY32W { dwSize = (uint)sizeof(PROCESSENTRY32W) };
            for (var more = Process32FirstW(snapshot, ref entry); more; more = Process32NextW(snapshot, ref entry))
                all[(int)entry.th32ProcessID] = ((int)entry.th32ParentProcessID, new string(entry.szExeFile));
        }
        finally { CloseHandle(snapshot); }
        return all;
    }

    /// A process, then what started it, then what started that: nearest first.
    public static List<int> Chain(int pid, IReadOnlyDictionary<int, (int Parent, string Exe)> all)
    {
        var chain = new List<int>();
        for (var at = pid; at > 4 && chain.Count < 24 && !chain.Contains(at); at = all.TryGetValue(at, out var p) ? p.Parent : 0) chain.Add(at);
        return chain;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PROCESSENTRY32W
    {
        public uint dwSize, cntUsage, th32ProcessID;
        public nuint th32DefaultHeapID;
        public uint th32ModuleID, cntThreads, th32ParentProcessID;
        public int pcPriClassBase;
        public uint dwFlags;
        public fixed char szExeFile[260];
    }

    [LibraryImport("kernel32.dll")] private static partial nint OpenProcess(uint access, [MarshalAs(UnmanagedType.Bool)] bool inherit, uint pid);
    [LibraryImport("kernel32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool CloseHandle(nint handle);
    [LibraryImport("kernel32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool GetProcessTimes(nint process, out long created, out long exited, out long kernel, out long user);
    [LibraryImport("kernel32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool GetExitCodeProcess(nint process, out uint code);
    [LibraryImport("kernel32.dll")] private static partial nint CreateToolhelp32Snapshot(uint flags, uint pid);
    [LibraryImport("kernel32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool Process32FirstW(nint snapshot, ref PROCESSENTRY32W entry);
    [LibraryImport("kernel32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool Process32NextW(nint snapshot, ref PROCESSENTRY32W entry);
}

/// A click on a watcher: brings the session's terminal or editor to the front.
///
/// A session started by the VS Code extension (or a fork's: Cursor, Windsurf, VSCodium) opens on its
/// own panel through the extension's link, and one T3 Code runs on its thread there through T3 Code's:
/// so does a subagent that has a thread of its own. Any other one runs in a console, and Windows says which
/// window shows a console: a classic console window is the window itself, and a pseudo console
/// (Windows Terminal, an editor's terminal) is owned by the window it is drawn in. With no console to
/// go by, the nearest app up the chain of what started the session comes to the front.
/// In Windows Terminal that is the session's window, not its tab: Windows has no call to pick a tab.
internal static unsafe partial class SessionJump
{
    /// The entrypoint Claude Code writes for a session its VS Code extension started.
    public const string EditorEntrypoint = "claude-vscode";

    /// The editors that run the extension, by exe, with the link scheme each one answers to.
    private static readonly (string Exe, string Scheme)[] Editors =
    [
        ("Code.exe", "vscode"), ("Code - Insiders.exe", "vscode-insiders"), ("Cursor.exe", "cursor"),
        ("Windsurf.exe", "windsurf"), ("VSCodium.exe", "vscodium"),
    ];

    /// subagent: the one to open, not the session. Off the UI thread: it lists every process, and may read
    /// T3 Code's database. True when something came to the front.
    public static bool Go(WatchedSession session, WatchedSubagent? subagent = null)
    {
        var all = Processes.All();
        var chain = Processes.Chain(session.Pid, all);
        // What Explorer started is the app; Explorer itself is the desktop, never a session's window.
        var shell = chain.FindIndex(pid => all.TryGetValue(pid, out var p) && p.Exe.Equals("explorer.exe", StringComparison.OrdinalIgnoreCase));
        if (shell >= 0) chain.RemoveRange(shell, chain.Count - shell);
        var link = Taken(T3CodeThreads.Scheme) ? AgentWatch.ThreadLink(session, subagent) : null;
        link ??= EditorLink(session, [.. chain.Select(pid => all.TryGetValue(pid, out var p) ? p.Exe : "")]);
        if (link is not null)
        {
            // The app's window first: an editor that is already running takes the link without coming to
            // the front, and it opens the session in the window used last, so this one. T3 Code comes by
            // itself, but only once a second copy of it has started and handed the link over.
            var editor = AppWindow(chain, session.ProjectName);
            if (editor != 0) Activate(editor);
            try
            {
                Process.Start(new ProcessStartInfo(link) { UseShellExecute = true });
                return true;
            }
            catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException)
            {
                AgentLog.Line($"WATCHERS link failed: {e.Message}");
                if (editor != 0) return true;
            }
        }
        var window = ConsoleHost(chain);
        if (window == 0) window = AppWindow(chain, session.ProjectName);
        if (window == 0) return false;
        Activate(window);
        return true;
    }

    /// Whether an app on this PC opens links of this kind. T3 Code's desktop app does, its server alone does
    /// not, and for a link nobody takes Windows offers to look for an app.
    private static bool Taken(string scheme)
    {
        using var command = Registry.ClassesRoot.OpenSubKey($@"{scheme}\shell\open\command");
        return command is not null;
    }

    /// "vscode://anthropic.claude-code/open?session=<id>" for a session the extension started, in the
    /// scheme of the editor among what started it (VS Code when none is known). Null for any other session.
    public static string? EditorLink(WatchedSession session, IReadOnlyList<string> chainExes)
    {
        if (session.Entrypoint != EditorEntrypoint || !IsSessionId(session.Id)) return null;
        var scheme = "vscode";
        foreach (var exe in chainExes)
            if (Editors.FirstOrDefault(e => e.Exe.Equals(exe, StringComparison.OrdinalIgnoreCase)) is { Scheme: { } known })
            {
                scheme = known;
                break;
            }
        return $"{scheme}://anthropic.claude-code/open?session={session.Id}";
    }

    /// Letters, digits and dashes only: the id goes into a link.
    public static bool IsSessionId(string id) => id.Length is >= 8 and <= 64 && id.All(c => char.IsAsciiLetterOrDigit(c) || c == '-');

    /// The window showing the console the session runs in. For a console window Windows reports the
    /// process that owns the console (the shell, or Claude Code itself), so one of the chain's.
    private static nint ConsoleHost(List<int> chain)
    {
        nint best = 0;
        var nearest = int.MaxValue;
        var name = stackalloc char[64];
        var seen = 0;
        for (var hwnd = GetTopWindow(0); hwnd != 0 && seen < 8192; hwnd = GetWindow(hwnd, 2 /* GW_HWNDNEXT */), seen++)
        {
            var length = GetClassNameW(hwnd, name, 64);
            var kind = new ReadOnlySpan<char>(name, length);
            if (!kind.SequenceEqual("PseudoConsoleWindow") && !kind.SequenceEqual("ConsoleWindowClass")) continue;
            Win32.GetWindowThreadProcessId(hwnd, out var pid);
            var place = chain.IndexOf((int)pid);
            if (place < 0 || place >= nearest) continue;
            var shown = IsWindowVisible(hwnd) ? hwnd : GetAncestor(hwnd, 3 /* GA_ROOTOWNER */);
            if (shown == 0 || shown == hwnd && !IsWindowVisible(hwnd) || !IsWindowVisible(shown)) continue;
            (best, nearest) = (shown, place);
        }
        return best;
    }

    /// The first app up the chain with a window of its own on screen. An app with several windows
    /// (an editor with a window per folder) gives the one whose title names the session's folder,
    /// or else the one used last.
    private static nint AppWindow(List<int> chain, string folderName)
    {
        var windows = new Dictionary<int, (nint Last, nint Named)>();
        var title = stackalloc char[512];
        var seen = 0;
        for (var hwnd = GetTopWindow(0); hwnd != 0 && seen < 8192; hwnd = GetWindow(hwnd, 2), seen++)
        {
            if (!IsWindowVisible(hwnd) || GetWindow(hwnd, 4 /* GW_OWNER */) != 0) continue;
            if ((GetWindowLongPtrW(hwnd, -20 /* GWL_EXSTYLE */) & 0x80 /* WS_EX_TOOLWINDOW */) != 0) continue;
            var length = GetWindowTextW(hwnd, title, 512);
            if (length == 0) continue;
            Win32.GetWindowThreadProcessId(hwnd, out var pid);
            if (!chain.Contains((int)pid)) continue;
            var named = folderName.Length > 0 && new ReadOnlySpan<char>(title, length).Contains(folderName, StringComparison.OrdinalIgnoreCase);
            var found = windows.GetValueOrDefault((int)pid);
            // The first is the topmost: the one used last.
            windows[(int)pid] = (found.Last != 0 ? found.Last : hwnd, found.Named != 0 || !named ? found.Named : hwnd);
        }
        foreach (var pid in chain)
            if (windows.TryGetValue(pid, out var found)) return found.Named != 0 ? found.Named : found.Last;
        return 0;
    }

    private static void Activate(nint hwnd)
    {
        if (IsIconic(hwnd)) ShowWindow(hwnd, 9 /* SW_RESTORE */);
        Win32.SetForegroundWindow(hwnd);
        // The click on the strip was this app's input, so Windows lets it hand the focus on. If it
        // did not take, Alt+Tab's own call does.
        if (Win32.GetForegroundWindow() != hwnd) SwitchToThisWindow(hwnd, true);
    }

    [LibraryImport("user32.dll")] private static partial nint GetTopWindow(nint hwnd);
    [LibraryImport("user32.dll")] private static partial nint GetWindow(nint hwnd, uint command);
    [LibraryImport("user32.dll")] private static partial nint GetAncestor(nint hwnd, uint flags);
    [LibraryImport("user32.dll")] private static partial int GetClassNameW(nint hwnd, char* name, int max);
    [LibraryImport("user32.dll")] private static partial int GetWindowTextW(nint hwnd, char* text, int max);
    [LibraryImport("user32.dll")] private static partial nint GetWindowLongPtrW(nint hwnd, int index);
    [LibraryImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool IsWindowVisible(nint hwnd);
    [LibraryImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool IsIconic(nint hwnd);
    [LibraryImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool ShowWindow(nint hwnd, int command);
    [LibraryImport("user32.dll")] private static partial void SwitchToThisWindow(nint hwnd, [MarshalAs(UnmanagedType.Bool)] bool altTab);
}

/// Keeps the PC awake while a watched session works (Settings > Agent watchers): a power request,
/// which Windows lists under "powercfg /requests" with its reason. The display may still turn off.
internal static unsafe partial class KeepAwake
{
    private static nint _request;
    private static bool _on;
    private static readonly Lock Gate = new();

    public static bool IsOn => _on;

    public static void Set(bool on)
    {
        lock (Gate)
        {
            if (on == _on) return;
            if (_request == 0)
            {
                fixed (char* reason = "A Claude Code session is working")
                {
                    var context = new REASON_CONTEXT { Version = 0, Flags = 1 /* POWER_REQUEST_CONTEXT_SIMPLE_STRING */, Reason = (nint)reason };
                    _request = PowerCreateRequest(in context);
                }
                if (_request is 0 or -1) { _request = 0; return; }
            }
            if (on ? PowerSetRequest(_request, 1 /* PowerRequestSystemRequired */) : PowerClearRequest(_request, 1)) _on = on;
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct REASON_CONTEXT
    {
        public uint Version, Flags;
        public nint Reason, Unused1, Unused2;
    }

    [LibraryImport("kernel32.dll")] private static partial nint PowerCreateRequest(in REASON_CONTEXT context);
    [LibraryImport("kernel32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool PowerSetRequest(nint request, int type);
    [LibraryImport("kernel32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool PowerClearRequest(nint request, int type);
}
