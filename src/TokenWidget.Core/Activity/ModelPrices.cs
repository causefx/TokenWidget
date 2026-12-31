using System.Text.RegularExpressions;

namespace TokenWidget.Core.Activity;

/// Dollars by kind of token.
public readonly record struct CostParts(double Input, double Output, double CacheRead, double CacheWrite)
{
    public double Total => Input + Output + CacheRead + CacheWrite;

    public static CostParts operator +(CostParts a, CostParts b) =>
        new(a.Input + b.Input, a.Output + b.Output, a.CacheRead + b.CacheRead, a.CacheWrite + b.CacheWrite);
}

/// Dollars per million tokens. LongAbove: prompts over this many tokens cost the Long* prices (Haiku 5.5).
public sealed record ModelPrice(double Input, double Output, double CacheRead, long LongAbove = 0, double LongInput = 0, double LongOutput = 0, double LongCacheRead = 0)
{
    /// Cache writes cost the input price times 1.25 for the 5-minute cache, times 2 for the 1-hour one.
    public const double Write5mFactor = 1.25, Write1hFactor = 2;

    public (double Input, double Output, double CacheRead) For(long prompt) =>
        LongAbove > 0 && prompt > LongAbove ? (LongInput, LongOutput, LongCacheRead) : (Input, Output, CacheRead);
}

/// What an answer would cost on the API, pay as you go: the "API equivalent" of a subscription's use.
/// Anthropic's list prices (December 2026). Checked against Claude Code's own cost-state records:
/// within 0.5 % for Opus and Sonnet. Unknown models get no price, never a guess.
public static partial class ModelPrices
{
    /// Web search: $10 per 1,000 searches.
    public const double WebSearch = 0.01;

    private static readonly Dictionary<string, ModelPrice> Table = new()
    {
        ["claude-fable-5-2"] = new(8, 40, 0.20),
        ["claude-mythos-5-2"] = new(8, 40, 0.20),
        ["claude-fable-5-1"] = new(10, 50, 0.25),
        ["claude-mythos-5-1"] = new(10, 50, 0.25),
        ["claude-fable-5"] = new(10, 50, 1.00),
        ["claude-mythos-5"] = new(10, 50, 1.00),
        ["claude-opus-5-6"] = new(4, 20, 0.20),
        ["claude-opus-5-5"] = new(4, 20, 0.20),
        ["claude-opus-5"] = new(5, 25, 0.50),
        ["claude-opus-4-8"] = new(5, 25, 0.50),
        ["claude-opus-4-7"] = new(5, 25, 0.50),
        ["claude-opus-4-6"] = new(5, 25, 0.50),
        ["claude-opus-4-5"] = new(5, 25, 0.50),
        ["claude-sonnet-5-6"] = new(2, 10, 0.10),
        ["claude-sonnet-5-5"] = new(2, 10, 0.10),
        ["claude-sonnet-5"] = new(2, 10, 0.20),
        ["claude-sonnet-4-6"] = new(3, 15, 0.30),
        ["claude-sonnet-4-5"] = new(3, 15, 0.30),
        ["claude-haiku-5-5"] = new(0.10, 0.50, 0.01, LongAbove: 100_000, LongInput: 0.50, LongOutput: 2.50, LongCacheRead: 0.05),
        ["claude-haiku-4-5"] = new(1, 5, 0.10),
    };

    /// "claude-opus-5-5", also with a date ("-20260401") or a context tag ("[1m]").
    public static ModelPrice? Of(string model) => Table.GetValueOrDefault(Normalize(model));

    public static string Normalize(string model) => DateOrTag().Replace(model.Trim().ToLowerInvariant(), "");

    [GeneratedRegex(@"(-\d{8}|\[[^\]]*\])$")]
    private static partial Regex DateOrTag();

    /// Dollars for one answer, or null when the model has no price here.
    public static double? Cost(TokenEvent e) => Parts(e)?.Total;

    /// Dollars for one answer by kind of token (web searches count with the output), or null without a price.
    public static CostParts? Parts(TokenEvent e)
    {
        if (Of(e.Model) is not { } price) return null;
        var (input, output, read) = price.For(e.Prompt);
        return new CostParts(
            e.Input * input / 1e6,
            e.Output * output / 1e6 + e.WebSearches * WebSearch,
            e.CacheRead * read / 1e6,
            (e.CacheWrite5m * input * ModelPrice.Write5mFactor + e.CacheWrite1h * input * ModelPrice.Write1hFactor) / 1e6);
    }

    /// What the cache saved on one answer: its cache reads at the full input price, less what they cost.
    public static double CacheSaving(TokenEvent e)
    {
        if (Of(e.Model) is not { } price) return 0;
        var (input, _, read) = price.For(e.Prompt);
        return e.CacheRead * (input - read) / 1e6;
    }

    /// "claude-opus-5-5" -> "Opus 5.5", "claude-haiku-4-5-20251001" -> "Haiku 4.5". Anything else stays as it is.
    public static string DisplayName(string model)
    {
        var m = ModelName().Match(Normalize(model));
        if (!m.Success) return model;
        var family = m.Groups[1].Value;
        return $"{char.ToUpperInvariant(family[0])}{family[1..]} {m.Groups[2].Value.Replace('-', '.')}";
    }

    [GeneratedRegex(@"^claude-([a-z]+)-(\d+(?:-\d+)?)$")]
    private static partial Regex ModelName();
}
