using TokenWidget.Core;

namespace TokenWidget;

/// Sample data for snapshots: APP_SEED=1 with APP_STORE in %TEMP% puts one realistic usage answer
/// in an empty store. Shapes follow real answers of the usage endpoint (December 2026).
///   APP_SEED=1 or pro     a Pro plan: session and weekly, credits off, the week's shares
///   APP_SEED=max-models   a Max plan with Sonnet, Opus and Fable weekly limits and credits on
///   APP_SEED=ultra        Claude Ultra: a weekly limit and no 5-hour window
///   APP_SEED=empty        nothing: the empty state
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
        if (store.Count() > 0) return;
        var now = DateTimeOffset.UtcNow;
        store.Add(new UsageSample(now.AddMinutes(-2), Json(scenario, now)));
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
