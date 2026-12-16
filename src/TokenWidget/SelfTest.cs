using System.Text.Json;
using TokenWidget.Core.Usage;
using TokenWidget.Pages;
using TokenWidget.UI;
using TokenWidget.Widgets;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace TokenWidget;

/// Self-test for agents: runs the app's real functions on a test store,
/// prints PASS or FAIL per check, and exits with code 0 or 1.
///   $env:APP_STORE="$env:TEMP\TokenWidget-self.db"; $env:APP_SEED="1"; TokenWidget.exe --selftest
/// (tools/selftest.ps1 does this.) Add a check for every story with logic.
public static partial class SelfTest
{
    public static bool Requested => Environment.GetCommandLineArgs().Contains("--selftest");

    private static int _failures, _count;

    public static async Task RunIfRequestedAsync(MainWindow window, AppModel model)
    {
        if (!Requested) return;
        if (!AppPaths.IsTestStore)
        {
            AgentLog.Line("SELFTEST refused: set APP_STORE to a file in %TEMP%");
            AgentLog.Exit(1);
        }
        await Task.Delay(500);

        // A test run never calls the API: it shows what the store holds.
        Check("a test run is offline", model.Poller.IsOffline);
        Check("the stored usage shows at launch", model.Summary is { Main.Count: 2 }, $"{model.Summary?.Main.Count ?? 0} windows");
        Check("the tray line names session and week", model.Summary?.TrayLine() == "Session 42% · Week 45%", model.Summary?.TrayLine() ?? "none");

        window.Show(SidebarPage.Usage.Id());
        await Task.Delay(300);
        var texts = Find<TextBlock>(window.RootElement).Select(t => t.Text).ToList();
        Check("the usage page shows the session ring", texts.Contains("42%") && texts.Contains("Session"));
        Check("the usage page shows the weekly ring", texts.Contains("45%") && texts.Contains("Weekly"));
        Check("the session reset counts down", texts.Any(t => t.StartsWith("Resets in 1h2", StringComparison.Ordinal)), string.Join(" | ", texts.Where(t => t.StartsWith("Resets", StringComparison.Ordinal))));
        Check("the week's shares are listed", texts.Contains("Claude Code") && texts.Contains("68%"));
        Check("extra usage says why it is off", texts.Any(t => t.Contains("no credits left", StringComparison.Ordinal)));
        Check("the status line says when it was checked", texts.Any(t => t.Contains("Updated 2 min ago", StringComparison.Ordinal)), model.StatusLine);

        // An error keeps the last good numbers on screen and says what to do.
        var good = model.State;
        model.State = good with { Error = UsageErrorKind.TokenExpired, ErrorMessage = "expired" };
        await Task.Delay(200);
        var bar = Find<InfoBar>(window.RootElement).FirstOrDefault();
        Check("an expired sign-in opens the warning", bar is { IsOpen: true, Title: "Sign-in expired" });
        Check("the warning says how to fix it", bar?.Message?.Contains("Open Claude Code", StringComparison.Ordinal) == true);
        Check("the numbers stay during an error", Find<TextBlock>(window.RootElement).Any(t => t.Text == "42%"));
        model.State = good;
        await Task.Delay(200);
        Check("the warning closes when usage is back", bar?.IsOpen == false);

        // The widget card the board would get, for every size.
        foreach (var size in Enum.GetValues<CardSize>())
        {
            var json = WidgetCards.Build(model.State, size, DateTimeOffset.Now);
            var ok = false;
            try
            {
                using var doc = JsonDocument.Parse(json);
                ok = doc.RootElement.GetProperty("type").GetString() == "AdaptiveCard" && json.Contains("42%") && json.Contains("data:image/png;base64,");
            }
            catch (JsonException) { }
            Check($"the {size.ToString().ToLowerInvariant()} widget card shows the session", ok, $"{json.Length} chars");
        }
        Check("the large card has refresh and open actions",
            WidgetCards.Build(model.State, CardSize.Large, DateTimeOffset.Now) is var large && large.Contains("\"verb\":\"refresh\"") && large.Contains("\"verb\":\"open\""));
        var empty = WidgetCards.Build(UsageState.Empty with { Error = UsageErrorKind.NoCredentials }, CardSize.Medium, DateTimeOffset.Now);
        Check("a widget with no sign-in says how to sign in", empty.Contains("/login"));

        // The taskbar: the numbers it shows, the tray icon drawn from them, and a label that fits.
        var items = TaskbarArt.Items(model.Summary);
        Check("the taskbar shows session and week", items.Select(i => $"{i.Caption} {i.Value}").SequenceEqual(["Session 42%", "Week 45%"]),
            string.Join(", ", items.Select(i => $"{i.Caption} {i.Value}")));
        var palette = new TaskbarPalette(true, 0xFF99C9FF);
        Check("a high number turns the critical color", palette.Value(Severity.Critical) == palette.Critical && palette.Value(Severity.Normal) == palette.Text);
        unsafe
        {
            using var glyph = TaskbarArt.TrayGlyph(42, 42, Severity.Normal, palette, 16);
            var ink = 0;
            for (var i = 0; i < 16 * 16; i++) if (glyph.Pixels[i] >> 24 > 128) ink++;
            var icon = glyph.ToIcon();
            Check("the tray icon draws the session number", ink > 30 && icon != 0, $"{ink} pixels");
            if (icon != 0) DestroyIcon(icon);
        }
        using (var flat = TaskbarArt.Label(items, palette, vertical: false, 1, 48, hover: false))
        using (var side = TaskbarArt.Label(items, palette, vertical: true, 1, 48, hover: false))
        {
            Check("the label fits a horizontal taskbar", flat.Height <= 44 && flat.Width > flat.Height, $"{flat.Width}x{flat.Height}");
            Check("the label stacks inside a vertical taskbar", side.Width <= 48 && side.Height > flat.Height, $"{side.Width}x{side.Height}");
        }

        // Every page opens, and every command in a command bar has a label and a shortcut.
        foreach (var page in Enum.GetValues<SidebarPage>())
        {
            window.Show(page.Id());
            await Task.Delay(200);
            Check($"page {page.Id()} shows its title", Find<TextBlock>(window.RootElement).Any(t => t.Text == page.Title()));
        }
        foreach (var button in Find<AppBarButton>(window.RootElement))
        {
            var shortcut = button.KeyboardAccelerators.Count > 0 || !string.IsNullOrEmpty(button.KeyboardAcceleratorTextOverride);
            Check($"command '{button.Label}' has a label and a shortcut", !string.IsNullOrEmpty(button.Label) && shortcut);
        }
        window.Show("settings");
        await Task.Delay(300);
        Check("Settings opens", Find<SettingsPage>(window.RootElement).Any());
        Check("Settings has the taskbar switches", Find<TextBlock>(window.RootElement).Any(t => t.Text == "Usage on the taskbar")
            && Find<TextBlock>(window.RootElement).Any(t => t.Text == "Week in its own tray icon"));
        Check("Settings shows the Claude Code folder",Find<TextBlock>(window.RootElement).Any(t => t.Text.Contains(".claude", StringComparison.OrdinalIgnoreCase) || t.Text.Contains("CLAUDE_CONFIG_DIR", StringComparison.Ordinal)));

        AgentLog.Line(_failures == 0 ? $"SELFTEST PASS {_count} checks" : $"SELFTEST FAIL {_failures} of {_count} checks");
        AgentLog.Exit(_failures == 0 ? 0 : 1);
    }

    [System.Runtime.InteropServices.LibraryImport("user32.dll")]
    [return: System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.Bool)]
    private static partial bool DestroyIcon(nint icon);

    private static void Check(string name, bool ok, string detail = "")
    {
        _count++;
        if (!ok) _failures++;
        AgentLog.Line(ok ? $"PASS {name}" : $"FAIL {name}{(detail.Length > 0 ? ": " + detail : "")}");
    }

    public static IEnumerable<T> Find<T>(DependencyObject parent) where T : DependencyObject
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
        {
            var child = VisualTreeHelper.GetChild(parent, i);
            if (child is T match) yield return match;
            foreach (var d in Find<T>(child)) yield return d;
        }
    }
}
