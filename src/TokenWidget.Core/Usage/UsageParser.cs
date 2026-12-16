using System.Globalization;
using System.Text.Json;

namespace TokenWidget.Core.Usage;

/// Decodes the usage response as tolerantly as TokenEater does (UsageModels.swift):
/// - unknown keys are ignored, a broken bucket becomes null, never the whole answer;
/// - a flat key (five_hour, seven_day, seven_day_sonnet...) that carries a utilization wins whole,
///   its resets_at included, even when that is null;
/// - otherwise the matching entry of the `limits` array fills in: `session` and `weekly_all`
///   only when they carry no scope, `weekly_scoped` by the model's display name;
/// - a null utilization is unknown, not 0 %;
/// - resets_at may be an ISO 8601 string or epoch seconds (or milliseconds).
public static class UsageParser
{
    public static UsageResponse Parse(string json)
    {
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        if (root.ValueKind != JsonValueKind.Object) throw new JsonException("usage response is not an object");

        var limits = ReadLimits(root);
        return new UsageResponse
        {
            FiveHour = Resolve(root, "five_hour", Unscoped(limits, "session")),
            SevenDay = Resolve(root, "seven_day", Unscoped(limits, "weekly_all")),
            SevenDaySonnet = Resolve(root, "seven_day_sonnet", WeeklyScoped(limits, "Sonnet")),
            SevenDayOpus = Resolve(root, "seven_day_opus", WeeklyScoped(limits, "Opus")),
            SevenDayFable = Resolve(root, "seven_day_fable", WeeklyScoped(limits, "Fable")),
            SevenDayOauthApps = Resolve(root, "seven_day_oauth_apps", null),
            SevenDayCowork = Resolve(root, "seven_day_cowork", null),
            ExtraUsage = ReadExtraUsage(root),
            WeeklyBreakdown = ReadBreakdown(root),
        };
    }

    private sealed record Limit(string? Kind, double? Percent, DateTimeOffset? ResetsAt, bool HasScope, string? ModelName);

    private static UsageBucket? Resolve(JsonElement root, string key, UsageBucket? fallback)
    {
        double? utilization = null;
        DateTimeOffset? resetsAt = null;
        if (root.TryGetProperty(key, out var raw) && raw.ValueKind == JsonValueKind.Object)
        {
            utilization = LenientDouble(raw, "utilization");
            resetsAt = LenientTimestamp(raw, "resets_at");
        }
        if (utilization is { } u) return new UsageBucket(u, resetsAt);
        if (fallback is null) return null;
        return fallback with { ResetsAt = fallback.ResetsAt ?? resetsAt };
    }

    private static UsageBucket? Unscoped(List<Limit> limits, string kind) =>
        limits.Where(l => l.Kind == kind && !l.HasScope && l.Percent is not null)
              .Select(l => new UsageBucket(l.Percent!.Value, l.ResetsAt)).FirstOrDefault();

    private static UsageBucket? WeeklyScoped(List<Limit> limits, string modelName) =>
        limits.Where(l => l.Kind == "weekly_scoped" && l.Percent is not null
                          && string.Equals(l.ModelName, modelName, StringComparison.OrdinalIgnoreCase))
              .Select(l => new UsageBucket(l.Percent!.Value, l.ResetsAt)).FirstOrDefault();

    private static List<Limit> ReadLimits(JsonElement root)
    {
        var list = new List<Limit>();
        if (!root.TryGetProperty("limits", out var array) || array.ValueKind != JsonValueKind.Array) return list;
        foreach (var entry in array.EnumerateArray())
        {
            // One malformed entry never takes its siblings with it.
            if (entry.ValueKind != JsonValueKind.Object) continue;
            var hasScope = entry.TryGetProperty("scope", out var scope) && scope.ValueKind != JsonValueKind.Null;
            string? model = null;
            if (hasScope && scope.ValueKind == JsonValueKind.Object
                && scope.TryGetProperty("model", out var m) && m.ValueKind == JsonValueKind.Object)
                model = LenientString(m, "display_name");
            list.Add(new Limit(LenientString(entry, "kind"), LenientDouble(entry, "percent"),
                LenientTimestamp(entry, "resets_at"), hasScope, model));
        }
        return list;
    }

    private static ExtraUsage? ReadExtraUsage(JsonElement root)
    {
        if (!root.TryGetProperty("extra_usage", out var e) || e.ValueKind != JsonValueKind.Object) return null;
        if (!e.TryGetProperty("is_enabled", out var enabled) || enabled.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
            return null;
        return new ExtraUsage(
            enabled.GetBoolean(),
            LenientDouble(e, "monthly_limit"),
            LenientDouble(e, "used_credits"),
            LenientDouble(e, "utilization"),
            LenientString(e, "currency"),
            LenientString(e, "disabled_reason"));
    }

    private static List<BreakdownRow> ReadBreakdown(JsonElement root)
    {
        var rows = new List<BreakdownRow>();
        if (!root.TryGetProperty("seven_day_breakdown", out var b) || b.ValueKind != JsonValueKind.Object) return rows;
        if (!b.TryGetProperty("rows", out var array) || array.ValueKind != JsonValueKind.Array) return rows;
        foreach (var row in array.EnumerateArray())
        {
            if (row.ValueKind != JsonValueKind.Object) continue;
            var key = LenientString(row, "key");
            var name = LenientString(row, "display_name") ?? key;
            if (key is null || name is null) continue;
            rows.Add(new BreakdownRow(key, name, LenientDouble(row, "percent") ?? 0, LenientDouble(row, "percent_of_limit") ?? 0));
        }
        return rows;
    }

    /// A finite JSON number. Null, absent, a string or anything else is null.
    private static double? LenientDouble(JsonElement obj, string key) =>
        obj.TryGetProperty(key, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetDouble(out var d) && double.IsFinite(d)
            ? d : null;

    private static string? LenientString(JsonElement obj, string key) =>
        obj.TryGetProperty(key, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    /// An ISO 8601 string, or a Unix timestamp in seconds (milliseconds when implausibly large for seconds).
    internal static DateTimeOffset? LenientTimestamp(JsonElement obj, string key)
    {
        if (!obj.TryGetProperty(key, out var v)) return null;
        if (v.ValueKind == JsonValueKind.String)
        {
            return DateTimeOffset.TryParse(v.GetString(), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var parsed)
                ? parsed : null;
        }
        if (v.ValueKind == JsonValueKind.Number && v.TryGetDouble(out var epoch) && double.IsFinite(epoch))
        {
            var seconds = epoch > 100_000_000_000 ? epoch / 1000 : epoch;
            return DateTimeOffset.FromUnixTimeMilliseconds((long)(seconds * 1000));
        }
        return null;
    }
}
