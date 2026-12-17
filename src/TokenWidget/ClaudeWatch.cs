using TokenWidget.Core.Activity;
using Microsoft.UI.Dispatching;

namespace TokenWidget;

/// Keeps AppModel.ClaudeCode current for Clawd: every two seconds it looks at the end of the session
/// logs written lately (and the approval hook's files), off the UI thread. A check costs a millisecond
/// or two; it only runs while Clawd is on the taskbar label, or accounts take turns on it (an account
/// Claude Code has left alone for an hour sits out, AppModel.ClaudeCodeLastWrite).
public sealed class ClaudeWatch(AppModel model, DispatcherQueue ui)
{
    public static readonly TimeSpan Every = TimeSpan.FromSeconds(2);

    /// One watch per account's logs; Claude Code may run on several accounts at once.
    private readonly Dictionary<string, SessionWatch> _watches = new(StringComparer.OrdinalIgnoreCase);
    private ClaudeCodeState _last;
    private Dictionary<string, ClaudeCodeState> _lastByAccount = [];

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

    /// One look at every account's sessions. Internal for the self-test.
    internal void Check()
    {
        var state = ClaudeCodeState.Idle;
        var byAccount = new Dictionary<string, ClaudeCodeState>();
        var lastWrite = new Dictionary<string, DateTimeOffset>();
        if (Prefs.Current.TaskbarLabel && (Prefs.Current.LabelMascot || App.LabelMode() == UI.LabelAccounts.Turns))
        {
            // The most pressing state wins, across sessions and, for one Clawd, across accounts: he
            // shows Claude Code at work whichever account it runs on. A Clawd per account shows his own.
            var now = DateTimeOffset.Now;
            // AppModel.Accounts is replaced whole, so reading it here is safe.
            foreach (var (folder, account) in ActivityService.Folders)
            {
                if (!_watches.TryGetValue(folder, out var watch)) _watches[folder] = watch = new SessionWatch(folder, AppPaths.Asking);
                var found = watch.Check(now);
                if (watch.LastWrite is { } written && (!lastWrite.TryGetValue(account, out var was) || written > was)) lastWrite[account] = written;
                if (found > state) state = found;
                if (found > byAccount.GetValueOrDefault(account)) byAccount[account] = found;
                else byAccount.TryAdd(account, found);
            }
        }
        if (state != _last) AgentLog.Line($"CLAUDE {_last} -> {state}");
        _last = state;
        var changed = byAccount.Count != _lastByAccount.Count || byAccount.Any(p => _lastByAccount.GetValueOrDefault(p.Key) != p.Value);
        if (changed) _lastByAccount = byAccount;
        ui.TryEnqueue(() =>
        {
            model.ClaudeCodeLastWrite = lastWrite;
            if (changed) model.ClaudeCodeByAccount = byAccount;
            if (model.ClaudeCode != state) model.ClaudeCode = state;
        });
    }
}
