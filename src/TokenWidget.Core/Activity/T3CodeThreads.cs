using Microsoft.Data.Sqlite;

namespace TokenWidget.Core.Activity;

/// A thread T3 Code started for another one (its delegate_task tool). Parent and Session are Claude
/// Code session ids; Session is null when the child has none yet, or runs on another machine.
/// Running: T3 Code says its work is not over.
public sealed record T3Child(string Parent, string? Session, bool Running);

/// Which Claude Code sessions T3 Code started for which. T3 Code runs each delegated task as a session
/// of its own, a process next to its parent's and maybe on another account, and nothing Claude Code
/// writes ties the two together: only T3 Code's own database does.
///
/// That database is private to T3 Code and also holds its conversations, so this opens it read only,
/// asks for ids and statuses alone, and closes it again. Its shape can change with any T3 Code update:
/// then nothing is found, and every session is a bar of its own as before.
///
/// Not thread safe: one caller at a time.
public sealed class T3CodeThreads(string database)
{
    /// What Claude Code's registry says about a session T3 Code started.
    public const string Entrypoint = "t3-code";

    /// The kind of subagent a child is.
    public const string Kind = "T3 Code";

    private IReadOnlyList<T3Child> _last = [];

    /// Why the last look failed, for the log. Null: it worked, or there is no T3 Code here.
    public string? Problem { get; private set; }

    public static string DefaultDatabase =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".t3", "userdata", "statev2.sqlite");

    public IReadOnlyList<T3Child> Children()
    {
        Problem = null;
        if (!File.Exists(database)) return _last = [];
        try
        {
            using var db = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = database, Mode = SqliteOpenMode.ReadOnly, Pooling = false, DefaultTimeout = 1 }.ToString());
            db.Open();
            using var command = db.CreateCommand();
            // Each thread's record names the session its agent runs: for Claude, Claude Code's session id.
            command.CommandText = """
                SELECT DISTINCT json_extract(p.payload_json, '$.nativeThreadRef.nativeId'),
                                json_extract(c.payload_json, '$.nativeThreadRef.nativeId'),
                                s.completed_at IS NULL AND s.status NOT IN ('completed', 'failed', 'cancelled', 'interrupted'),
                                s.subagent_id
                FROM orchestration_v2_projection_subagents s
                JOIN orchestration_v2_projection_provider_threads p ON p.thread_id = s.thread_id AND json_valid(p.payload_json)
                LEFT JOIN orchestration_v2_projection_provider_threads c ON c.thread_id = s.child_thread_id AND json_valid(c.payload_json)
                WHERE s.origin = 'app_owned'
                """;
            using var rows = command.ExecuteReader();
            var children = new List<T3Child>();
            while (rows.Read())
                if (!rows.IsDBNull(0)) children.Add(new T3Child(rows.GetString(0), rows.IsDBNull(1) ? null : rows.GetString(1), rows.GetBoolean(2)));
            return _last = children;
        }
        catch (SqliteException e)
        {
            Problem = e.Message;
            // Busy or locked: T3 Code is writing. What was true two seconds ago stands, so no bar jumps out and back.
            return e.SqliteErrorCode is 5 or 6 ? _last : _last = [];
        }
        catch (InvalidCastException e)
        {
            Problem = e.Message;
            return _last = [];
        }
    }

    /// The sessions as the strip shows them: a child of a running session is no bar of its own but one
    /// of its parent's subagents while it works, like the ones Claude Code runs itself. A child of a
    /// child counts for the one at the top. One that waits for you makes its parent need you, so no
    /// question is ever hidden. A child whose parent is not running keeps its own bar.
    public static IReadOnlyList<WatchedSession> Fold(IReadOnlyList<WatchedSession> sessions, IReadOnlyList<T3Child> children)
    {
        var live = sessions.ToDictionary(s => s.Id, StringComparer.OrdinalIgnoreCase);
        var parents = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var child in children)
            if (child.Session is { } id && live.ContainsKey(id) && live.ContainsKey(child.Parent) && !Leads(child.Parent, id)) parents[id] = child.Parent;

        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var child in children)
        {
            if (!live.ContainsKey(child.Parent) || child.Session is { } known && (known.Equals(child.Parent, StringComparison.OrdinalIgnoreCase) || !seen.Add(known))) continue;
            var session = child.Session is { } id ? live.GetValueOrDefault(id) : null;
            if (session is not null && !parents.ContainsKey(session.Id)) continue;
            var running = child.Running || children.Any(c => c.Running && child.Session is { } same && same.Equals(c.Session, StringComparison.OrdinalIgnoreCase));
            if (!running && session?.State is null or SessionState.Idle) continue;
            var top = child.Parent;
            while (parents.TryGetValue(top, out var above)) top = above;
            var parent = live[top];
            live[top] = parent with
            {
                Subagents = [.. parent.Subagents, new WatchedSubagent(Kind, session?.State is SessionState.Idle ? null : session?.State), .. session?.Subagents ?? []],
                State = session?.State == SessionState.Waiting ? SessionState.Waiting : parent.State == SessionState.Idle ? SessionState.Subagent : parent.State,
                LastUpdate = session is not null && session.LastUpdate > parent.LastUpdate ? session.LastUpdate : parent.LastUpdate,
            };
        }
        return [.. sessions.Where(s => !parents.ContainsKey(s.Id)).Select(s => live[s.Id])];

        // Whether the way up from one session passes another: a loop would have no top.
        bool Leads(string from, string to)
        {
            for (var at = from; ; at = parents[at])
            {
                if (at.Equals(to, StringComparison.OrdinalIgnoreCase)) return true;
                if (!parents.ContainsKey(at)) return false;
            }
        }
    }
}
