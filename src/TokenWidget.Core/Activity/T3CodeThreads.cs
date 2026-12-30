using System.Globalization;
using Microsoft.Data.Sqlite;

namespace TokenWidget.Core.Activity;

/// A thread in T3 Code. Environment: T3 Code's id of the machine it is on; null for this one.
public readonly record struct T3Thread(string Id, string? Environment = null);

/// A thread T3 Code started for another one (its delegate_task tool). Parent and Session are Claude
/// Code session ids; Session is null when the child has none yet, or runs on another machine.
/// Running: T3 Code says its work is not over.
public sealed record T3Child(string Parent, string? Session, bool Running)
{
    /// The task's title in T3 Code ("3D model: paper boat"): for the screen only, never logged or saved.
    public string? Title { get; init; }
    public string? Model { get; init; }
    public DateTimeOffset? Since { get; init; }
    /// When its work was over, for one that came to an end by itself.
    public DateTimeOffset? Ended { get; init; }
    /// The thread itself. Null: T3 Code has not made it yet.
    public T3Thread? Thread { get; init; }
}

/// Which Claude Code sessions T3 Code started for which. T3 Code runs each delegated task as a session
/// of its own, a process next to its parent's and maybe on another account, and nothing Claude Code
/// writes ties the two together: only T3 Code's own database does.
///
/// That database is private to T3 Code and also holds its conversations, so this opens it read only,
/// asks for ids, statuses, and what the list of subagents shows (a task's title, model, start and end,
/// never its prompt or result), and closes it again. Its shape can change with any T3 Code update: then
/// nothing is found, and every session is a bar of its own as before.
///
/// environmentFile: where T3 Code keeps its id of this PC, which its links name; next to the database if
/// not given. Not thread safe, but for LinkTo: one caller at a time.
public sealed class T3CodeThreads(string database, string? environmentFile = null)
{
    /// What Claude Code's registry says about a session T3 Code started.
    public const string Entrypoint = "t3-code";

    /// The kind of subagent a child is.
    public const string Kind = "T3 Code";

    /// What T3 Code's links begin with ("t3code://threads/<machine>/<thread>").
    public const string Scheme = "t3code";

    /// How long a thread may take to go on once a task it waited for is done: T3 Code hands it the result,
    /// and may have to start its process again first. With a conversation of 100 MB that took 21 seconds here.
    public static readonly TimeSpan Handover = TimeSpan.FromSeconds(30);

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
            using var db = Open();
            using var command = db.CreateCommand();
            // Each thread's record names the session its agent runs: for Claude, Claude Code's session id. A
            // thread that went to another account, or was cleared, has one for each session it ever had: only
            // the one it is on now counts.
            command.CommandText = """
                WITH tasks AS (SELECT subagent_id, thread_id, child_thread_id, status, completed_at, CASE WHEN json_valid(payload_json) THEN payload_json END AS about
                               FROM orchestration_v2_projection_subagents WHERE origin = 'app_owned')
                SELECT DISTINCT json_extract(p.payload_json, '$.nativeThreadRef.nativeId'),
                                json_extract(c.payload_json, '$.nativeThreadRef.nativeId'),
                                s.completed_at IS NULL AND s.status NOT IN ('completed', 'failed', 'cancelled', 'interrupted'),
                                json_extract(s.about, '$.title'),
                                coalesce(json_extract(s.about, '$.executedModel'), json_extract(s.about, '$.model')),
                                json_extract(s.about, '$.startedAt'),
                                CASE WHEN s.status IN ('completed', 'failed') THEN s.completed_at END,
                                coalesce(s.child_thread_id, json_extract(s.about, '$.remoteChild.threadId')),
                                CASE WHEN s.child_thread_id IS NULL THEN json_extract(s.about, '$.remoteChild.environmentId') END,
                                s.subagent_id
                FROM tasks s
                JOIN orchestration_v2_projection_threads pt ON pt.thread_id = s.thread_id
                JOIN orchestration_v2_projection_provider_threads p ON p.provider_thread_id = pt.active_provider_thread_id AND json_valid(p.payload_json)
                LEFT JOIN orchestration_v2_projection_threads ct ON ct.thread_id = s.child_thread_id
                LEFT JOIN orchestration_v2_projection_provider_threads c ON c.provider_thread_id = ct.active_provider_thread_id AND json_valid(c.payload_json)
                """;
            using var rows = command.ExecuteReader();
            var children = new List<T3Child>();
            while (rows.Read())
                if (Text(0) is { } parent)
                    children.Add(new T3Child(parent, Text(1), rows.GetBoolean(2))
                    {
                        Title = Watchers.OneLine(Text(3)), Model = Text(4), Since = Time(5), Ended = Time(6),
                        Thread = Text(7) is { } thread ? new T3Thread(thread, Text(8)) : null,
                    });
            return _last = children;

            string? Text(int column) => rows.IsDBNull(column) ? null : rows.GetString(column);
            DateTimeOffset? Time(int column) => DateTimeOffset.TryParse(Text(column), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var at) ? at : null;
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

    private SqliteConnection Open()
    {
        var db = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = database, Mode = SqliteOpenMode.ReadOnly, Pooling = false, DefaultTimeout = 1 }.ToString());
        try { db.Open(); }
        catch { db.Dispose(); throw; }
        return db;
    }

    /// Whether one of a session's subagents has a thread of its own in T3 Code: a task T3 Code handed out,
    /// and also each of Claude Code's own in a session T3 Code runs.
    public static bool HasThread(WatchedSession session, WatchedSubagent subagent) =>
        session.Entrypoint == Entrypoint && (subagent.Thread is not null || subagent.Id is not null);

    /// The link that opens the thread of a session's subagent in T3 Code, or of the session itself (null).
    /// For a click, on any thread: it asks the database for the one id that no scan needs. A subagent whose
    /// thread is not to be found leads to its session's, where T3 Code lists it. Null: T3 Code does not run
    /// the session, or does not say.
    public string? LinkTo(WatchedSession session, WatchedSubagent? subagent)
    {
        if (session.Entrypoint != Entrypoint) return null;
        try
        {
            var thread = subagent?.Thread;
            if (thread is null)
            {
                if (!File.Exists(database)) return null;
                using var db = Open();
                // One of Claude Code's own has Claude Code's id for it in its record; an agent of a workflow
                // has it in the record of the workflow, next to its thread.
                var id = subagent?.Id is { } agent ? Find(db, agent, """
                    SELECT child_thread_id FROM orchestration_v2_projection_subagents
                    WHERE origin = 'provider_native' AND child_thread_id IS NOT NULL AND CASE WHEN json_valid(payload_json) THEN json_extract(payload_json, '$.nativeTaskRef.nativeId') END = $id
                    UNION ALL
                    SELECT json_extract(a.value, '$.childThreadId')
                    FROM (SELECT CASE WHEN json_valid(payload_json) THEN payload_json END AS about FROM orchestration_v2_projection_subagents WHERE origin = 'provider_native') s,
                         json_each(s.about, '$.workflow.agents') a
                    WHERE json_extract(a.value, '$.agentId') = $id
                    """) : null;
                id ??= Find(db, session.Id, """
                    SELECT t.thread_id FROM orchestration_v2_projection_threads t
                    JOIN orchestration_v2_projection_provider_threads p ON p.provider_thread_id = t.active_provider_thread_id
                    WHERE CASE WHEN json_valid(p.payload_json) THEN json_extract(p.payload_json, '$.nativeThreadRef.nativeId') END = $id
                    """);
                if (id is null) return null;
                thread = new T3Thread(id);
            }
            var environment = thread.Value.Environment
                ?? File.ReadAllText(environmentFile ?? Path.Combine(Path.GetDirectoryName(Path.GetFullPath(database))!, "environment-id")).Trim();
            // T3 Code takes the path apart before it decodes it, and some of its ids have a "%3A" in them.
            return environment.Length == 0 ? null : $"{Scheme}://threads/{Uri.EscapeDataString(environment)}/{Uri.EscapeDataString(thread.Value.Id)}";
        }
        catch (Exception e) when (e is SqliteException or InvalidCastException or IOException or UnauthorizedAccessException) { return null; }

        static string? Find(SqliteConnection db, string id, string sql)
        {
            using var command = db.CreateCommand();
            command.CommandText = sql;
            command.Parameters.AddWithValue("$id", id);
            using var rows = command.ExecuteReader();
            while (rows.Read())
                if (!rows.IsDBNull(0)) return rows.GetString(0);
            return null;
        }
    }

    private static bool JustEnded(T3Child child, DateTimeOffset now) => child.Ended is { } at && now - at < Handover;

    /// The sessions that wait for a task without a process of their own. T3 Code stops the process of a
    /// thread whose turn ended a few minutes ago, also while the tasks it handed out go on, and starts it
    /// again when one is done: its bar stays through all that. Each with a running session that works for it,
    /// or null for the moment between the two: a task's process is stopped as soon as it is done, before the
    /// one that waited for it has its own again. A task that is no Claude Code session on this PC (another
    /// provider's, or on another machine) keeps nothing: no process here would say that it still runs.
    public static IReadOnlyDictionary<string, WatchedSession?> Resting(IReadOnlyList<WatchedSession> sessions, IReadOnlyList<T3Child> children, DateTimeOffset now)
    {
        var works = sessions.ToDictionary(s => s.Id, s => (WatchedSession?)s, StringComparer.OrdinalIgnoreCase);
        var resting = new Dictionary<string, WatchedSession?>(StringComparer.OrdinalIgnoreCase);
        // One step up at a time, until there is none: what a task handed out itself may be all that runs.
        for (var more = true; more;)
        {
            more = false;
            foreach (var child in children)
            {
                WatchedSession? running = null;
                var here = child.Session is { } id && works.TryGetValue(id, out running);
                if (!(child.Running && here) && !JustEnded(child, now)) continue;
                // It is there, or known to rest, unless only now with something that runs.
                if (works.TryGetValue(child.Parent, out var known) && (known is not null || running is null)) continue;
                works[child.Parent] = resting[child.Parent] = running;
                more = true;
            }
        }
        return resting;
    }

    /// The sessions as the strip shows them: a child of one of them is no bar of its own but one of its
    /// parent's subagents while it works, like the ones Claude Code runs itself. A child of a child counts
    /// for the one at the top, right after the one that started it. One that waits for you makes its
    /// parent need you, so no question is ever hidden. A parent whose child is just done goes on in a
    /// moment. A child whose parent is not among them keeps its own bar.
    public static IReadOnlyList<WatchedSession> Fold(IReadOnlyList<WatchedSession> sessions, IReadOnlyList<T3Child> children, DateTimeOffset now)
    {
        // Its log has not said anything about the turn since: the result is on its way to it.
        sessions = [.. sessions.Select(s => s.State == SessionState.Idle
            && children.Any(c => c.Parent.Equals(s.Id, StringComparison.OrdinalIgnoreCase) && JustEnded(c, now) && !(s.TurnAt > c.Ended)) ? s with { State = SessionState.Thinking } : s)];
        var live = sessions.ToDictionary(s => s.Id, StringComparer.OrdinalIgnoreCase);
        var parents = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var started = new Dictionary<string, List<T3Child>>(StringComparer.OrdinalIgnoreCase);
        // One child asked more than once is one subagent, as the run that is not over has it.
        foreach (var asked in children.Where(c => live.ContainsKey(c.Parent)).GroupBy(c => c.Session?.ToUpperInvariant() ?? new object()))
        {
            var child = asked.FirstOrDefault(c => c.Running) ?? asked.MaxBy(c => c.Since)!;
            if (child.Session is { } id)
            {
                if (Leads(child.Parent, id)) continue;
                if (live.ContainsKey(id)) parents[id] = child.Parent;
            }
            if (!started.TryGetValue(child.Parent, out var list)) started[child.Parent] = list = [];
            list.Add(child);
        }
        return [.. sessions.Where(s => !parents.ContainsKey(s.Id)).Select(Whole)];

        // Whether the way up from one session passes another: a loop would have no top.
        bool Leads(string from, string to)
        {
            for (var at = from; ; at = parents[at])
            {
                if (at.Equals(to, StringComparison.OrdinalIgnoreCase)) return true;
                if (!parents.ContainsKey(at)) return false;
            }
        }

        WatchedSession Whole(WatchedSession top)
        {
            if (!started.ContainsKey(top.Id)) return top;
            var (all, state, last) = (new List<WatchedSubagent>(), top.State, top.LastUpdate);
            Add(top, 0);
            return top with { Subagents = all, State = state, LastUpdate = last };

            // What works for a session, longest running first, each followed by what works for it.
            void Add(WatchedSession of, int level)
            {
                var account = of.Account == top.Account ? null : of.Account;
                DateTimeOffset? since = null;
                var own = of.Subagents.Select(s =>
                {
                    if (s.Level == 0) since = s.Since;   // one that a subagent started stays right after that
                    return (Subagent: s with { Level = level + s.Level, Account = account }, Since: since, Session: (WatchedSession?)null, Works: true);
                });
                var delegated = (started.GetValueOrDefault(of.Id) ?? []).Select(child =>
                {
                    var session = child.Session is { } id ? live.GetValueOrDefault(id) : null;
                    var doing = session?.State is SessionState.Idle ? null : session?.State;
                    var subagent = new WatchedSubagent(Kind, doing)
                    {
                        Task = child.Title, Model = session?.Model ?? child.Model, Since = child.Running ? child.Since : null,
                        Account = session is null || session.Account == top.Account ? null : session.Account, Level = level, Thread = child.Thread,
                    };
                    return (Subagent: subagent, subagent.Since, Session: session, Works: child.Running || doing is not null);
                });
                foreach (var (subagent, _, session, works) in own.Concat(delegated).OrderBy(s => s.Since ?? DateTimeOffset.MinValue))
                {
                    if (works)
                    {
                        all.Add(subagent);
                        state = session?.State == SessionState.Waiting ? SessionState.Waiting : state == SessionState.Idle ? SessionState.Subagent : state;
                        if (session?.LastUpdate > last) last = session.LastUpdate;
                    }
                    if (session is not null) Add(session, works ? level + 1 : level);
                }
            }
        }
    }
}
