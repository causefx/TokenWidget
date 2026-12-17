using TokenWidget.Core.Activity;

namespace TokenWidget.Core.Usage;

/// What Clawd, Claude Code's mascot on the taskbar label, is doing. Each mood has its own 4-second
/// loop (src/TokenWidget/Assets/Mascot, made in art/mascot), and every loop starts on the same pose.
/// YourTurn: Claude Code finished and waits for your message. Approval: it waits for you to allow a tool.
/// The Working… and YourTurn… variants act out what Claude Code does while a limit is at the warning
/// (sweat drops) or critical level (a red exclamation mark), so neither hides the other.
public enum MascotMood
{
    Calm, Working, Sweating, Panic, Sleeping, Confused, YourTurn, Approval,
    WorkingSweating, WorkingPanic, YourTurnSweating, YourTurnPanic,
}

public static class MascotRules
{
    /// The mood for the moment. Most urgent first:
    /// lost: TokenWidget can't tell the usage (sign-in expired, no sign-in, offline with old numbers) → confused;
    /// a limit used up → sleeping until it resets; Claude Code waits for your approval (the bell); Claude
    /// Code at work or waiting for your message, in the variant for the worst severity (from the levels in
    /// Settings); otherwise that severity alone → panic or sweating; then calm.
    public static MascotMood Mood(bool lost, double highestFill, Severity worst, ClaudeCodeState claude) =>
        lost ? MascotMood.Confused
        : highestFill >= 100 ? MascotMood.Sleeping
        : claude == ClaudeCodeState.NeedsApproval ? MascotMood.Approval
        : claude == ClaudeCodeState.Working ? Pick(worst, MascotMood.Working, MascotMood.WorkingSweating, MascotMood.WorkingPanic)
        : claude == ClaudeCodeState.YourTurn ? Pick(worst, MascotMood.YourTurn, MascotMood.YourTurnSweating, MascotMood.YourTurnPanic)
        : Pick(worst, MascotMood.Calm, MascotMood.Sweating, MascotMood.Panic);

    private static MascotMood Pick(Severity worst, MascotMood normal, MascotMood warning, MascotMood critical) => worst switch
    {
        Severity.Critical => critical,
        Severity.Warning => warning,
        _ => normal,
    };

    /// How long Clawd stands in his start pose between two loops. He always rests there, never
    /// mid-motion: a drop or a Z held in the air looks stuck. So the moods that need to show keep
    /// their rests short, and calm takes a long one (he blinks now and then).
    public static TimeSpan Rest(MascotMood mood) => mood switch
    {
        MascotMood.Panic or MascotMood.Approval or MascotMood.WorkingPanic or MascotMood.YourTurnPanic => TimeSpan.FromSeconds(0.5),
        MascotMood.Working or MascotMood.Sweating or MascotMood.Sleeping or MascotMood.YourTurn
            or MascotMood.WorkingSweating or MascotMood.YourTurnSweating => TimeSpan.FromSeconds(1),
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
