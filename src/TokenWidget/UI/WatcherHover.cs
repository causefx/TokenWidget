using TokenWidget.Core.Activity;

namespace TokenWidget.UI;

/// What the agent watchers do under a pointer: whether they are open, around which of them, whose
/// subagents are listed, and how far open each card stands. The overlay asks on every frame, because
/// the cards move under a pointer that rests. It has no window and no clock of its own, so the
/// self-test can rest one on every spot of the strip.
///
/// The bar the pointer came in on keeps its place and the others make room, or a pointer on the first
/// of five would find the second one's card under it. When sessions begin or end meanwhile, the card
/// being read keeps its place the same way. A card holds the strip open wherever on it the pointer is,
/// and beside a list the cards stand still. Without both, an answer moves the cards it was read from,
/// and a pointer at rest makes them shake.
internal sealed class WatcherHover
{
    private readonly SubagentHover _list = new();
    private string? _on;     // the card the pointer is on
    private string? _held;   // the card that keeps its place, until the strip is closed
    private float _heldAt;   // where that one's middle stays, down from the strip's
    private float _level;    // which card the pointer is level with: the ones near it open a little more

    public bool Open { get; private set; }

    /// Whose subagents are listed. Null: nobody's.
    public string? Listed => _list.Open;

    /// The pointer now: at a point of the strip's window (null: not on it), or on the list. rects: where
    /// the cards lie. Returns how long it has to stay before something changes: ask again then.
    public TimeSpan? Look(Win32.POINT? at, bool onList, IReadOnlyList<WatcherCard> cards, IReadOnlyList<WatcherBox> rects, WatcherLook look, float dpi, int width, int height, TimeSpan now)
    {
        var under = at is { } p ? WatcherArt.Under(p.X, p.Y, Open, cards, rects, look, dpi, width) : null;
        _on = under is { } one ? cards[one].Session.Id : null;
        if (!Open && under is { } came) (_held, _heldAt) = (_on, Middle(rects[came]) - height / 2f);
        var was = Listed;
        var wait = _list.Point(onList ? Listed : under is { } i && cards[i].Session is { Subagents.Count: > 0 } helped ? helped.Id : null, now);
        if (at is { } point && (Listed is null || Listed != was))
        {
            (float card, float down) = Held(cards) is { } held ? (held, _heldAt) : ((cards.Count - 1) / 2f, 0f);
            _level = card + (point.Y - height / 2f - down) / WatcherArt.Pitch(look, dpi);
        }
        Open = under is not null || Listed is not null;
        return wait;
    }

    /// Sessions began or ended. was, rects, height: the cards until now, where they lie, and their window.
    /// What is read stays where it is, and the others make room or close up: the card whose subagents are
    /// listed, or the one under the pointer; if its own session ended, the nearest one left.
    public void Keep(IReadOnlyList<WatcherCard> was, IReadOnlyList<WatcherBox> rects, int height, IReadOnlyList<WatcherCard> cards)
    {
        if (!Open && _held is null) return;   // at rest, every bar goes to its own place
        var read = IndexOf(was, Listed ?? _on ?? _held);
        var left = Enumerable.Range(0, was.Count).Where(i => IndexOf(cards, was[i].Session.Id) is not null).OrderBy(i => Math.Abs(i - (read ?? 0))).ToList();
        _held = left.Count > 0 ? was[left[0]].Session.Id : null;
        if (Held(cards) is not { } now) return;
        _heldAt = Middle(rects[left[0]]) - height / 2f;
        _level += now - left[0];
    }

    /// The strip's window: WatcherArt's, or a taller one while the card that keeps its place stands further
    /// from the middle than its bar would, so that no card is cut.
    public (int Width, int Height) Box(IReadOnlyList<WatcherCard> cards, WatcherLook look, float dpi)
    {
        var (width, height) = WatcherArt.Box(cards.Count, look, dpi);
        if (Held(cards) is not { } i) return (width, height);
        var card = WatcherArt.CardHeight * look.Scale * dpi;
        var next = card + WatcherArt.Spacing * dpi;
        var half = MathF.Max(i * next - _heldAt, (cards.Count - 1 - i) * next + _heldAt) + card / 2 + (WatcherArt.PadV + WatcherArt.Tolerance) * dpi;
        return (width, Math.Max(height, 2 * (int)MathF.Round(half)));
    }

    /// How open each card should be.
    public float[] Targets(int count, WatcherLook look, float dpi) =>
        Open ? WatcherArt.Proximities(count, _level, look, dpi) : new float[count];

    /// How far from its own place the stack stands with the cards in these poses, so that the one that
    /// keeps its place does (WatcherArt.Rects).
    public float Shift(IReadOnlyList<WatcherCard> cards, IReadOnlyList<WatcherPose> poses, WatcherLook look, float dpi) =>
        Held(cards) is { } i ? _heldAt - Middle(WatcherArt.Rects(poses, look, dpi, 0, 0)[i]) : 0;

    /// A frame has moved the cards this share of the way to where they go. Closing, the one that held its
    /// place goes back to where its bar belongs, should it have been anywhere else (the pointer came back
    /// before the strip had closed, or a session began or ended). closed: every card is a bar again.
    public void Settle(IReadOnlyList<WatcherCard> cards, WatcherLook look, float dpi, float share, bool closed)
    {
        if (Open) return;
        if (closed) _held = null;
        else if (Held(cards) is { } i) _heldAt += (Middle(WatcherArt.Rects(new WatcherPose[cards.Count], look, dpi, 0, 0)[i]) - _heldAt) * share;
    }

    /// No list any more, at once.
    public void CloseList() => _list.Close();

    /// A card was clicked: see SubagentHover.Done.
    public void Clicked(string card) => _list.Done(card);

    /// The strip is off the screen.
    public void Reset()
    {
        _list.Close();
        (Open, _on, _held) = (false, null, null);
    }

    private int? Held(IReadOnlyList<WatcherCard> cards) => IndexOf(cards, _held);

    private static int? IndexOf(IReadOnlyList<WatcherCard> cards, string? session)
    {
        for (var i = 0; i < cards.Count; i++)
            if (cards[i].Session.Id == session) return i;
        return null;
    }

    private static float Middle(WatcherBox r) => r.Y + r.Height / 2;
}
