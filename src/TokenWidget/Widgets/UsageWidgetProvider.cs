using System.Runtime.InteropServices;
using Microsoft.Windows.Widgets;
using Microsoft.Windows.Widgets.Providers;
using TokenWidget.Core.Usage;

namespace TokenWidget.Widgets;

/// The Widgets board (Win+W) talks to this class over COM. It never fetches anything itself:
/// it sends the board a card built from the app's one poller, whenever the usage or the clock moves.
/// Calls arrive on COM threads, so the widget list is locked and the state is an immutable record.
[ComVisible(true)]
[Guid(ClassId)]
public sealed partial class UsageWidgetProvider : IWidgetProvider
{
    /// Must match the CLSID in Package/AppxManifest.xml (ComServer and CreateInstance).
    public const string ClassId = "6E2B7A2D-4C1F-4F8E-9D3A-7B1C5E0A9F42";
    public const string DefinitionId = "ClaudeUsage";

    private readonly Dictionary<string, (CardSize Size, bool Active)> _widgets = [];
    private readonly Lock _lock = new();
    private readonly Func<UsageState> _state;
    private readonly Func<ClaudeAccount?> _account;
    private readonly Action _refresh;
    private readonly Action _open;

    /// account: the account shown, when there are several (null with one).
    public UsageWidgetProvider(Func<UsageState> state, Func<ClaudeAccount?> account, Action refresh, Action open)
    {
        _state = state;
        _account = account;
        _refresh = refresh;
        _open = open;
        // Widgets pinned before this process started: the board still shows them.
        try
        {
            // Null, not empty, when nothing is pinned yet.
            foreach (var info in WidgetManager.GetDefault().GetWidgetInfos() ?? [])
            {
                var context = info.WidgetContext;
                lock (_lock) _widgets[context.Id] = (SizeOf(context.Size), context.IsActive);
            }
        }
        catch (Exception e) { AgentLog.Line($"WIDGET GetWidgetInfos failed: {e.Message}"); }
    }

    public int Count { get { lock (_lock) return _widgets.Count; } }

    public void CreateWidget(WidgetContext widgetContext)
    {
        AgentLog.Line($"WIDGET created {widgetContext.Id} ({widgetContext.Size})");
        lock (_lock) _widgets[widgetContext.Id] = (SizeOf(widgetContext.Size), true);
        Update(widgetContext.Id);
    }

    public void DeleteWidget(string widgetId, string customState)
    {
        lock (_lock) _widgets.Remove(widgetId);
    }

    public void OnActionInvoked(WidgetActionInvokedArgs actionInvokedArgs)
    {
        AgentLog.Line($"WIDGET action {actionInvokedArgs.Verb}");
        switch (actionInvokedArgs.Verb)
        {
            case WidgetCards.RefreshVerb: _refresh(); break;
            case WidgetCards.OpenVerb: _open(); break;
        }
    }

    public void OnWidgetContextChanged(WidgetContextChangedArgs contextChangedArgs)
    {
        var context = contextChangedArgs.WidgetContext;
        lock (_lock) _widgets[context.Id] = (SizeOf(context.Size), context.IsActive);
        Update(context.Id);
    }

    public void Activate(WidgetContext widgetContext)
    {
        lock (_lock) _widgets[widgetContext.Id] = (SizeOf(widgetContext.Size), true);
        Update(widgetContext.Id);
    }

    public void Deactivate(string widgetId)
    {
        lock (_lock)
        {
            if (_widgets.TryGetValue(widgetId, out var w)) _widgets[widgetId] = w with { Active = false };
        }
    }

    /// Sends every widget the board is showing its card again. Hidden widgets get theirs on Activate.
    public void UpdateAll()
    {
        List<string> ids;
        lock (_lock) ids = [.. _widgets.Where(w => w.Value.Active).Select(w => w.Key)];
        foreach (var id in ids) Update(id);
    }

    private void Update(string widgetId)
    {
        CardSize size;
        lock (_lock)
        {
            if (!_widgets.TryGetValue(widgetId, out var w)) return;
            size = w.Size;
        }
        try
        {
            WidgetManager.GetDefault().UpdateWidget(new WidgetUpdateRequestOptions(widgetId)
            {
                Template = WidgetCards.Build(_state(), size, DateTimeOffset.Now, _account()),
                Data = "{}",
            });
        }
        catch (Exception e) { AgentLog.Line($"WIDGET update {widgetId} failed: {e.Message}"); }
    }

    private static CardSize SizeOf(WidgetSize size) => size switch
    {
        WidgetSize.Small => CardSize.Small,
        WidgetSize.Large => CardSize.Large,
        _ => CardSize.Medium,
    };
}
