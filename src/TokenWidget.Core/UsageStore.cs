using System.Globalization;
using Microsoft.Data.Sqlite;

namespace TokenWidget.Core;

/// One saved usage answer: when it was fetched, and the raw JSON the API sent (no token, no email).
public sealed record UsageSample(DateTimeOffset FetchedAt, string Json);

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
