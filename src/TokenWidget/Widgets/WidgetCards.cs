using System.Text.Json.Nodes;
using TokenWidget.Core.Usage;
using TokenWidget.UI;

namespace TokenWidget.Widgets;

public enum CardSize { Small, Medium, Large }

/// Builds the Adaptive Card the Widgets board shows, from the same state the window shows.
/// The card is built whole in code (no ${} template binding), so what you see is what was sent.
public static class WidgetCards
{
    public const string RefreshVerb = "refresh";
    public const string OpenVerb = "open";

    /// account: the account shown when there are several; the header names it instead of "Claude usage",
    /// and the advice says how to fix its own sign-in.
    public static string Build(UsageState state, CardSize size, DateTimeOffset now, ClaudeAccount? account = null)
    {
        var title = account is not null ? $"Claude: {account.Name}" : "Claude usage";
        var advice = state.AdviceFor(account);
        var body = new JsonArray();
        var summary = state.Summary;

        if (summary is null || summary.Main.Count == 0)
        {
            body.Add(Text(title, weight: "Bolder"));
            body.Add(Text(advice ?? "Open TokenWidget to check your usage.", subtle: true, wrap: true, size: "Small"));
            return Card(body, withActions: size != CardSize.Small, state);
        }

        if (size != CardSize.Small)
        {
            body.Add(Header(state, now, title));
        }

        // How long a pause would take to help needs a line of its own: only where the card has room for it.
        var pauses = size == CardSize.Medium || (size == CardSize.Large && summary.Models.Count == 0);
        foreach (var metric in summary.Main)
        {
            body.Add(MetricBlock(metric, size, now, first: body.Count == 0, pauses));
        }

        if (size == CardSize.Large)
        {
            foreach (var model in summary.Models) body.Add(CompactRow(model, now));
            if (summary.Extra is { IsEnabled: true } extra)
            {
                body.Add(Row("Usage credits",
                    extra.IsUncapped ? $"${extra.SpentMajor:N2}" : $"{extra.Percent}%",
                    extra.IsUncapped ? null : BarImage.DataUri(extra.Percent, ColorFor(extra.Percent), TrackColor())));
            }
            if (summary.Breakdown.Count > 0)
            {
                var shares = string.Join(" · ", summary.Breakdown.Where(r => r.Percent > 0).Select(r => $"{r.DisplayName} {r.Percent:0}%"));
                if (shares.Length > 0) body.Add(Text($"This week: {shares}", subtle: true, size: "Small", wrap: true, spacing: "Medium"));
            }
        }

        if (state.Error is not null && size != CardSize.Small)
        {
            body.Add(Text(advice ?? "Couldn't update.", color: "Warning", size: "Small", wrap: true, spacing: "Small"));
        }

        return Card(body, withActions: size == CardSize.Large, state);
    }

    private static JsonNode Header(UsageState state, DateTimeOffset now, string title)
    {
        var updated = state.FetchedAt is { } at ? $"Updated {AppModel.Ago(now - at)}" : "";
        var right = string.Join(" · ", new[] { AppModel.PlanName(state.Plan), updated }.Where(s => !string.IsNullOrEmpty(s)));
        return new JsonObject
        {
            ["type"] = "ColumnSet",
            ["columns"] = new JsonArray(
                Column("stretch", Text(title, weight: "Bolder")),
                Column("auto", Text(right, subtle: true, size: "Small"))
            ),
        };
    }

    /// "Session ............ 42%", the bar, then "Resets in 1h25 · On track", or "Runs out around 3:40 PM, resets in 1h25"
    /// in the same line, since a card has little room, and where there is some, "Back on pace at 2:10 PM if you pause".
    private static JsonNode MetricBlock(UsageMetric metric, CardSize size, DateTimeOffset now, bool first, bool pauses)
    {
        var pacing = metric.Pacing(now);
        var runOut = metric.RunOut(now, UsageColors.Of(metric));
        var items = new JsonArray(
            new JsonObject
            {
                ["type"] = "ColumnSet",
                ["columns"] = new JsonArray(
                    Column("stretch", Text(metric.Title, weight: "Bolder", size: size == CardSize.Small ? "Small" : "Default")),
                    Column("auto", Text($"{metric.Percent}%", weight: "Bolder", size: size == CardSize.Small ? "Medium" : "Large",
                        color: UsageColors.Of(metric) switch { Severity.Critical => "Attention", Severity.Warning => "Warning", _ => "Default" }))
                ),
            },
            Image(BarImage.DataUri(metric.Fill, ColorFor(metric.Percent), TrackColor()))
        );

        var reset = size == CardSize.Small || runOut is not null ? metric.Outlook(now, UsageColors.Of(metric))
            : metric.ResetText(now) + (pacing is null ? "" : $" · {pacing.Label}");
        if (reset.Length > 0) items.Add(Text(reset, subtle: runOut is null, size: "Small", spacing: "Small"));
        if (runOut is not null && pauses) items.Add(Text(runOut.PauseText(now), subtle: true, size: "Small", spacing: "None"));

        return new JsonObject
        {
            ["type"] = "Container",
            ["spacing"] = first ? "None" : "Medium",
            ["items"] = items,
        };
    }

    private static JsonNode CompactRow(UsageMetric metric, DateTimeOffset now) =>
        Row($"{metric.Title} (week)", $"{metric.Percent}%", BarImage.DataUri(metric.Fill, ColorFor(metric.Percent), TrackColor()));

    private static JsonNode Row(string title, string value, string? bar)
    {
        var items = new JsonArray(
            new JsonObject
            {
                ["type"] = "ColumnSet",
                ["columns"] = new JsonArray(
                    Column("stretch", Text(title, size: "Small")),
                    Column("auto", Text(value, size: "Small", weight: "Bolder"))
                ),
            }
        );
        if (bar is not null) items.Add(Image(bar));
        return new JsonObject { ["type"] = "Container", ["spacing"] = "Medium", ["items"] = items };
    }

    /// The bar's color at the levels in Settings. The board can be light or dark and the card can't
    /// tell which, so a preset's colors are moved toward the middle until they show on both.
    /// The numbers stay in the board's own named colors: Adaptive Cards text takes no hex.
    public static BarImage.Rgba ColorFor(double percent)
    {
        var severity = UsageColors.Of(percent);
        var preset = UsageColors.Current;
        if (preset.Dark is null) return severity switch { Severity.Critical => BarImage.Red, Severity.Warning => BarImage.Amber, _ => BarImage.Blue };
        var rgb = UsageColors.Readable(UsageColors.Readable(preset.Dark[severity], UsageColors.BoardLight, 2), UsageColors.BoardDark, 2);
        return new((byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb, 255);
    }

    /// The bars' empty part: the color picked in Settings, as it is, or the gray that shows on both boards.
    public static BarImage.Rgba TrackColor() =>
        UsageColors.Track is { } rgb ? new((byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb, 255) : BarImage.Track;

    private static string Card(JsonArray body, bool withActions, UsageState state)
    {
        var card = new JsonObject
        {
            ["type"] = "AdaptiveCard",
            ["$schema"] = "http://adaptivecards.io/schemas/adaptive-card.json",
            ["version"] = "1.5",
            ["body"] = body,
            // A tap anywhere on the card opens TokenWidget.
            ["selectAction"] = new JsonObject { ["type"] = "Action.Execute", ["verb"] = OpenVerb },
        };
        if (withActions)
        {
            card["actions"] = new JsonArray(
                new JsonObject { ["type"] = "Action.Execute", ["title"] = state.IsRefreshing ? "Checking…" : "Refresh", ["verb"] = RefreshVerb },
                new JsonObject { ["type"] = "Action.Execute", ["title"] = "Open TokenWidget", ["verb"] = OpenVerb }
            );
        }
        return card.ToJsonString();
    }

    private static JsonNode Column(string width, JsonNode item) => new JsonObject
    {
        ["type"] = "Column",
        ["width"] = width,
        ["verticalContentAlignment"] = "Center",
        ["items"] = new JsonArray(item),
    };

    private static JsonNode Image(string uri) => new JsonObject
    {
        ["type"] = "Image",
        ["url"] = uri,
        ["size"] = "Stretch",
        ["spacing"] = "Small",
        ["altText"] = "",
    };

    private static JsonNode Text(string text, string? weight = null, string? size = null, bool subtle = false,
        bool wrap = false, string? color = null, string? spacing = null)
    {
        var t = new JsonObject { ["type"] = "TextBlock", ["text"] = text, ["wrap"] = wrap };
        if (weight is not null) t["weight"] = weight;
        if (size is not null) t["size"] = size;
        if (subtle) t["isSubtle"] = true;
        if (color is not null) t["color"] = color;
        if (spacing is not null) t["spacing"] = spacing;
        if (!wrap) t["maxLines"] = 1;
        return t;
    }
}
