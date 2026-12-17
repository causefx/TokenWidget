using Microsoft.Data.Sqlite;
using Xunit;
using TokenWidget.Core;
using TokenWidget.Core.Usage;
using TokenWidget.Core.Activity;

/// Several Claude Code accounts (ClaudeAccount): their folders, names, and their own answers and pauses in the store.
public class AccountTests : IDisposable
{
    // Every test gets its own folder in %TEMP%. Never the real home folder or database.
    private readonly string _dir = Directory.CreateTempSubdirectory("TokenWidget-accounts-").FullName;
    private string StorePath => Path.Combine(_dir, "usage.db");

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        try { Directory.Delete(_dir, true); } catch (IOException) { }
    }

    private const string Pro = """{"five_hour":{"utilization":42,"resets_at":null},"seven_day":{"utilization":45,"resets_at":null}}""";
    private const string Team = """{"five_hour":{"utilization":10,"resets_at":null},"seven_day":{"utilization":20,"resets_at":null}}""";

    [Fact]
    public void EachAccountReadsOnlyItsOwnAnswers()
    {
        using var store = new UsageStore(StorePath);
        var now = DateTimeOffset.UtcNow;
        store.Add(new UsageSample(now.AddMinutes(-5), Pro));
        store.Add(new UsageSample(now, Team), "work");
        Assert.Equal(Pro, store.Latest()!.Json);
        Assert.Equal(Team, store.Latest("work")!.Json);
        Assert.Null(store.Latest("client"));
        Assert.Single(store.Since(now.AddHours(-1)));
        Assert.Single(store.Since(now.AddHours(-1), "work"));
    }

    [Fact]
    public void AnswersSavedBeforeAccountsAreTheDefaultAccounts()
    {
        // A store at version 3, the last one before accounts, with an answer and a pause.
        using (var db = new SqliteConnection($"Data Source={StorePath};Pooling=False"))
        {
            db.Open();
            using var cmd = db.CreateCommand();
            cmd.CommandText = """
                CREATE TABLE samples (id INTEGER PRIMARY KEY AUTOINCREMENT, fetched_at TEXT NOT NULL, json TEXT NOT NULL);
                CREATE INDEX samples_fetched_at ON samples(fetched_at);
                CREATE TABLE token_events (key TEXT PRIMARY KEY, at INTEGER NOT NULL, session TEXT NOT NULL, project TEXT NOT NULL, model TEXT NOT NULL,
                    input INTEGER NOT NULL, output INTEGER NOT NULL, cache_read INTEGER NOT NULL, write_5m INTEGER NOT NULL, write_1h INTEGER NOT NULL, web_searches INTEGER NOT NULL);
                CREATE TABLE transcript_files (path TEXT PRIMARY KEY, offset INTEGER NOT NULL, length INTEGER NOT NULL, modified INTEGER NOT NULL);
                CREATE TABLE state (key TEXT PRIMARY KEY, value TEXT NOT NULL);
                INSERT INTO samples (fetched_at, json) VALUES ('2026-12-17T10:00:00.000Z', '{"five_hour":null}');
                INSERT INTO state (key, value) VALUES ('hold_until', '2026-12-17T12:00:00.000Z'), ('hold_count', '2');
                INSERT INTO token_events VALUES ('m1', 1, 's', 'p', 'claude-opus-5-5', 1, 2, 3, 4, 5, 0);
                INSERT INTO transcript_files VALUES ('C:\log.jsonl', 10, 10, 1);
                PRAGMA user_version = 3;
                """;
            cmd.ExecuteNonQuery();
        }
        using var store = new UsageStore(StorePath);
        Assert.Equal("""{"five_hour":null}""", store.Latest(ClaudeAccount.DefaultId)?.Json);
        Assert.Equal(2, store.Hold()?.Count);
        Assert.Null(store.Latest("work"));
        Assert.Null(store.Hold("work"));
        // Activity read before accounts is the default account's.
        Assert.Single(store.TokenEventsSince(DateTimeOffset.UnixEpoch, [ClaudeAccount.DefaultId]));
        Assert.Equal("", store.TranscriptFiles()[@"C:\log.jsonl"].Account);
    }

    [Fact]
    public void OneAccountsPauseNeverHoldsAnother()
    {
        using var store = new UsageStore(StorePath);
        var until = DateTimeOffset.UtcNow.AddHours(1);
        store.SetHold(new RateLimitHold(until, 3), "work");
        Assert.Null(store.Hold());
        Assert.Equal(3, store.Hold("work")?.Count);
        store.SetHold(new RateLimitHold(until, 1));
        store.SetHold(null, "work");
        Assert.Null(store.Hold("work"));
        Assert.Equal(1, store.Hold()?.Count);
    }

    [Fact]
    public async Task EachPollerSavesAndShowsItsOwnAccount()
    {
        using var store = new UsageStore(StorePath);
        store.Add(new UsageSample(DateTimeOffset.UtcNow.AddMinutes(-1), Pro));
        var credential = new ClaudeCredential("token", null, "team");
        using var work = new UsagePoller(() => credential, (_, _) => Task.FromResult((Team, UsageParser.Parse(Team))), store, account: "work");
        // A new account starts empty: the default account's answer is not its own.
        Assert.Null(work.State.Usage);
        await work.RefreshAsync(TestContext.Current.CancellationToken);
        Assert.Equal("Session 10% · Week 20%", work.State.Summary?.TrayLine());
        using var personal = new UsagePoller(() => null, null, store);
        Assert.Equal("Session 42% · Week 45%", personal.State.Summary?.TrayLine());
    }

    [Fact]
    public void ACustomFolderKeepsClaudeCodesCopyInside_TheHomeFolderNextToIt()
    {
        var home = Path.Combine(_dir, "home");
        Assert.Equal(Path.Combine(home, ".claude.json"), ClaudeAccounts.UsageCopyPathIn(Path.Combine(home, ".claude"), home));
        Assert.Equal(Path.Combine(home, ".claude_work", ".claude.json"), ClaudeAccounts.UsageCopyPathIn(Path.Combine(home, ".claude_work"), home));
        var legacy = Path.Combine(home, ".claude_old");
        Directory.CreateDirectory(legacy);
        File.WriteAllText(Path.Combine(legacy, ".config.json"), "{}");
        Assert.Equal(Path.Combine(legacy, ".config.json"), ClaudeAccounts.UsageCopyPathIn(legacy, home));
    }

    [Fact]
    public void SignedInClaudeFoldersInTheHomeFolderAreFound()
    {
        var home = Path.Combine(_dir, "home");
        foreach (var name in new[] { ".claude", ".claude_work", ".claude-client", ".claude_empty", ".claudeish" })
            Directory.CreateDirectory(Path.Combine(home, name));
        foreach (var name in new[] { ".claude", ".claude_work", ".claude-client", ".claudeish" })
            File.WriteAllText(Path.Combine(home, name, ".credentials.json"), "{}");
        File.WriteAllText(Path.Combine(home, ".claude.json"), "{}");
        var found = ClaudeAccounts.Discover(home).Select(Path.GetFileName).ToList();
        Assert.Equal([".claude", ".claude-client", ".claude_work"], found);
    }

    [Fact]
    public void EachAccountsActivityComesFromItsOwnLogs()
    {
        using var store = new UsageStore(StorePath);
        var personal = Path.Combine(_dir, "personal", "projects", "p");
        var work = Path.Combine(_dir, "work", "projects", "p");
        Directory.CreateDirectory(personal);
        Directory.CreateDirectory(work);
        File.WriteAllText(Path.Combine(personal, "s1.jsonl"), TranscriptReaderTests.Line() + "\n");
        File.WriteAllText(Path.Combine(work, "s2.jsonl"), TranscriptReaderTests.Line(id: "msg_2", request: "req_2") + "\n" + TranscriptReaderTests.Line(id: "msg_3", request: "req_3") + "\n");
        var cancel = TestContext.Current.CancellationToken;
        TranscriptScanner.Scan(Path.Combine(_dir, "personal", "projects"), store, cancel);
        TranscriptScanner.Scan(Path.Combine(_dir, "work", "projects"), store, cancel, "work");
        Assert.Single(store.TokenEventsSince(DateTimeOffset.UnixEpoch, [ClaudeAccount.DefaultId]));
        Assert.Equal(2, store.TokenEventsSince(DateTimeOffset.UnixEpoch, ["work"]).Count);
        Assert.Equal(3, store.TokenEventsSince(DateTimeOffset.UnixEpoch, ["", "work"]).Count);
        Assert.Equal(3, store.TokenEventsSince(DateTimeOffset.UnixEpoch).Count);
        Assert.Empty(store.TokenEventsSince(DateTimeOffset.UnixEpoch, []));
    }

    [Fact]
    public void ALogReadForTheWrongAccountIsReadAgainAndRetagged()
    {
        using var store = new UsageStore(StorePath);
        var folder = Path.Combine(_dir, ".claude_work", "projects");
        Directory.CreateDirectory(Path.Combine(folder, "p"));
        File.WriteAllText(Path.Combine(folder, "p", "s.jsonl"), TranscriptReaderTests.Line() + "\n");
        var cancel = TestContext.Current.CancellationToken;
        // Read before accounts: the answers landed on the default account.
        TranscriptScanner.Scan(folder, store, cancel);
        Assert.Single(store.TokenEventsSince(DateTimeOffset.UnixEpoch, [""]));
        // Work claims the folder: unchanged, the log is still read again, and its answer moves to Work.
        Assert.Equal(1, TranscriptScanner.Scan(folder, store, cancel, "work"));
        Assert.Empty(store.TokenEventsSince(DateTimeOffset.UnixEpoch, [""]));
        Assert.Single(store.TokenEventsSince(DateTimeOffset.UnixEpoch, ["work"]));
        Assert.Equal(0, TranscriptScanner.Scan(folder, store, cancel, "work"));
    }

    [Fact]
    public void AnotherAccountsSignInAdviceNamesItsFolder()
    {
        var expired = UsageState.Empty with { Error = UsageErrorKind.TokenExpired };
        var work = new ClaudeAccount("work", @"C:\Users\me\.claude_work", "Work");
        var personal = new ClaudeAccount(ClaudeAccount.DefaultId, @"C:\Users\me\.claude", "Personal");
        Assert.Contains(@"CLAUDE_CONFIG_DIR=C:\Users\me\.claude_work", expired.AdviceFor(work));
        Assert.Equal(expired.ErrorAdvice, expired.AdviceFor(personal));
        Assert.Equal(expired.ErrorAdvice, expired.AdviceFor(null));
        Assert.Contains("/login", (expired with { Error = UsageErrorKind.NoCredentials }).AdviceFor(work));
        var paused = expired with { Error = UsageErrorKind.RateLimited };
        Assert.Equal(paused.ErrorAdvice, paused.AdviceFor(work));
        Assert.Equal("sign-in expired", expired.SignInProblem);
        Assert.Null(paused.SignInProblem);
    }

    [Fact]
    public void AccountsAreNamedAfterTheirFolder()
    {
        Assert.Equal("Personal", ClaudeAccounts.NameFor(@"C:\Users\me\.claude"));
        Assert.Equal("Work", ClaudeAccounts.NameFor(@"C:\Users\me\.claude_work"));
        Assert.Equal("Big client", ClaudeAccounts.NameFor(@"C:\Users\me\.claude-big-client\"));
        Assert.Equal("Agents", ClaudeAccounts.NameFor(@"D:\agents"));
        Assert.Equal("work", ClaudeAccounts.NewId(@"C:\Users\me\.claude_work", []));
        Assert.Equal("work-2", ClaudeAccounts.NewId(@"D:\work", ["work"]));
        Assert.Equal("big-client", ClaudeAccounts.NewId(@"C:\Users\me\.claude-big client", []));
        Assert.Equal("account", ClaudeAccounts.NewId(@"C:\Users\me\.claude", []));
    }
}
