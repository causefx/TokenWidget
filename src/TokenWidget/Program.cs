using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.Windows.AppLifecycle;

namespace TokenWidget;

/// One TokenWidget per database: a second launch (Start menu, the tray at sign-in) hands over to
/// the running copy and quits, so the API is polled once and the widget has one provider.
public static partial class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        // First, before the single-instance check: the installer and updater start the exe with
        // their own arguments, and these hooks run and exit without ever reaching a running copy.
        Velopack.VelopackApp.Build()
            .OnBeforeUninstallFastCallback(_ => AppUpdates.BeforeUninstall())
            .Run();
        WinRT.ComWrappersSupport.InitializeComWrappers();
        // One key per database: a test copy (APP_STORE in %TEMP%) runs next to the real app.
        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(AppPaths.Store.ToLowerInvariant())))[..12];
        var main = AppInstance.FindOrRegisterForKey("main-" + hash);
        if (!main.IsCurrent && Widgets.WidgetServer.StartedByWidgetsBoard)
        {
            // COM only hands the board a provider from the copy it started itself: the running copy
            // hands over (quits) and this one serves the board, the tray, and the window from now on.
            var previous = main.ProcessId;
            AgentLog.Line($"HANDOVER the Widgets board started a COM server; asking {previous} to quit");
            Redirect(main);
            try { using var p = System.Diagnostics.Process.GetProcessById((int)previous); p.WaitForExit(10_000); }
            catch (ArgumentException) { } // already gone
            main = AppInstance.FindOrRegisterForKey("main-" + hash);
        }
        if (!main.IsCurrent)
        {
            Redirect(main);
            return 0;
        }
        main.Activated += (_, e) => App.OnActivatedAgain(e);
        Application.Start(p =>
        {
            SynchronizationContext.SetSynchronizationContext(new DispatcherQueueSynchronizationContext(DispatcherQueue.GetForCurrentThread()));
            _ = new App();
        });
        return 0;
    }

    /// The redirect runs on another thread while this STA thread waits with
    /// CoWaitForMultipleObjects, as in Microsoft's sample. A plain Wait() here can deadlock.
    private static void Redirect(AppInstance target)
    {
        var activation = AppInstance.GetCurrent().GetActivatedEventArgs();
        // The user just started this process, so it may hand the foreground to the running copy.
        AllowSetForegroundWindow(target.ProcessId);
        using var done = new ManualResetEvent(false);
        Task.Run(() =>
        {
            target.RedirectActivationToAsync(activation).AsTask().Wait();
            done.Set();
        });
        CoWaitForMultipleObjects(0, 0xFFFFFFFF, 1, [done.SafeWaitHandle.DangerousGetHandle()], out _);
    }

    [LibraryImport("ole32.dll")]
    private static partial int CoWaitForMultipleObjects(uint flags, uint timeout, uint count, nint[] handles, out uint index);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool AllowSetForegroundWindow(uint processId);
}
