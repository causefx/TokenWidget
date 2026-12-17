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

    public void Add(UsageSample sample)
    {
        lock (_lock)
        {
            using var cmd = _db.CreateCommand();
            cmd.CommandText = "INSERT INTO samples (fetched_at, json) VALUES ($at, $json); DELETE FROM samples WHERE fetched_at < $cutoff;";
            cmd.Parameters.AddWithValue("$at", Stamp(sample.FetchedAt));
            cmd.Parameters.AddWithValue("$json", sample.Json);
            cmd.Parameters.AddWithValue("$cutoff", Stamp(sample.FetchedAt - Retention));
            cmd.ExecuteNonQuery();
        }
    }

    public UsageSample? Latest()
    {
        lock (_lock)
        {
            using var cmd = _db.CreateCommand();
            cmd.CommandText = "SELECT fetched_at, json FROM samples ORDER BY fetched_at DESC, id DESC LIMIT 1;";
            using var reader = cmd.ExecuteReader();
            return reader.Read() ? new UsageSample(Parse(reader.GetString(0)), reader.GetString(1)) : null;
        }
    }

    /// Samples since a date, oldest first.
    public List<UsageSample> Since(DateTimeOffset from)
    {
        lock (_lock)
        {
            using var cmd = _db.CreateCommand();
            cmd.CommandText = "SELECT fetched_at, json FROM samples WHERE fetched_at >= $from ORDER BY fetched_at, id;";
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

    /// Saves answers; one already saved (same key) is replaced, since a log repeats each answer.
    public void AddTokenEvents(IReadOnlyCollection<Activity.TokenEvent> events)
    {
        if (events.Count == 0) return;
        lock (_lock)
        {
            using var tx = _db.BeginTransaction();
            using var cmd = _db.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = """
                INSERT OR REPLACE INTO token_events (key, at, session, project, model, input, output, cache_read, write_5m, write_1h, web_searches)
                VALUES ($key, $at, $session, $project, $model, $input, $output, $read, $w5, $w1, $web);
                """;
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

    /// Answers since a date, oldest first.
    public List<Activity.TokenEvent> TokenEventsSince(DateTimeOffset from)
    {
        lock (_lock)
        {
            using var cmd = _db.CreateCommand();
            cmd.CommandText = """
                SELECT key, at, session, project, model, input, output, cache_read, write_5m, write_1h, web_searches
                FROM token_events WHERE at >= $from ORDER BY at;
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

    /// How far each session log has been read: path -> (bytes read, length and modified time then).
    public Dictionary<string, (long Offset, long Length, long Modified)> TranscriptFiles()
    {
        lock (_lock)
        {
            using var cmd = _db.CreateCommand();
            cmd.CommandText = "SELECT path, offset, length, modified FROM transcript_files;";
            using var r = cmd.ExecuteReader();
            var map = new Dictionary<string, (long, long, long)>(StringComparer.OrdinalIgnoreCase);
            while (r.Read()) map[r.GetString(0)] = (r.GetInt64(1), r.GetInt64(2), r.GetInt64(3));
            return map;
        }
    }

    public void SetTranscriptFile(string path, long offset, long length, long modified)
    {
        lock (_lock)
        {
            using var cmd = _db.CreateCommand();
            cmd.CommandText = "INSERT OR REPLACE INTO transcript_files (path, offset, length, modified) VALUES ($p, $o, $l, $m);";
            cmd.Parameters.AddWithValue("$p", path);
            cmd.Parameters.AddWithValue("$o", offset);
            cmd.Parameters.AddWithValue("$l", length);
            cmd.Parameters.AddWithValue("$m", modified);
            cmd.ExecuteNonQuery();
        }
    }

    /// The rate-limit pause in force, kept so a restart (an update, the widget board's handover,
    /// signing in) never asks Anthropic again before the pause ends or restarts the ladder.
    public RateLimitHold? Hold()
    {
        lock (_lock)
        {
            using var cmd = _db.CreateCommand();
            cmd.CommandText = "SELECT key, value FROM state WHERE key IN ('hold_until', 'hold_count');";
            using var reader = cmd.ExecuteReader();
            DateTimeOffset? until = null;
            var count = 0;
            while (reader.Read())
            {
                var value = reader.GetString(1);
                if (reader.GetString(0) == "hold_until") until = Parse(value);
                else count = int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var n) ? n : 0;
            }
            return until is { } u ? new RateLimitHold(u, count) : null;
        }
    }

    /// Saves the pause, or clears it (null) after a good answer.
    public void SetHold(RateLimitHold? hold)
    {
        lock (_lock)
        {
            using var cmd = _db.CreateCommand();
            if (hold is null) cmd.CommandText = "DELETE FROM state WHERE key IN ('hold_until', 'hold_count');";
            else
            {
                cmd.CommandText = "INSERT OR REPLACE INTO state (key, value) VALUES ('hold_until', $until), ('hold_count', $count);";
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
