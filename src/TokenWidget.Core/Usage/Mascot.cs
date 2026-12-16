namespace TokenWidget.Core.Usage;

/// What Clawd, Claude Code's mascot on the taskbar label, is doing. Each mood has its own 4-second
/// loop (src/TokenWidget/Assets/Mascot, made in art/mascot), and every loop starts on the same pose.
public enum MascotMood { Calm, Working, Sweating, Panic, Sleeping, Confused }

public static class MascotRules
{
    /// The mood for the moment. Most urgent first:
    /// lost: TokenWidget can't tell the usage (sign-in expired, no sign-in, offline with old numbers) → confused;
    /// a limit used up → sleeping until it resets; the worst severity (from the levels in Settings)
    /// → panic or sweating; Claude Code answered in the last few minutes → working; otherwise calm.
    public static MascotMood Mood(bool lost, double highestFill, Severity worst, bool working) =>
        lost ? MascotMood.Confused
        : highestFill >= 100 ? MascotMood.Sleeping
        : worst == Severity.Critical ? MascotMood.Panic
        : worst == Severity.Warning ? MascotMood.Sweating
        : working ? MascotMood.Working
        : MascotMood.Calm;

    /// Claude Code counts as working this long after its last answer.
    public static readonly TimeSpan WorkingFor = TimeSpan.FromMinutes(5);

    /// How long Clawd holds still between two loops: short while there is something going on, long
    /// when calm, so a day of work with Claude Code doesn't keep the corner of the screen moving.
    public static TimeSpan Rest(MascotMood mood) => mood switch
    {
        MascotMood.Panic => TimeSpan.FromSeconds(2),
        MascotMood.Working => TimeSpan.FromSeconds(3),
        MascotMood.Sleeping => TimeSpan.FromSeconds(4),
        MascotMood.Sweating or MascotMood.Confused => TimeSpan.FromSeconds(8),
        _ => TimeSpan.FromSeconds(15),
    };
}

/// One loop of a mood: how many frames, and the frame it rests on between loops.
public readonly record struct MascotClip(int Frames, int Still);

/// Plays Clawd's loops without a jump. A loop runs from the mood's still frame all the way round
/// back to it, then rests. A new mood waits for frame 0, the pose every loop shares, and takes over
/// there. Advance() moves one frame and says how long to wait before the next call.
public sealed class MascotPlayer(Func<MascotMood, MascotClip> clips, int fps)
{
    private readonly TimeSpan _frame = TimeSpan.FromSeconds(1.0 / Math.Max(1, fps));
    private bool _started;

    /// The mood on screen; it lags Target until the running loop reaches frame 0.
    public MascotMood Shown { get; private set; }
    public MascotMood Target { get; private set; }
    public int Frame { get; private set; }
    public bool Playing { get; private set; }

    /// Asks for a mood. The first call shows it at once and plays one loop; a change plays right away.
    public void Set(MascotMood mood)
    {
        if (!_started)
        {
            _started = true;
            Shown = Target = mood;
            Frame = clips(mood).Still;
            Playing = true;
            return;
        }
        if (mood == Target) return;
        Target = mood;
        Playing = true;
        if (Frame == 0) Shown = mood;   // on the shared pose already: switch now
    }

    /// With animations off: no loops, the target mood's still frame.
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
        var clip = clips(Shown);
        Frame = (Frame + 1) % Math.Max(1, clip.Frames);
        if (Frame == 0 && Shown != Target)
        {
            Shown = Target;
            clip = clips(Shown);
        }
        if (Frame == clip.Still && Shown == Target)
        {
            var rest = MascotRules.Rest(Shown);
            if (rest > TimeSpan.Zero)
            {
                Playing = false;
                return rest;
            }
        }
        return _frame;
    }
}
