using System.Net;
using System.Text.Json;

namespace TokenWidget.Core.Usage;

public enum UsageErrorKind { NoCredentials, TokenExpired, RateLimited, Http, Network, InvalidResponse }

public sealed class UsageException(UsageErrorKind kind, string message, TimeSpan? retryAfter = null, int? statusCode = null, string? detail = null)
    : Exception(message)
{
    public UsageErrorKind Kind { get; } = kind;
    public TimeSpan? RetryAfter { get; } = retryAfter;
    public int? StatusCode { get; } = statusCode;
    /// For the log: the raw retry-after, x-should-retry and request-id headers. Never the token.
    public string? Detail { get; } = detail;
}

/// The one call the app makes: GET api.anthropic.com/api/oauth/usage with the Claude Code token.
/// Read only: it never sends messages, reads conversations, or changes the account.
public sealed class UsageClient(HttpClient http, Func<string>? claudeCodeVersion = null)
{
    public static readonly Uri UsageUri = new("https://api.anthropic.com/api/oauth/usage");

    // Found on the first fetch, on the poller's thread: running `claude --version` takes a moment.
    private readonly Lazy<string> _version = new(() => claudeCodeVersion?.Invoke() ?? "0.0.0");

    /// Returns the raw JSON (kept as the offline cache) and its decoded form.
    public async Task<(string Json, UsageResponse Usage)> FetchAsync(string token, CancellationToken cancel = default)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, UsageUri);
        request.Headers.TryAddWithoutValidation("Authorization", $"Bearer {token}");
        request.Headers.TryAddWithoutValidation("anthropic-beta", "oauth-2025-04-20");
        request.Headers.TryAddWithoutValidation("User-Agent", $"claude-code/{_version.Value}");

        HttpResponseMessage response;
        try { response = await http.SendAsync(request, cancel).ConfigureAwait(false); }
        catch (HttpRequestException e) { throw new UsageException(UsageErrorKind.Network, e.Message); }
        catch (TaskCanceledException) when (!cancel.IsCancellationRequested) { throw new UsageException(UsageErrorKind.Network, "The request timed out."); }

        using (response)
        {
            var status = (int)response.StatusCode;
            switch (response.StatusCode)
            {
                case HttpStatusCode.OK:
                    var json = await response.Content.ReadAsStringAsync(cancel).ConfigureAwait(false);
                    try { return (json, UsageParser.Parse(json)); }
                    catch (JsonException) { throw new UsageException(UsageErrorKind.InvalidResponse, "The usage answer could not be read.", statusCode: status); }
                case HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden:
                    throw new UsageException(UsageErrorKind.TokenExpired, "The Claude Code sign-in has expired.", statusCode: status);
                case HttpStatusCode.TooManyRequests:
                    throw new UsageException(UsageErrorKind.RateLimited, "Anthropic asked to slow down.", RetryAfterOf(response), status, DetailOf(response));
                default:
                    // 5xx and 529 (overloaded) may carry a retry-after too: the poller waits at least that long.
                    throw new UsageException(UsageErrorKind.Http, $"Anthropic answered HTTP {status}.", RetryAfterOf(response), status, DetailOf(response));
            }
        }
    }

    private static string DetailOf(HttpResponseMessage response)
    {
        string Header(string name) => response.Headers.TryGetValues(name, out var v) ? string.Join(",", v) : "none";
        return $"retry-after={Header("retry-after")} x-should-retry={Header("x-should-retry")} request-id={Header("request-id")}";
    }

    /// Anthropic's docs: retry-after is the number of seconds to wait; earlier retries might fail.
    /// 0 or missing means no hint (the usage endpoint often sends 0), so the caller backs off on its own.
    private static TimeSpan? RetryAfterOf(HttpResponseMessage response)
    {
        var header = response.Headers.RetryAfter;
        if (header?.Delta is { } delta && delta > TimeSpan.Zero) return delta;
        if (header?.Date is { } date && date > DateTimeOffset.UtcNow) return date - DateTimeOffset.UtcNow;
        return null;
    }
}
