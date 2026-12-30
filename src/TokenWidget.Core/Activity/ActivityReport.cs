using System.Globalization;

namespace TokenWidget.Core.Activity;

/// One model's share of a day: tokens by kind and what they would cost on the API.
public sealed record ModelTotal(string Model, long Input, long Output, long CacheRead, long CacheWrite5m, long CacheWrite1h, CostParts? Costs)
{
    public double? Cost => Costs?.Total;
    public string Name => ModelPrices.DisplayName(Model);
    public ModelPrice? Price => ModelPrices.Of(Model);
    public long CacheWrite => CacheWrite5m + CacheWrite1h;
}

/// A folder Claude Code worked in, with what its answers cost and how many tokens they wrote and read fresh.
public sealed record ProjectTotal(string Project, double Cost, long Tokens);

/// A session that answered in the last 15 minutes. Started: the start of its current run of work
/// (answers less than 30 minutes apart), so a session resumed today doesn't count yesterday.
public sealed record ActiveSession(string Session, string Project, DateTimeOffset Started, DateTimeOffset LastAnswer);

/// Days in a row with an answer. Current ends today, or yesterday while today has none yet (the day is not over).
public sealed record DayStreak(int Current, int Longest, int ActiveDays)
{
    /// Over a year of days, oldest first; null days (still to come) end the list.
    public static DayStreak Of(IReadOnlyList<double?> days)
    {
        int longest = 0, run = 0, active = 0, last = -1;
        for (var i = 0; i < days.Count; i++)
        {
            if (days[i] is not { } v) continue;
            last = i;
            if (v > 0) { active++; run++; longest = Math.Max(longest, run); }
            else run = 0;
        }
        var current = 0;
        var from = last >= 0 && days[last] is <= 0 ? last - 1 : last;
        for (var i = from; i >= 0 && days[i] is > 0; i--) current++;
        return new(current, longest, active);
    }
}

/// Everything the Activity page shows, built from saved answers. Times are local: "today" starts at
/// local midnight. Costs are the API's pay-as-you-go prices; answers from an unknown model count 0 $.
public sealed record ActivityReport(
    DateTimeOffset Now,
    DateTimeOffset? Since,
    int Answers,
    double[] LastHours,
    double[] LastWeek,
    double[] LastDays,
    double?[] Year,
    DayOfWeek YearFirstDay,
    double TodayCost,
    double TodaySaved,
    IReadOnlyList<ModelTotal> TodayModels,
    IReadOnlyList<ProjectTotal> TodayProjects,
    IReadOnlyList<ActiveSession> Active,
    IReadOnlyList<string> Tips,
    string? WeekStory,
    bool TodayHasUnpriced,
    int TodayAnswers,
    int TodaySessions)
{
    public const int HourBars = 30, WeekBars = 28, Days = 90, YearWeeks = 53;
    public static readonly TimeSpan HourBar = TimeSpan.FromMinutes(10), WeekBar = TimeSpan.FromHours(6);
    public static readonly TimeSpan ActiveFor = TimeSpan.FromMinutes(15), RunGap = TimeSpan.FromMinutes(30);

    public long TodayInput => TodayModels.Sum(m => m.Input);
    public long TodayOutput => TodayModels.Sum(m => m.Output);
    public long TodayCacheRead => TodayModels.Sum(m => m.CacheRead);
    public long TodayCacheWrite => TodayModels.Sum(m => m.CacheWrite);
    /// The share of today's prompt tokens read from the cache, 0 to 1; null with no prompt tokens.
    public double? TodayCacheHitRate => (TodayInput + TodayCacheRead + TodayCacheWrite) is > 0 and var all ? (double)TodayCacheRead / all : null;
    public DayStreak Streak => DayStreak.Of(Year);

    /// "12 min", "2 h 14 min", "3 d 4 h".
    public static string Duration(TimeSpan span) => span.TotalMinutes switch
    {
        < 1 => "under a minute",
        < 60 => $"{(int)span.TotalMinutes} min",
        < 60 * 24 => span.Minutes == 0 ? $"{(int)span.TotalHours} h" : $"{(int)span.TotalHours} h {span.Minutes} min",
        _ => $"{(int)span.TotalDays} d {span.Hours} h",
    };

    public static ActivityReport Empty(DateTimeOffset now) =>
        Build([], now, TimeZoneInfo.Local, CultureInfo.CurrentCulture.DateTimeFormat.FirstDayOfWeek);

    /// Events in any order. The year chart's columns are weeks starting on firstDay, rows the days.
    public static ActivityReport Build(IReadOnlyList<TokenEvent> events, DateTimeOffset now, TimeZoneInfo zone, DayOfWeek firstDay)
    {
        DateOnly Day(DateTimeOffset at) => DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(at, zone).DateTime);
        var today = Day(now);
        var weekAgo = now - TimeSpan.FromDays(7);

        var hours = new double[HourBars];
        var week = new double[WeekBars];
        var days = new double[Days];
        var yearStart = today.AddDays(-(7 * (YearWeeks - 1) + ((int)today.DayOfWeek - (int)firstDay + 7) % 7));
        var year = new double?[YearWeeks * 7];
        for (var i = 0; i < year.Length; i++) year[i] = yearStart.AddDays(i) <= today ? 0 : null;

        var models = new Dictionary<string, (long In, long Out, long Read, long W5, long W1, CostParts Costs, bool Priced)>();
        var projects = new Dictionary<string, (double Cost, long Tokens)>();
        double todayCost = 0, todaySaved = 0;
        var todayAnswers = 0;
        var todaySessions = new HashSet<string>();
        var unpriced = false;
        var weekByModel = new Dictionary<string, (double Cost, long Output)>();
        var weekByDay = new Dictionary<DateOnly, double>();
        double weekCost = 0, weekSaved = 0, weekWrites = 0;
        // Each session counts in the folder it answered most in: a session can move between folders.
        var weekSessions = new Dictionary<string, Dictionary<string, int>>();
        DateTimeOffset? since = null;

        foreach (var e in events)
        {
            if (since is null || e.At < since) since = e.At;
            var parts = ModelPrices.Parts(e);
            var cost = parts?.Total;
            var dollars = cost ?? 0;
            var day = Day(e.At);

            var h = (int)Math.Floor((e.At - (now - HourBar * HourBars)) / HourBar);
            if (h is >= 0 and < HourBars) hours[h] += dollars;
            var w = (int)Math.Floor((e.At - (now - WeekBar * WeekBars)) / WeekBar);
            if (w is >= 0 and < WeekBars) week[w] += dollars;
            var d = Days - 1 - (today.DayNumber - day.DayNumber);
            if (d is >= 0 and < Days) days[d] += dollars;
            var y = day.DayNumber - yearStart.DayNumber;
            if (y >= 0 && y < year.Length && year[y] is { } v) year[y] = v + dollars;

            if (day == today)
            {
                todayCost += dollars;
                todayAnswers++;
                if (e.Session.Length > 0) todaySessions.Add(e.Session);
                todaySaved += ModelPrices.CacheSaving(e);
                unpriced |= cost is null;
                var m = models.GetValueOrDefault(e.Model);
                models[e.Model] = (m.In + e.Input, m.Out + e.Output, m.Read + e.CacheRead, m.W5 + e.CacheWrite5m, m.W1 + e.CacheWrite1h,
                    m.Costs + (parts ?? default), m.Priced || parts is not null);
                var p = projects.GetValueOrDefault(e.Project);
                projects[e.Project] = (p.Cost + dollars, p.Tokens + e.Input + e.Output + e.CacheWrite);
            }
            if (e.At >= weekAgo && e.At <= now)
            {
                weekCost += dollars;
                weekSaved += ModelPrices.CacheSaving(e);
                if (ModelPrices.Of(e.Model) is { } price)
                {
                    var (input, _, _) = price.For(e.Prompt);
                    weekWrites += (e.CacheWrite5m * input * ModelPrice.Write5mFactor + e.CacheWrite1h * input * ModelPrice.Write1hFactor) / 1e6;
                }
                var m = weekByModel.GetValueOrDefault(e.Model);
                weekByModel[e.Model] = (m.Cost + dollars, m.Output + e.Output);
                weekByDay[day] = weekByDay.GetValueOrDefault(day) + dollars;
                if (e.Session.Length > 0)
                {
                    if (!weekSessions.TryGetValue(e.Session, out var folders)) weekSessions[e.Session] = folders = [];
                    folders[e.Project] = folders.GetValueOrDefault(e.Project) + 1;
                }
            }
        }

        var todayModels = models
            .Select(kv => new ModelTotal(kv.Key, kv.Value.In, kv.Value.Out, kv.Value.Read, kv.Value.W5, kv.Value.W1, kv.Value.Priced ? kv.Value.Costs : null))
            .OrderByDescending(m => m.Cost ?? -1).ThenByDescending(m => m.Output).ToList();
        var todayProjects = projects
            .Select(kv => new ProjectTotal(kv.Key, kv.Value.Cost, kv.Value.Tokens))
            .OrderByDescending(p => p.Cost).ThenByDescending(p => p.Tokens).Take(5).ToList();

        var tips = MakeTips(weekByModel, weekCost, weekSaved, weekWrites);
        var weekProjects = weekSessions.Values.Select(f => f.MaxBy(kv => kv.Value).Key).Where(p => p.Length > 0).Distinct().Count();
        var story = Story(weekSessions.Count, weekProjects, weekByModel, weekByDay, weekCost);

        return new ActivityReport(now, since, events.Count, hours, week, days, year, firstDay, todayCost, todaySaved,
            todayModels, todayProjects, ActiveSessions(events, now), tips, story, unpriced, todayAnswers, todaySessions.Count);
    }

    /// Sessions that answered in the last 15 minutes, the longest-running first.
    public static List<ActiveSession> ActiveSessions(IEnumerable<TokenEvent> events, DateTimeOffset now)
    {
        var list = new List<ActiveSession>();
        foreach (var session in events.Where(e => e.Session.Length > 0 && e.At <= now).GroupBy(e => e.Session))
        {
            var times = session.OrderBy(e => e.At).ToList();
            var last = times[^1];
            if (now - last.At > ActiveFor) continue;
            var start = times.Count - 1;
            while (start > 0 && times[start].At - times[start - 1].At <= RunGap) start--;
            list.Add(new ActiveSession(session.Key, last.Project, times[start].At, last.At));
        }
        return [.. list.OrderBy(s => s.Started)];
    }

    /// Advice with numbers from the last 7 days. Each tip shows only when it has something to say.
    private static List<string> MakeTips(Dictionary<string, (double Cost, long Output)> byModel, double cost, double saved, double writes)
    {
        var tips = new List<string>();
        var output = byModel.Values.Sum(m => m.Output);
        var opus = byModel.Where(kv => ModelPrices.Normalize(kv.Key).StartsWith("claude-opus", StringComparison.Ordinal)).ToList();
        var opusOutput = opus.Sum(kv => kv.Value.Output);
        if (output > 0 && opusOutput >= output / 2 && ModelPrices.Of("claude-sonnet-5-5") is { } sonnet)
        {
            // A quarter of the Opus work, at Sonnet's prices instead.
            var saving = opus.Sum(kv => ModelPrices.Of(kv.Key) is { } p && p.Input > sonnet.Input ? kv.Value.Cost * 0.25 * (1 - sonnet.Input / p.Input) : 0);
            var share = (int)Math.Round(100.0 * opusOutput / output);
            if (saving >= 1)
                tips.Add($"Opus wrote {share}% of your output this week. Moving a quarter of that work to Sonnet would save about {Money(saving)} a week.");
        }
        if (saved >= 1 && cost > 0)
            tips.Add($"Caching saved {Money(saved)} this week, {saved / cost:0.0}x what the week cost. Stable prompts and CLAUDE.md files keep it high.");
        if (cost >= 1 && writes / cost >= 0.4)
            tips.Add($"Writing the cache made {(int)Math.Round(100 * writes / cost)}% of this week's cost. Breaks over an hour let it expire, and the next answer writes it again.");
        return tips;
    }

    /// "12 sessions in 3 projects this week, mostly on Opus 5.5. Busiest day: Tuesday, $41.20."
    private static string? Story(int sessions, int projects, Dictionary<string, (double Cost, long Output)> byModel, Dictionary<DateOnly, double> byDay, double cost)
    {
        if (sessions == 0 || cost <= 0) return null;
        var top = byModel.OrderByDescending(kv => kv.Value.Cost).First();
        var share = (int)Math.Round(100 * top.Value.Cost / cost);
        var busiest = byDay.OrderByDescending(kv => kv.Value).First();
        var who = $"{sessions} {(sessions == 1 ? "session" : "sessions")} in {projects} {(projects == 1 ? "project" : "projects")} this week";
        var model = share >= 95 ? $"all on {ModelPrices.DisplayName(top.Key)}" : $"mostly on {ModelPrices.DisplayName(top.Key)} ({share}% of the cost)";
        return $"{who}, {model}. Busiest day: {busiest.Key.DayOfWeek}, {Money(busiest.Value)}. The week came to {Money(cost)} at API prices.";
    }

    /// "$10.20", "$1,234".
    public static string Money(double dollars) =>
        dollars >= 1000 ? dollars.ToString("$#,0", CultureInfo.InvariantCulture) : dollars.ToString("$0.00", CultureInfo.InvariantCulture);

    /// "860", "2.1K", "23.6M".
    public static string Tokens(long n) => n switch
    {
        >= 1_000_000_000 => (n / 1e9).ToString("0.#", CultureInfo.InvariantCulture) + "B",
        >= 1_000_000 => (n / 1e6).ToString("0.#", CultureInfo.InvariantCulture) + "M",
        >= 1_000 => (n / 1e3).ToString("0.#", CultureInfo.InvariantCulture) + "K",
        _ => n.ToString(CultureInfo.InvariantCulture),
    };
}
