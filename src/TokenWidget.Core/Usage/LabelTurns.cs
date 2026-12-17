namespace TokenWidget.Core.Usage;

/// One account in the label's turns: whether Claude Code waits for an approval on it (Clawd rings),
/// and whether it rests (LabelTurns.Resting).
public readonly record struct TurnMember(string Id, bool Asking = false, bool Resting = false);

/// Where the turns stand: the account shown, the one sliding in (Index while one holds), and how far
/// the slide has come (0 while one holds).
public readonly record struct LabelTurn(int Index, int Next, double Progress);

/// The taskbar label's "take turns": each account's numbers (and Clawd) hold for the interval, then
/// slide out as the next account's slide in. An account Claude Code waits on for an approval takes
/// the label until it is answered (several take turns among themselves), and accounts resting an
/// hour sit out while another is busy.
public static class LabelTurns
{
    /// How long one slide takes.
    public static readonly TimeSpan Slide = TimeSpan.FromMilliseconds(320);

    /// The intervals Settings offers, in seconds; 10 is the default.
    public static readonly int[] Choices = [5, 10, 30, 60];
    public const int DefaultSeconds = 10;

    /// An account with no Claude Code activity and no rise in its numbers for this long rests.
    public static readonly TimeSpan RestAfter = TimeSpan.FromHours(1);

    /// Resting: Claude Code wrote nothing to its logs and its numbers rose nowhere for an hour (they
    /// rise from claude.ai and other tools on the sign-in too). Null is never, or not in that hour.
    public static bool Resting(DateTimeOffset now, DateTimeOffset? lastClaudeCode, DateTimeOffset? lastRose) =>
        (lastClaudeCode is not { } code || now - code >= RestAfter) && (lastRose is not { } rose || now - rose >= RestAfter);

    /// The accounts that take turns now, by index: the ones asking for an approval if any, else the
    /// ones not resting if any, else all.
    public static IReadOnlyList<int> InTurn(IReadOnlyList<TurnMember> members)
    {
        var all = Enumerable.Range(0, members.Count).ToList();
        var asking = all.Where(i => members[i].Asking).ToList();
        if (asking.Count > 0) return asking;
        var busy = all.Where(i => !members[i].Resting).ToList();
        return busy.Count > 0 ? busy : all;
    }

    /// The last time any of the numbers rose from one answer to the next (a reset to a lower number
    /// is not use), from answers in time order; null when none rose.
    public static DateTimeOffset? LastRose(IEnumerable<(DateTimeOffset At, IReadOnlyList<(string Id, int Percent)> Numbers)> answers)
    {
        DateTimeOffset? rose = null;
        var before = new Dictionary<string, int>();
        foreach (var (at, numbers) in answers)
            foreach (var (id, percent) in numbers)
            {
                if (before.TryGetValue(id, out var was) && percent > was) rose = at;
                before[id] = percent;
            }
        return rose;
    }

    /// Slow at both ends, so the numbers neither jump off nor land with a bump.
    public static double Ease(double t)
    {
        t = Math.Clamp(t, 0, 1);
        return t < 0.5 ? 4 * t * t * t : 1 - Math.Pow(-2 * t + 2, 3) / 2;
    }
}

/// The turns of one label, by account id so they survive accounts coming, going and redrawing. Time
/// is the label's own clock (it stops while the pointer is on the label), so a hold pauses with it.
public sealed class LabelRotation
{
    private string? _current, _next;
    private TimeSpan _holdFrom, _slideFrom;
    private bool _held;

    /// Where the turns are at now, moving them on: the hold ends after every, an account that leaves
    /// the turns (one asking took over) gives way at once, and one holding alone (the only one asking,
    /// or the only one busy) holds a full interval more once others join. With animate off a turn swaps.
    public LabelTurn At(TimeSpan now, IReadOnlyList<TurnMember> members, TimeSpan every, bool animate)
    {
        if (members.Count == 0) return default;
        var inTurn = LabelTurns.InTurn(members);
        var current = IndexOf(members, _current);
        if (current < 0)
        {
            current = inTurn[0];
            (_current, _next, _holdFrom, _held) = (members[current].Id, null, now, false);
        }
        if (_next is not null)
        {
            var next = IndexOf(members, _next);
            if (next < 0) (_next, _holdFrom) = (null, now);
            else
            {
                var progress = animate ? (now - _slideFrom) / LabelTurns.Slide : 1;
                if (progress < 1) return new(current, next, LabelTurns.Ease(Math.Max(0, progress)));
                (_current, _next, _holdFrom) = (_next, null, _slideFrom + (animate ? LabelTurns.Slide : TimeSpan.Zero));
                current = next;
            }
        }
        var stays = inTurn.Contains(current);
        if (stays && inTurn.Count == 1)
        {
            _held = true;
            return new(current, current, 0);
        }
        // Others joined one holding alone: it gets a full interval from now.
        if (_held && stays) (_holdFrom, _held) = (now, false);
        _held = false;
        if (stays && now - _holdFrom < every) return new(current, current, 0);
        var target = After(current, inTurn, members.Count);
        if (target == current) return new(current, current, 0);
        if (!animate)
        {
            (_current, _holdFrom) = (members[target].Id, now);
            return new(target, target, 0);
        }
        (_next, _slideFrom) = (members[target].Id, now);
        return new(current, target, 0);
    }

    /// Time until the picture changes: the rest of a hold, one frame while sliding (or about to),
    /// never while one holds alone.
    public TimeSpan Wait(TimeSpan now, IReadOnlyList<TurnMember> members, TimeSpan every, TimeSpan frame)
    {
        if (members.Count < 2) return TimeSpan.MaxValue;
        if (_next is not null) return frame;
        var inTurn = LabelTurns.InTurn(members);
        var current = IndexOf(members, _current);
        if (current < 0 || !inTurn.Contains(current)) return frame;
        if (inTurn.Count == 1) return TimeSpan.MaxValue;
        if (_held) return every;
        var left = _holdFrom + every - now;
        return left > frame ? left : frame;
    }

    private static int IndexOf(IReadOnlyList<TurnMember> members, string? id)
    {
        if (id is null) return -1;
        for (var i = 0; i < members.Count; i++)
            if (members[i].Id == id) return i;
        return -1;
    }

    /// The first account in the turns after this one, in account order, around the end.
    private static int After(int current, IReadOnlyList<int> inTurn, int count)
    {
        for (var step = 1; step <= count; step++)
        {
            var i = (current + step) % count;
            if (inTurn.Contains(i)) return i;
        }
        return current;
    }
}
