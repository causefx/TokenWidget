using TokenWidget.Core;
using TokenWidget.Core.Usage;
using CommunityToolkit.Mvvm.ComponentModel;
using Microsoft.UI.Dispatching;

namespace TokenWidget;

/// The navigation pages. Snapshot mode walks through every case, then Settings.
public enum SidebarPage { Usage, Activity }

public static class SidebarPages
{
    public static string Id(this SidebarPage page) => page.ToString().ToLowerInvariant();

    public static string Title(this SidebarPage page) => page switch
    {
        SidebarPage.Usage => "Usage",
        SidebarPage.Activity => "Activity",
        _ => page.ToString(),
    };

    /// Segoe Fluent Icons glyphs, written as code points so they stay readable in source.
    public static string Glyph(this SidebarPage page) => char.ConvertFromUtf32(page switch
    {
        SidebarPage.Usage => 0xEC4A,     // Speedometer
        SidebarPage.Activity => 0xE9D2,  // AreaChart
        _ => 0xE8A5,                     // Document
    });

    public static SidebarPage? FromId(string id) =>
        Enum.GetValues<SidebarPage>().Cast<SidebarPage?>().FirstOrDefault(p => p!.Value.Id() == id);
}

/// App-wide state that pages, the tray, the widget and the self-test share.
/// The poller raises changes on a worker thread; this model moves them to the UI thread.
public partial class AppModel : ObservableObject
{
    private readonly DispatcherQueue _ui;
    private readonly DispatcherQueueTimer _clock;

    public AppModel(UsageStore store, UsagePoller poller)
    {
        Store = store;
        Poller = poller;
        _ui = DispatcherQueue.GetForCurrentThread();
        State = poller.State;
        Page = SidebarPages.FromId(Prefs.Current.LastPage) ?? SidebarPage.Usage;
        poller.Interval = TimeSpan.FromMinutes(Prefs.Current.RefreshMinutes);
        poller.Changed += state => _ui.TryEnqueue(() => State = state);

        // Countdowns and "updated 3 min ago" move on their own between fetches.
        _clock = _ui.CreateTimer();
        _clock.Interval = TimeSpan.FromSeconds(30);
        _clock.Tick += (_, _) => Now = DateTimeOffset.Now;
        _clock.Start();
    }

    public UsageStore Store { get; }
    public UsagePoller Poller { get; }

    [ObservableProperty]
    public partial UsageState State { get; set; }

    [ObservableProperty]
    public partial DateTimeOffset Now { get; set; } = DateTimeOffset.Now;

    [ObservableProperty]
    public partial SidebarPage Page { get; set; }

    /// Claude Code's activity on this PC, from its session logs (ActivityService). Null until the first scan.
    [ObservableProperty]
    public partial Core.Activity.ActivityReport? Activity { get; set; }

    [ObservableProperty]
    public partial bool IsScanningActivity { get; set; }

    /// What Claude Code is doing right now (working, your turn, waiting for approval), for Clawd. ClaudeWatch keeps it.
    [ObservableProperty]
    public partial Core.Activity.ClaudeCodeState ClaudeCode { get; set; }

    partial void OnPageChanged(SidebarPage value)
    {
        if (!AppPaths.IsOverridden) { Prefs.Current.LastPage = value.Id(); Prefs.Current.Save(); }
    }

    public UsageSummary? Summary => State.Summary;

    /// "Pro plan · Updated 2 min ago".
    public string StatusLine
    {
        get
        {
            var parts = new List<string>();
            if (PlanName(State.Plan) is { } plan) parts.Add(plan);
            if (State.IsRefreshing) parts.Add("Checking…");
            else if (State.FetchedAt is { } at) parts.Add($"Updated {Ago(Now - at)}");
            else parts.Add("Not checked yet");
            if (Poller.IsOffline) parts.Add("Sample data");
            return string.Join(" · ", parts);
        }
    }

    public static string? PlanName(string? plan) => plan?.ToLowerInvariant() switch
    {
        null or "" => null,
        "pro" => "Pro plan",
        "max" => "Max plan",
        "team" => "Team plan",
        "enterprise" => "Enterprise plan",
        "ultra" => "Ultra plan",
        var other => $"{char.ToUpperInvariant(other[0])}{other[1..]} plan",
    };

    public static string Ago(TimeSpan span) => span.TotalMinutes switch
    {
        < 1 => "just now",
        < 60 => $"{(int)span.TotalMinutes} min ago",
        < 60 * 24 => $"{(int)span.TotalHours} h ago",
        _ => $"{(int)span.TotalDays} d ago",
    };

    public void Refresh() => Poller.Poke();

    public void SetRefreshMinutes(int minutes)
    {
        Prefs.Current.RefreshMinutes = minutes;
        if (!AppPaths.IsOverridden) Prefs.Current.Save();
        Poller.Interval = TimeSpan.FromMinutes(minutes);
    }
}
