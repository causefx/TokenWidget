using System.Runtime.InteropServices;
using Microsoft.Windows.Widgets.Providers;
using WinRT;

namespace TokenWidget.Widgets;

/// Makes this process the COM server for UsageWidgetProvider, so the Widgets board can reach it.
/// When the app is not running, the board starts TokenWidget.exe -RegisterProcessAsComServer
/// (see Package/AppxManifest.xml); when it is, the board connects to this copy.
/// The board only looks for providers in packages: without the TokenWidget package registered
/// (tools/register-widget.ps1), this does nothing harmful and nobody calls it.
public static partial class WidgetServer
{
    public static bool StartedByWidgetsBoard => Environment.GetCommandLineArgs().Any(a => a.Equals("-RegisterProcessAsComServer", StringComparison.OrdinalIgnoreCase));

    /// True when the process runs with the TokenWidget package identity.
    public static bool HasPackageIdentity
    {
        get
        {
            uint length = 0;
            // ERROR_INSUFFICIENT_BUFFER (122) means there is a package; APPMODEL_ERROR_NO_PACKAGE (15700) means none.
            unsafe { return GetCurrentPackageFullName(ref length, null) == 122; }
        }
    }

    private static uint _cookie;
    private static Factory? _factory;

    public static UsageWidgetProvider? Provider { get; private set; }

    public static bool Register(UsageWidgetProvider provider)
    {
        Provider = provider;
        _factory = new Factory(provider);
        var clsid = Guid.Parse(UsageWidgetProvider.ClassId);
        var hr = CoRegisterClassObject(clsid, _factory, CLSCTX_LOCAL_SERVER, REGCLS_MULTIPLEUSE, out _cookie);
        if (hr != 0) AgentLog.Line($"WIDGET CoRegisterClassObject failed 0x{hr:X8}");
        return hr == 0;
    }

    public static void Unregister()
    {
        if (_cookie != 0) CoRevokeClassObject(_cookie);
        _cookie = 0;
    }

    private const uint CLSCTX_LOCAL_SERVER = 0x4, REGCLS_MULTIPLEUSE = 0x1;
    private const int E_NOINTERFACE = unchecked((int)0x80004002), CLASS_E_NOAGGREGATION = unchecked((int)0x80040110);

    [ComImport]
    [Guid("00000001-0000-0000-C000-000000000046")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IClassFactory
    {
        [PreserveSig] int CreateInstance(nint outer, ref Guid iid, out nint result);
        [PreserveSig] int LockServer([MarshalAs(UnmanagedType.Bool)] bool doLock);
    }

    [ComVisible(true)]
    private sealed class Factory(UsageWidgetProvider provider) : IClassFactory
    {
        public int CreateInstance(nint outer, ref Guid iid, out nint result)
        {
            result = 0;
            if (outer != 0) return CLASS_E_NOAGGREGATION;
            // One provider for the whole process: every widget the board shows shares the poller.
            var unknown = MarshalInspectable<IWidgetProvider>.FromManaged(provider);
            try
            {
                var hr = Marshal.QueryInterface(unknown, in iid, out result);
                AgentLog.Line($"WIDGET provider requested ({iid}): 0x{hr:X8}");
                return hr == 0 ? 0 : E_NOINTERFACE;
            }
            finally { Marshal.Release(unknown); }
        }

        public int LockServer(bool doLock) => 0;
    }

#pragma warning disable SYSLIB1054 // Built-in COM marshals the factory; LibraryImport cannot.
    [DllImport("ole32.dll")]
    private static extern int CoRegisterClassObject([MarshalAs(UnmanagedType.LPStruct)] Guid clsid,
        [MarshalAs(UnmanagedType.IUnknown)] object unknown, uint context, uint flags, out uint cookie);

    [DllImport("ole32.dll")]
    private static extern int CoRevokeClassObject(uint cookie);
#pragma warning restore SYSLIB1054

    [LibraryImport("kernel32.dll")]
    private static unsafe partial int GetCurrentPackageFullName(ref uint length, char* name);
}
