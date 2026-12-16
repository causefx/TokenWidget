using Microsoft.Win32;

namespace TokenWidget.UI;

/// Start TokenWidget at sign-in, quietly in the tray, through the user's Run key. No admin rights.
public static class LoginItem
{
    private const string Name = "TokenWidget";
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string ApprovedKey = @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run";

    /// The installed exe, never a build folder.
    private static string Command => $"\"{Path.Combine(AppContext.BaseDirectory, Name + ".exe")}\" --login";

    /// On only when the Run value exists and Task Manager has not turned it off.
    public static bool IsOn
    {
        get
        {
            using var run = Registry.CurrentUser.OpenSubKey(RunKey);
            if (run?.GetValue(Name) is not string) return false;
            using var approved = Registry.CurrentUser.OpenSubKey(ApprovedKey);
            return approved?.GetValue(Name) is not byte[] { Length: > 0 } state || state[0] != 3;
        }
    }

    public static void Set(bool on)
    {
        if (AppPaths.IsOverridden) return;   // never from a test run
        using var run = Registry.CurrentUser.CreateSubKey(RunKey);
        if (on) run.SetValue(Name, Command);
        else run.DeleteValue(Name, throwOnMissingValue: false);
        // Turning it on in the app also clears an "off" that Task Manager left behind.
        using var approved = Registry.CurrentUser.OpenSubKey(ApprovedKey, writable: true);
        approved?.DeleteValue(Name, throwOnMissingValue: false);
    }

    public static bool StartedAtLogin => Environment.GetCommandLineArgs().Contains("--login");
}
