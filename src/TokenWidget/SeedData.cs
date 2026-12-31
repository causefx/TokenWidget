using TokenWidget.Core;

namespace TokenWidget;

/// Sample data for snapshots: APP_SEED=1 with APP_STORE in %TEMP% puts one realistic usage answer
/// in an empty store. Shapes follow real answers of the usage endpoint (December 2026).
///   APP_SEED=1 or pro     a Pro plan: session and weekly, credits off, the week's shares
///   APP_SEED=max-models   a Max plan with Sonnet, Opus and Fable weekly limits and credits on
///   APP_SEED=hot          a Max plan used too fast: the session, the week and Opus run out before they reset
///   APP_SEED=ultra        Claude Ultra: a weekly limit and no 5-hour window
///   APP_SEED=accounts     two accounts: Personal on Pro, and Work on a Max plan with model limits
///   APP_SEED=empty        nothing: the empty state
/// Every scenario but empty also writes sample Claude Code session logs for the Activity page.
public static class SeedData
{
    public static void InsertIfRequested(UsageStore store)
    {
        var scenario = Environment.GetEnvironmentVariable("APP_SEED");
        if (string.IsNullOrEmpty(scenario) || scenario == "empty") return;
        if (!AppPaths.IsTestStore)
        {
            AgentLog.Line("APP_SEED ignored: APP_STORE must be a file in %TEMP%");
            return;
        }
        if (scenario == "accounts") AddWorkAccount();
        if (store.Count() > 0) return;
        var now = DateTimeOffset.UtcNow;
        store.Add(new UsageSample(now.AddMinutes(-2), Json(scenario, now)));
        if (scenario == "accounts") store.Add(new UsageSample(now.AddMinutes(-4), Json("max-models", now)), WorkAccountId);
        SeededAnswers = WriteSessionLogs(ActivityService.SeedProjectsFolder, now);
        // Work's own logs, fewer and in other projects, in its own folder's projects.
        if (scenario == "accounts")
            WriteSessionLogs(Path.Combine(AppPaths.Store + ".work", "projects"), now, idPrefix: "work-", days: 60, seed: 11, projectNames: ["client-portal", "billing", "data-pipeline"], runningNow: false);
        // Today's sessions as running ones, for the agent watchers: two at work, one done.
        WriteSessionRegistry(AgentWatch.SeedSessionsFolder, now,
            (4101, "today-web", "web-app", "claude-vscode", "busy", 134, "Rework the checkout flow"),
            (4102, "today-api", "api-server", "cli", "busy", 47, null),
            (4103, "today-infra", "infra", "cli", "idle", 280, null));
        if (scenario == "accounts")
            WriteSessionRegistry(Path.Combine(AppPaths.Store + ".work", "sessions"), now, (4201, "work-today", "client-portal", "cli", "idle", 300, null));
    }

    /// Claude Code's registry of running sessions for seeded logs: "<folder>\<pid>.json", shaped like
    /// the real entries but without the process's start time, since the pids are made up (a test run
    /// takes every entry as running). Title: the name Claude Code gave the conversation.
    public static void WriteSessionRegistry(string folder, DateTimeOffset now,
        params (int Pid, string Session, string Project, string Entrypoint, string Status, int MinutesAgo, string? Title)[] sessions)
    {
        if (Directory.Exists(folder)) Directory.Delete(folder, true);
        Directory.CreateDirectory(folder);
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        foreach (var s in sessions)
        {
            var cwd = Path.Combine(home, "projects", s.Project).Replace(@"\", @"\\");
            var name = s.Title is null ? "" : $"\"name\":\"{s.Title}\",\"nameSource\":\"auto\",";
            File.WriteAllText(Path.Combine(folder, $"{s.Pid}.json"),
                $"{{\"pid\":{s.Pid},\"sessionId\":\"{s.Session}\",\"cwd\":\"{cwd}\",\"startedAt\":{now.AddMinutes(-s.MinutesAgo).ToUnixTimeMilliseconds()},"
                + $"\"version\":\"2.1.350\",\"kind\":\"interactive\",\"entrypoint\":\"{s.Entrypoint}\",{name}"
                + $"\"status\":\"{s.Status}\",\"updatedAt\":{now.ToUnixTimeMilliseconds()},\"statusUpdatedAt\":{now.ToUnixTimeMilliseconds()}}}");
        }
    }

    public const string WorkAccountId = "work";

    /// A second account in the test run's settings, signing in from a folder next to the test store (never a real one).
    private static void AddWorkAccount()
    {
        if (Prefs.Current.Accounts is { Count: > 1 }) return;
        Prefs.Current.Accounts =
        [
            new AccountPrefs { Id = Core.Usage.ClaudeAccount.DefaultId, Name = "Personal" },
            new AccountPrefs { Id = WorkAccountId, Name = "Work", Folder = AppPaths.Store + ".work" },
        ];
        Prefs.Current.Save();
    }

    /// Sample Claude Code session logs for the Activity page, shaped like real ones (December 2026):
    /// 200 days of answers in three projects, each written twice as Claude Code does, prompts and a
    /// cost-state line in between, and two sessions running now. The same every run for a given time.
    /// How many answers the last WriteSessionLogs wrote (each one on two lines): the self-test's expected count.
    public static int SeededAnswers { get; private set; }

    /// Returns how many answers it wrote. idPrefix keeps a second account's message ids apart from the first's.
    public static int WriteSessionLogs(string folder, DateTimeOffset now, string idPrefix = "", int days = 200, int seed = 7,
        string[]? projectNames = null, bool runningNow = true)
    {
        if (Directory.Exists(folder)) Directory.Delete(folder, true);
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        string[] projects = [.. (projectNames ?? ["api-server", "web-app", "infra"]).Select(p => Path.Combine(home, "projects", p))];
        var random = new Random(seed);
        var logs = new Dictionary<string, System.Text.StringBuilder>();
        var n = 0;

        void Answer(string session, int project, DateTimeOffset at, string model, long output, long read, long write)
        {
            var dir = Path.Combine(folder, "C--projects-" + Path.GetFileName(projects[project]));
            var path = Path.Combine(dir, session + ".jsonl");
            if (!logs.TryGetValue(path, out var log)) logs[path] = log = new();
            var cwd = projects[project].Replace(@"\", @"\\");
            var stamp = at.UtcDateTime.ToString("yyyy-MM-ddTHH:mm:ss.fffZ", System.Globalization.CultureInfo.InvariantCulture);
            n++;
            log.Append("{\"type\":\"user\",\"cwd\":\"" + cwd + "\",\"sessionId\":\"" + session + "\",\"timestamp\":\"" + stamp
                + "\",\"message\":{\"role\":\"user\",\"content\":\"sample prompt\"}}").Append('\n');
            var line = $$$"""{"parentUuid":"p{{{idPrefix}}}{{{n}}}","cwd":"{{{cwd}}}","sessionId":"{{{session}}}","type":"assistant","timestamp":"{{{stamp}}}","requestId":"req_{{{idPrefix}}}{{{n}}}","message":{"model":"{{{model}}}","id":"msg_{{{idPrefix}}}{{{n}}}","type":"message","role":"assistant","content":[{"type":"text","text":"sample answer"}],"usage":{"input_tokens":{{{3 + n % 40}}},"cache_creation_input_tokens":{{{write}}},"cache_read_input_tokens":{{{read}}},"output_tokens":{{{output}}},"server_tool_use":{"web_search_requests":0},"cache_creation":{"ephemeral_1h_input_tokens":{{{write}}},"ephemeral_5m_input_tokens":0""" + "}}}}";
            // Claude Code writes an answer once per content block: the same usage twice.
            log.Append(line).Append('\n').Append(line).Append('\n');
        }

        // Earlier days: a working rhythm, lighter at weekends, starting 200 days ago.
        var today = DateOnly.FromDateTime(now.ToLocalTime().Date);
        for (var back = days; back >= 1; back--)
        {
            var day = today.AddDays(-back);
            var weekend = day.DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday;
            var answers = random.Next(0, weekend ? 6 : 26) - (back > 150 ? 12 : 0);
            var start = new DateTimeOffset(day.ToDateTime(new TimeOnly(9, 0)), now.ToLocalTime().Offset);
            for (var i = 0; i < answers; i++)
            {
                var project = random.Next(0, projects.Length);
                var sonnet = random.Next(0, 5) == 0;
                Answer($"{idPrefix}day-{back}-{project}", project, start.AddMinutes(random.Next(0, 600)),
                    sonnet ? "claude-sonnet-5-5" : "claude-opus-5-5", random.Next(2_000, 30_000), random.Next(200_000, 1_400_000), random.Next(5_000, 60_000));
            }
        }

        // Today: two sessions running now (the web app's for 2 h 14 min, the API server's for 47 min), and a quiet infra one.
        void Run(string session, int project, TimeSpan from, TimeSpan to, int answers, string model)
        {
            for (var i = 0; i < answers; i++)
            {
                var at = now - from + (from - to) * i / Math.Max(1, answers - 1);
                Answer(session, project, at, model, 4_000 + 900 * (i % 7), 400_000 + 40_000 * (i % 9), 9_000 + 2_000 * (i % 5));
            }
        }
        if (runningNow)
        {
            Run("today-web", 1, TimeSpan.FromMinutes(134), TimeSpan.FromMinutes(3), 14, "claude-opus-5-5");
            Run("today-api", 0, TimeSpan.FromMinutes(47), TimeSpan.FromMinutes(1), 9, "claude-opus-5-5");
            Run("today-api-sonnet", 0, TimeSpan.FromMinutes(200), TimeSpan.FromMinutes(160), 6, "claude-sonnet-5-5");
            Run("today-infra", 2, TimeSpan.FromMinutes(280), TimeSpan.FromMinutes(250), 4, "claude-opus-5-5");
        }
        // Otherwise one session earlier today, over now.
        else Run($"{idPrefix}today", 0, TimeSpan.FromMinutes(300), TimeSpan.FromMinutes(240), 7, "claude-sonnet-5-5");

        foreach (var (path, log) in logs)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, log.ToString());
        }
        return n;
    }

    public static string Json(string scenario, DateTimeOffset now)
    {
        string At(TimeSpan fromNow) => (now + fromNow).ToString("yyyy-MM-ddTHH:mm:ss.ffffff+00:00");
        var session = At(TimeSpan.FromMinutes(85));
        var week = At(TimeSpan.FromDays(2).Add(TimeSpan.FromHours(4)));
        var breakdown = """
            "seven_day_breakdown":{"rows":[{"key":"claude_code","display_name":"Claude Code","percent":68,"percent_of_limit":31},
              {"key":"chat","display_name":"Chats","percent":27,"percent_of_limit":12},
              {"key":"cowork","display_name":"Cowork","percent":5,"percent_of_limit":2},
              {"key":"other","display_name":"Other","percent":0,"percent_of_limit":0}]}
            """;
        return scenario switch
        {
            "ultra" => $$"""
                {"five_hour":null,"seven_day":{"utilization":38.0,"resets_at":"{{week}}"},
                 "extra_usage":{"is_enabled":false,"monthly_limit":null,"used_credits":0.0,"utilization":null,"currency":"USD","disabled_reason":"overage_not_provisioned"},
                 {{breakdown}} }
                """,
            "max-models" => $$"""
                {"five_hour":{"utilization":72.0,"resets_at":"{{session}}"},
                 "seven_day":{"utilization":46.0,"resets_at":"{{week}}"},
                 "seven_day_sonnet":null,"seven_day_opus":null,
                 "limits":[{"kind":"weekly_scoped","percent":34,"resets_at":"{{week}}","scope":{"model":{"display_name":"Sonnet"} } },
                           {"kind":"weekly_scoped","percent":61,"resets_at":"{{week}}","scope":{"model":{"display_name":"Opus"} } },
                           {"kind":"weekly_scoped","percent":88,"resets_at":"{{week}}","scope":{"model":{"display_name":"Fable"} } }],
                 "extra_usage":{"is_enabled":true,"monthly_limit":5000,"used_credits":1240,"utilization":24.8,"currency":"USD","disabled_reason":null},
                 {{breakdown}} }
                """,
            "hot" => $$"""
                {"five_hour":{"utilization":81.0,"resets_at":"{{At(TimeSpan.FromMinutes(140))}}"},
                 "seven_day":{"utilization":82.0,"resets_at":"{{week}}"},
                 "seven_day_sonnet":null,"seven_day_opus":null,
                 "limits":[{"kind":"weekly_scoped","percent":34,"resets_at":"{{week}}","scope":{"model":{"display_name":"Sonnet"} } },
                           {"kind":"weekly_scoped","percent":91,"resets_at":"{{week}}","scope":{"model":{"display_name":"Opus"} } }],
                 "extra_usage":{"is_enabled":true,"monthly_limit":5000,"used_credits":1240,"utilization":24.8,"currency":"USD","disabled_reason":null},
                 {{breakdown}} }
                """,
            _ => $$"""
                {"five_hour":{"utilization":42.0,"resets_at":"{{session}}"},
                 "seven_day":{"utilization":45.0,"resets_at":"{{week}}"},
                 "seven_day_sonnet":null,"seven_day_opus":null,
                 "extra_usage":{"is_enabled":false,"monthly_limit":null,"used_credits":0.0,"utilization":null,"currency":"USD","disabled_reason":"out_of_credits"},
                 {{breakdown}} }
                """,
        };
    }
}
