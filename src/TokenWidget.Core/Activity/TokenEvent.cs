namespace TokenWidget.Core.Activity;

/// One answer Claude Code got from a model, as its session log records it: when, in which session and
/// folder, which model, and the tokens it was billed for. Never any text.
/// Key is the message id and request id: Claude Code writes the same answer to the log two or three
/// times, so the key keeps it once. An advisor call inside an answer gets the answer's key plus "|advisor|n".
public sealed record TokenEvent(
    string Key,
    DateTimeOffset At,
    string Session,
    string Project,
    string Model,
    long Input,
    long Output,
    long CacheRead,
    long CacheWrite5m,
    long CacheWrite1h,
    int WebSearches = 0)
{
    public long CacheWrite => CacheWrite5m + CacheWrite1h;

    /// Everything the model read for this answer: what decides the long-prompt price.
    public long Prompt => Input + CacheRead + CacheWrite;
}
