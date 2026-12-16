using TokenWidget.Core.Activity;
using Microsoft.UI.Dispatching;

namespace TokenWidget;

/// Keeps AppModel.ClaudeCode current for Clawd: every two seconds it looks at the end of the session
/// logs written lately (and the approval hook's files), off the UI thread. A check costs a millisecond
/// or two; it only runs while Clawd is on the taskbar label.
public sealed class ClaudeWatch(AppModel model, DispatcherQueue ui)
{
    public static readonly TimeSpan Every = TimeSpan.FromSeconds(2);

    private SessionWatch? _watch;
    private ClaudeCodeState _last;

    public void Start()
    {
        _ = Task.Run(async () =>
        {
            while (true)
            {
                try { Check(); }
                catch (Exception e) { AgentLog.Line($"CLAUDE watch failed: {e.Message}"); }
                await Task.Delay(Every);
            }
        });
    }

    private void Check()
    {
        var state = ClaudeCodeState.Idle;
        if (Prefs.Current.TaskbarLabel && Prefs.Current.LabelMascot && ActivityService.Folder is { } folder)
        {
            _watch ??= new SessionWatch(folder, AppPaths.Asking);
            state = _watch.Check(DateTimeOffset.Now);
        }
        if (state != _last) AgentLog.Line($"CLAUDE {_last} -> {state}");
        _last = state;
        ui.TryEnqueue(() => { if (model.ClaudeCode != state) model.ClaudeCode = state; });
    }
}
