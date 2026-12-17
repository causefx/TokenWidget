using System.Globalization;
using Microsoft.Data.Sqlite;

namespace TokenWidget.Core;

/// One saved usage answer: when it was fetched, and the raw JSON the API sent (no token, no email).
public sealed record UsageSample(DateTimeOffset FetchedAt, string Json);

/// A 429 pause: no request before Until; Count is how far up RateLimitBackoff's ladder it is.
public sealed record RateLimitHold(DateTimeOffset Until, int Count);

/// The database: every usage answer the app fetched, so the last one shows at once
/// after a restart or while offline, and later screens can draw history.
/// Schema changes go in Migrations, one step per version, and never edit a step that shipped.
public sealed class UsageStore : IDisposable
{
    private readonly SqliteConnection _db;
    private readonly Lock _lock = new();

    public UsageStore(string path)
    {
        Path = path;
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(System.IO.Path.GetFullPath(path))!);
        _db = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = path, Pooling = false }.ToString());
        _db.Open();
        Exec("PRAGMA journal_mode=WAL;");
        Migrate();
    }

    public string Path { get; }

    /// How long samples are kept.
    public static readonly TimeSpan Retention = TimeSpan.FromDays(35);

    private static readonly string[] Migrations =
    [
        """
        CREATE TABLE samples (
            id INTEGER PRIMARY KEY AUTOINCREMENT,
            fetched_at TEXT NOT NULL,
            json TEXT NOT NULL
        );
        CREATE INDEX samples_fetched_at ON samples(fetched_at);
        """,
        // Claude Code's answers from its session logs (Activity/TranscriptScanner), token counts only,
        // and how far each log has been read, so a restart reads only what is new.
        """
        CREATE TABLE token_events (
            key TEXT PRIMARY KEY,
            at INTEGER NOT NULL,
            session TEXT NOT NULL,
            project TEXT NOT NULL,
            model TEXT NOT NULL,
            input INTEGER NOT NULL,
            output INTEGER NOT NULL,
            cache_read INTEGER NOT NULL,
            write_5m INTEGER NOT NULL,
            write_1h INTEGER NOT NULL,
            web_searches INTEGER NOT NULL
        );
        CREATE INDEX token_events_at ON token_events(at);
        CREATE TABLE transcript_files (
            path TEXT PRIMARY KEY,
            offset INTEGER NOT NULL,
            length INTEGER NOT NULL,
            modified INTEGER NOT NULL
        );
        """,
        // Small values that must outlive a restart, such as a rate-limit pause (RateLimitHold).
        """
        CREATE TABLE state (
            key TEXT PRIMARY KEY,
            value TEXT NOT NULL
        );
        """,
        // Several Claude Code accounts (ClaudeAccount): each answer says whose it is. Answers saved
        // before this step are the default account's ("").
        """
        ALTER TABLE samples ADD COLUMN account TEXT NOT NULL DEFAULT '';
        CREATE INDEX samples_account ON samples(account, fetched_at);
        """,
        // Activity per account: each answer from the session logs says whose logs it came from, and each
        // log which account read it (NULL: read before this step, by the default account; TranscriptScanner
        // reads a log again from the start when another account claims it, which re-tags its answers).
        """
        ALTER TABLE token_events ADD COLUMN account TEXT NOT NULL DEFAULT '';
        CREATE INDEX token_events_account ON token_events(account, at);
        ALTER TABLE transcript_files ADD COLUMN account TEXT;
        """,
    ];

    private void Migrate()
    {
        var version = Convert.ToInt32(Scalar("PRAGMA user_version;"), CultureInfo.InvariantCulture);
        for (var step = version; step < Migrations.Length; step++)
        {
            using var tx = _db.BeginTransaction();
            Exec(Migrations[step]);
            Exec($"PRAGMA user_version = {step + 1};");
            tx.Commit();
        }
    }

    /// Saves an answer for an account (ClaudeAccount.Id; "" is the default one).
    public void Add(UsageSample sample, string account = "")
    {
        lock (_lock)
        {
            using var cmd = _db.CreateCommand();
            cmd.CommandText = "INSERT INTO samples (fetched_at, json, account) VALUES ($at, $json, $account); DELETE FROM samples WHERE fetched_at < $cutoff;";
            cmd.Parameters.AddWithValue("$account", account);
            cmd.Parameters.AddWithValue("$at", Stamp(sample.FetchedAt));
            cmd.Parameters.AddWithValue("$json", sample.Json);
            cmd.Parameters.AddWithValue("$cutoff", Stamp(sample.FetchedAt - Retention));
            cmd.ExecuteNonQuery();
        }
    }

    /// The account's newest answer.
    public UsageSample? Latest(string account = "")
    {
        lock (_lock)
        {
            using var cmd = _db.CreateCommand();
            cmd.CommandText = "SELECT fetched_at, json FROM samples WHERE account = $account ORDER BY fetched_at DESC, id DESC LIMIT 1;";
            cmd.Parameters.AddWithValue("$account", account);
            using var reader = cmd.ExecuteReader();
            return reader.Read() ? new UsageSample(Parse(reader.GetString(0)), reader.GetString(1)) : null;
        }
    }

    /// An account's samples since a date, oldest first.
    public List<UsageSample> Since(DateTimeOffset from, string account = "")
    {
        lock (_lock)
        {
            using var cmd = _db.CreateCommand();
            cmd.CommandText = "SELECT fetched_at, json FROM samples WHERE fetched_at >= $from AND account = $account ORDER BY fetched_at, id;";
            cmd.Parameters.AddWithValue("$account", account);
            cmd.Parameters.AddWithValue("$from", Stamp(from));
            using var reader = cmd.ExecuteReader();
            var list = new List<UsageSample>();
            while (reader.Read()) list.Add(new UsageSample(Parse(reader.GetString(0)), reader.GetString(1)));
            return list;
        }
    }

    /// How long Claude Code's answers are kept: a year and a week, for the 52-week chart. Claude Code
    /// deletes its logs after 30 days by default (cleanupPeriodDays), so this is the only copy of older ones.
    public static readonly TimeSpan ActivityRetention = TimeSpan.FromDays(372);

    /// Saves an account's answers; one already saved (same key) is replaced, since a log repeats each answer.
    public void AddTokenEvents(IReadOnlyCollection<Activity.TokenEvent> events, string account = "")
    {
        if (events.Count == 0) return;
        lock (_lock)
        {
            using var tx = _db.BeginTransaction();
            using var cmd = _db.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = """
                INSERT OR REPLACE INTO token_events (key, at, session, project, model, input, output, cache_read, write_5m, write_1h, web_searches, account)
                VALUES ($key, $at, $session, $project, $model, $input, $output, $read, $w5, $w1, $web, $account);
                """;
            cmd.Parameters.AddWithValue("$account", account);
            var p = new[] { "$key", "$at", "$session", "$project", "$model", "$input", "$output", "$read", "$w5", "$w1", "$web" }
                .Select(n => cmd.Parameters.AddWithValue(n, DBNull.Value)).ToArray();
            foreach (var e in events)
            {
                p[0].Value = e.Key; p[1].Value = e.At.ToUnixTimeMilliseconds(); p[2].Value = e.Session; p[3].Value = e.Project;
                p[4].Value = e.Model; p[5].Value = e.Input; p[6].Value = e.Output; p[7].Value = e.CacheRead;
                p[8].Value = e.CacheWrite5m; p[9].Value = e.CacheWrite1h; p[10].Value = e.WebSearches;
                cmd.ExecuteNonQuery();
            }
            using var trim = _db.CreateCommand();
            trim.Transaction = tx;
            trim.CommandText = "DELETE FROM token_events WHERE at < $cutoff;";
            trim.Parameters.AddWithValue("$cutoff", (DateTimeOffset.UtcNow - ActivityRetention).ToUnixTimeMilliseconds());
            trim.ExecuteNonQuery();
            tx.Commit();
        }
    }

    /// Answers since a date, oldest first: of the accounts given (ClaudeAccount.Id), or of every account when null.
    public List<Activity.TokenEvent> TokenEventsSince(DateTimeOffset from, IReadOnlyCollection<string>? accounts = null)
    {
        lock (_lock)
        {
            using var cmd = _db.CreateCommand();
            var only = "";
            if (accounts is not null)
            {
                var names = accounts.Select((a, i) => { cmd.Parameters.AddWithValue($"$a{i}", a); return $"$a{i}"; }).ToList();
                only = names.Count == 0 ? " AND 0" : $" AND account IN ({string.Join(", ", names)})";
            }
            cmd.CommandText = $"""
                SELECT key, at, session, project, model, input, output, cache_read, write_5m, write_1h, web_searches
                FROM token_events WHERE at >= $from{only} ORDER BY at;
                """;
            cmd.Parameters.AddWithValue("$from", from.ToUnixTimeMilliseconds());
            using var r = cmd.ExecuteReader();
            var list = new List<Activity.TokenEvent>();
            while (r.Read())
            {
                list.Add(new Activity.TokenEvent(r.GetString(0), DateTimeOffset.FromUnixTimeMilliseconds(r.GetInt64(1)), r.GetString(2), r.GetString(3),
                    r.GetString(4), r.GetInt64(5), r.GetInt64(6), r.GetInt64(7), r.GetInt64(8), r.GetInt64(9), r.GetInt32(10)));
            }
            return list;
        }
    }

    /// The oldest answer kept, if any.
    public DateTimeOffset? FirstTokenEvent()
    {
        lock (_lock)
        {
            return Scalar("SELECT MIN(at) FROM token_events;") is long ms ? DateTimeOffset.FromUnixTimeMilliseconds(ms) : null;
        }
    }

    /// How far each session log has been read: path -> (bytes read, length and modified time then, and the
    /// account that read it: "" for one read before accounts, which only the default account did).
    public Dictionary<string, (long Offset, long Length, long Modified, string Account)> TranscriptFiles()
    {
        lock (_lock)
        {
            using var cmd = _db.CreateCommand();
            cmd.CommandText = "SELECT path, offset, length, modified, account FROM transcript_files;";
            using var r = cmd.ExecuteReader();
            var map = new Dictionary<string, (long, long, long, string)>(StringComparer.OrdinalIgnoreCase);
            while (r.Read()) map[r.GetString(0)] = (r.GetInt64(1), r.GetInt64(2), r.GetInt64(3), r.IsDBNull(4) ? "" : r.GetString(4));
            return map;
        }
    }

    public void SetTranscriptFile(string path, long offset, long length, long modified, string account = "")
    {
        lock (_lock)
        {
            using var cmd = _db.CreateCommand();
            cmd.CommandText = "INSERT OR REPLACE INTO transcript_files (path, offset, length, modified, account) VALUES ($p, $o, $l, $m, $account);";
            cmd.Parameters.AddWithValue("$account", account);
            cmd.Parameters.AddWithValue("$p", path);
            cmd.Parameters.AddWithValue("$o", offset);
            cmd.Parameters.AddWithValue("$l", length);
            cmd.Parameters.AddWithValue("$m", modified);
            cmd.ExecuteNonQuery();
        }
    }

    /// The state keys of an account's pause: the default account keeps the keys it had before accounts.
    private static (string Until, string Count) HoldKeys(string account) =>
        account.Length == 0 ? ("hold_until", "hold_count") : ($"hold_until:{account}", $"hold_count:{account}");

    /// The account's rate-limit pause in force, kept so a restart (an update, the widget board's handover,
    /// signing in) never asks Anthropic again before the pause ends or restarts the ladder.
    /// Each sign-in token has its own budget, so one account's pause never holds another.
    public RateLimitHold? Hold(string account = "")
    {
        var keys = HoldKeys(account);
        lock (_lock)
        {
            using var cmd = _db.CreateCommand();
            cmd.CommandText = "SELECT key, value FROM state WHERE key IN ($until, $count);";
            cmd.Parameters.AddWithValue("$until", keys.Until);
            cmd.Parameters.AddWithValue("$count", keys.Count);
            using var reader = cmd.ExecuteReader();
            DateTimeOffset? until = null;
            var count = 0;
            while (reader.Read())
            {
                var value = reader.GetString(1);
                if (reader.GetString(0) == keys.Until) until = Parse(value);
                else count = int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var n) ? n : 0;
            }
            return until is { } u ? new RateLimitHold(u, count) : null;
        }
    }

    /// Saves the pause, or clears it (null) after a good answer.
    public void SetHold(RateLimitHold? hold, string account = "")
    {
        var keys = HoldKeys(account);
        lock (_lock)
        {
            using var cmd = _db.CreateCommand();
            cmd.Parameters.AddWithValue("$untilKey", keys.Until);
            cmd.Parameters.AddWithValue("$countKey", keys.Count);
            if (hold is null) cmd.CommandText = "DELETE FROM state WHERE key IN ($untilKey, $countKey);";
            else
            {
                cmd.CommandText = "INSERT OR REPLACE INTO state (key, value) VALUES ($untilKey, $until), ($countKey, $count);";
                cmd.Parameters.AddWithValue("$until", Stamp(hold.Until));
                cmd.Parameters.AddWithValue("$count", hold.Count.ToString(CultureInfo.InvariantCulture));
            }
            cmd.ExecuteNonQuery();
        }
    }

    public int Count()
    {
        lock (_lock) return Convert.ToInt32(Scalar("SELECT COUNT(*) FROM samples;"), CultureInfo.InvariantCulture);
    }

    // UTC, fixed width: text order is time order.
    private static string Stamp(DateTimeOffset at) => at.UtcDateTime.ToString("yyyy-MM-ddTHH:mm:ss.fffZ", CultureInfo.InvariantCulture);

    private static DateTimeOffset Parse(string text) =>
        DateTimeOffset.Parse(text, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal);

    private void Exec(string sql)
    {
        using var cmd = _db.CreateCommand();
        cmd.CommandText = sql;
        cmd.ExecuteNonQuery();
    }

    private object? Scalar(string sql)
    {
        using var cmd = _db.CreateCommand();
        cmd.CommandText = sql;
        return cmd.ExecuteScalar();
    }

    public void Dispose() => _db.Dispose();
}
