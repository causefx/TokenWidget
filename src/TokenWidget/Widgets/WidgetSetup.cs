using Microsoft.Win32;
using Windows.Management.Deployment;

namespace TokenWidget.Widgets;

/// Puts the widget on the board for an installed copy (Setup.exe), from Settings > Widgets board.
/// The board only lists apps with package identity, which an unsigned app gets from a sparse package
/// registered in Developer Mode, as tools/register-widget.ps1 does for a build. The release carries
/// the package in WidgetPackage\ next to the exe; it is copied to the data folder first, because an
/// update replaces the app folder and the registered package must stay where it was registered.
/// The exe's folder (Velopack's current\) keeps its path across updates, so one registration lasts.
public static class WidgetSetup
{
    private const string PackageName = "TokenWidget";

    private static string Template => Path.Combine(AppContext.BaseDirectory, "WidgetPackage");

    private static string Staged => Path.Combine(AppPaths.Folder, "WidgetPackage");

    /// This copy carries the package (a release build), so Settings can offer to set the widget up.
    public static bool CanSetUp => File.Exists(Path.Combine(Template, "AppxManifest.xml"));

    /// Settings > System > For developers. Without it Windows only registers signed packages.
    public static bool DeveloperMode =>
        Registry.GetValue(@"HKEY_LOCAL_MACHINE\SOFTWARE\Microsoft\Windows\CurrentVersion\AppModelUnlock", "AllowDevelopmentWithoutDevLicense", 0) is 1;

    /// Registers the package. Null on success, otherwise what went wrong in Windows' words.
    public static async Task<string?> RegisterAsync()
    {
        try
        {
            if (Directory.Exists(Staged)) Directory.Delete(Staged, recursive: true);
            CopyFolder(Template, Staged);
            var options = new RegisterPackageOptions
            {
                ExternalLocationUri = new Uri(AppContext.BaseDirectory),
                DeveloperMode = true,
                ForceUpdateFromAnyVersion = true,
            };
            var result = await new PackageManager().RegisterPackageByUriAsync(new Uri(Path.Combine(Staged, "AppxManifest.xml")), options);
            if (result.IsRegistered) return null;
            AgentLog.Line($"WIDGET setup failed: {result.ErrorText} ({result.ExtendedErrorCode?.HResult:X8})");
            return result.ErrorText;
        }
        catch (Exception e)
        {
            AgentLog.Line($"WIDGET setup failed: {e.Message}");
            return e.Message;
        }
    }

    /// Removes the package this copy registered, at uninstall. A package registered for a build
    /// (tools/register-widget.ps1) lives somewhere else and stays.
    public static void Unregister()
    {
        var manager = new PackageManager();
        var ours = Path.TrimEndingDirectorySeparator(Path.GetFullPath(Staged));
        foreach (var package in manager.FindPackagesForUser(string.Empty).Where(p => p.Id.Name == PackageName).ToList())
        {
            var at = Path.TrimEndingDirectorySeparator(Path.GetFullPath(package.InstalledPath));
            if (!string.Equals(at, ours, StringComparison.OrdinalIgnoreCase)) continue;
            manager.RemovePackageAsync(package.Id.FullName).AsTask().Wait(TimeSpan.FromSeconds(20));
        }
    }

    private static void CopyFolder(string from, string to)
    {
        Directory.CreateDirectory(to);
        foreach (var file in Directory.GetFiles(from)) File.Copy(file, Path.Combine(to, Path.GetFileName(file)), overwrite: true);
        foreach (var dir in Directory.GetDirectories(from)) CopyFolder(dir, Path.Combine(to, Path.GetFileName(dir)));
    }
}
