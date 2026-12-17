using TokenWidget.Core.Activity;
using Microsoft.UI.Dispatching;

namespace TokenWidget;

/// Keeps AppModel.ClaudeCode current for Clawd: every two seconds it looks at the end of the session
/// logs written lately (and the approval hook's files), off the UI thread. A check costs a millisecond
/// or two; it only runs while Clawd is on the taskbar label.
public sealed class ClaudeWatch(AppModel model, DispatcherQueue ui)
{
    public static readonly TimeSpan Every = TimeSpan.FromSeconds(2);

    /// One watch per account's logs; Claude Code may run on several accounts at once.
    private readonly Dictionary<string, SessionWatch> _watches = new(StringComparer.OrdinalIgnoreCase);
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
        if (Prefs.Current.TaskbarLabel && Prefs.Current.LabelMascot)
        {
            // The most pressing state across accounts wins, as it does across sessions.
            var now = DateTimeOffset.Now;
            // Every account's logs: Clawd shows Claude Code at work, whichever account it runs on.
            // AppModel.Accounts is replaced whole, so reading it here is safe.
            foreach (var (folder, _) in ActivityService.Folders)
            {
                if (!_watches.TryGetValue(folder, out var watch)) _watches[folder] = watch = new SessionWatch(folder, AppPaths.Asking);
                var found = watch.Check(now);
                if (found > state) state = found;
            }
        }
        if (state != _last) AgentLog.Line($"CLAUDE {_last} -> {state}");
        _last = state;
        ui.TryEnqueue(() => { if (model.ClaudeCode != state) model.ClaudeCode = state; });
    }
}
