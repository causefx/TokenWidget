namespace TokenWidget.Core.Activity;

/// Which session's subagents are listed beside its card, from where the pointer is on the strip.
///
/// A list opens once the pointer has stayed on a card for a moment, so a pass over the strip opens
/// none. It goes away, or makes room for another card's, after the same moment: the way from a card to
/// its list may cross a corner of the next card, or of the screen, and must not lose it.
public sealed class SubagentHover
{
    public static readonly TimeSpan Rest = TimeSpan.FromMilliseconds(250);

    private bool _waiting;
    private string? _next, _done;
    private TimeSpan _since;

    /// The session whose subagents are listed. Null: none.
    public string? Open { get; private set; }

    /// The pointer is on this session's card, its marks or its list (null: anywhere else). Returns how
    /// long it has to stay before something changes: ask again then. Null: this is where things stand.
    public TimeSpan? Point(string? on, TimeSpan now)
    {
        if (on is not null && on == _done) on = null;
        else _done = null;
        if (on == Open)
        {
            _waiting = false;
            return null;
        }
        if (!_waiting || on != _next) (_waiting, _next, _since) = (true, on, now);
        var left = _since + Rest - now;
        if (left > TimeSpan.Zero) return left;
        (Open, _waiting) = (on, false);
        return null;
    }

    /// Closes the list at once: its session ended, the strip is dragged or hidden.
    public void Close() => (Open, _waiting) = (null, false);

    /// A click on this session's card went to its window: its list must not lie over that, now or in a
    /// moment. It stays away until the pointer has left the card.
    public void Done(string card)
    {
        Close();
        _done = card;
    }
}
