using TokenWidget.Core.Activity;

namespace TokenWidget.Core.Usage;

/// What Clawd, Claude Code's mascot on the taskbar label, is doing. Each mood has its own 4-second
/// loop (src/TokenWidget/Assets/Mascot, made in art/mascot), and every loop starts on the same pose.
/// YourTurn: Claude Code finished and waits for your message. Approval: it waits for you to allow a tool.
public enum MascotMood { Calm, Working, Sweating, Panic, Sleeping, Confused, YourTurn, Approval }

public static class MascotRules
{
    /// The mood for the moment. Most urgent first:
    /// lost: TokenWidget can't tell the usage (sign-in expired, no sign-in, offline with old numbers) → confused;
    /// a limit used up → sleeping until it resets; Claude Code waits for your approval, then for your
    /// message (the label shows the usage anyway, so what only Clawd can tell comes first); the worst
    /// severity (from the levels in Settings) → panic or sweating; Claude Code at work → working; otherwise calm.
    public static MascotMood Mood(bool lost, double highestFill, Severity worst, ClaudeCodeState claude) =>
        lost ? MascotMood.Confused
        : highestFill >= 100 ? MascotMood.Sleeping
        : claude == ClaudeCodeState.NeedsApproval ? MascotMood.Approval
        : claude == ClaudeCodeState.YourTurn ? MascotMood.YourTurn
        : worst == Severity.Critical ? MascotMood.Panic
        : worst == Severity.Warning ? MascotMood.Sweating
        : claude == ClaudeCodeState.Working ? MascotMood.Working
        : MascotMood.Calm;

    /// How long Clawd stands in his start pose between two loops. He always rests there, never
    /// mid-motion: a drop or a Z held in the air looks stuck. So the moods that need to show keep
    /// their rests short, and calm takes a long one (he blinks now and then).
    public static TimeSpan Rest(MascotMood mood) => mood switch
    {
        MascotMood.Panic or MascotMood.Approval => TimeSpan.FromSeconds(0.5),
        MascotMood.Working or MascotMood.Sweating or MascotMood.Sleeping or MascotMood.YourTurn => TimeSpan.FromSeconds(1),
        MascotMood.Confused => TimeSpan.FromSeconds(2),
        _ => TimeSpan.FromSeconds(8),
    };
}

/// One loop of a mood: how many frames, and the frame that shows the mood best, held when
/// Windows' animation effects are off and in previews.
public readonly record struct MascotClip(int Frames, int Still);

/// Plays Clawd's loops without a jump. Every loop starts and ends on frame 0, the pose all moods
/// share: he rests there between loops, and a new mood takes over there. Advance() moves one frame
/// and says how long to wait before the next call.
public sealed class MascotPlayer(Func<MascotMood, MascotClip> clips, int fps)
{
    private readonly TimeSpan _frame = TimeSpan.FromSeconds(1.0 / Math.Max(1, fps));
    private bool _started;

    /// The mood on screen; it lags Target until the running loop is back on frame 0.
    public MascotMood Shown { get; private set; }
    public MascotMood Target { get; private set; }
    public int Frame { get; private set; }
    public bool Playing { get; private set; }

    /// Asks for a mood. The first call plays its loop at once; a change plays right away, from the
    /// shared pose if he stands on it, or once the running loop gets back there.
    public void Set(MascotMood mood)
    {
        if (!_started)
        {
            _started = true;
            Shown = Target = mood;
            Frame = 0;
            Playing = true;
            return;
        }
        if (mood == Target) return;
        Target = mood;
        Playing = true;
        if (Frame == 0) Shown = mood;
    }

    /// With animations off: no loops, the target mood's telling frame.
    public void Freeze()
    {
        Shown = Target;
        Frame = clips(Shown).Still;
        Playing = false;
    }

    /// One step: the next frame while a loop plays, or the start of the next loop after a rest.
    /// Returns the time until the next step.
    public TimeSpan Advance()
    {
        if (!Playing)
        {
            Playing = true;
            return _frame;
        }
        if (Frame == 0) Shown = Target;
        Frame = (Frame + 1) % Math.Max(1, clips(Shown).Frames);
        if (Frame != 0) return _frame;
        Shown = Target;
        var rest = MascotRules.Rest(Shown);
        if (rest <= TimeSpan.Zero) return _frame;
        Playing = false;
        return rest;
    }
}
