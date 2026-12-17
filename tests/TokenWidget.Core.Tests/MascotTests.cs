using TokenWidget.Core.Activity;
using TokenWidget.Core.Usage;
using Xunit;

public class MascotTests
{
    [Theory]
    [InlineData(true, 100, Severity.Critical, ClaudeCodeState.NeedsApproval, MascotMood.Confused)]
    [InlineData(false, 100, Severity.Critical, ClaudeCodeState.NeedsApproval, MascotMood.Sleeping)]
    [InlineData(false, 95, Severity.Critical, ClaudeCodeState.NeedsApproval, MascotMood.Approval)]
    [InlineData(false, 95, Severity.Critical, ClaudeCodeState.YourTurn, MascotMood.YourTurnPanic)]
    [InlineData(false, 80, Severity.Warning, ClaudeCodeState.YourTurn, MascotMood.YourTurnSweating)]
    [InlineData(false, 95, Severity.Critical, ClaudeCodeState.Working, MascotMood.WorkingPanic)]
    [InlineData(false, 80, Severity.Warning, ClaudeCodeState.Working, MascotMood.WorkingSweating)]
    [InlineData(false, 95, Severity.Critical, ClaudeCodeState.Idle, MascotMood.Panic)]
    [InlineData(false, 80, Severity.Warning, ClaudeCodeState.Idle, MascotMood.Sweating)]
    [InlineData(false, 30, Severity.Normal, ClaudeCodeState.Working, MascotMood.Working)]
    [InlineData(false, 30, Severity.Normal, ClaudeCodeState.YourTurn, MascotMood.YourTurn)]
    [InlineData(false, 30, Severity.Normal, ClaudeCodeState.Idle, MascotMood.Calm)]
    public void MoodFollowsTheMostUrgentThing(bool lost, double fill, Severity worst, ClaudeCodeState claude, MascotMood expected) =>
        Assert.Equal(expected, MascotRules.Mood(lost, fill, worst, claude));

    // Every clip has 6 frames; panic's telling frame is 2.
    private static MascotPlayer Player() => new(m => new MascotClip(6, m == MascotMood.Panic ? 2 : 0), fps: 10);

    [Fact]
    public void ALoopEndsOnTheSharedPoseAndRestsThere()
    {
        var p = Player();
        p.Set(MascotMood.Sweating);
        var frames = new List<int>();
        TimeSpan wait;
        do { wait = p.Advance(); frames.Add(p.Frame); } while (p.Playing);
        Assert.Equal([1, 2, 3, 4, 5, 0], frames);
        Assert.Equal(MascotRules.Rest(MascotMood.Sweating), wait);
    }

    [Fact]
    public void ANewMoodWaitsForTheSharedPose()
    {
        var p = Player();
        p.Set(MascotMood.Panic);
        p.Advance(); p.Advance();          // frames 1, 2 of panic
        p.Set(MascotMood.Calm);
        Assert.Equal(MascotMood.Panic, p.Shown);
        p.Advance(); p.Advance(); p.Advance();   // 3, 4, 5
        Assert.Equal(MascotMood.Panic, p.Shown);
        p.Advance();                       // 0: the shared pose, calm takes over
        Assert.Equal((MascotMood.Calm, 0), (p.Shown, p.Frame));
    }

    [Fact]
    public void AChangeWhileRestingOnTheSharedPoseSwitchesAtOnce()
    {
        var p = Player();
        p.Set(MascotMood.Calm);
        while (p.Playing || p.Frame != 0) p.Advance();
        p.Set(MascotMood.Panic);
        Assert.Equal(MascotMood.Panic, p.Shown);
        Assert.True(p.Playing);
        p.Advance();
        Assert.Equal((MascotMood.Panic, 1), (p.Shown, p.Frame));
    }

    [Fact]
    public void EveryMoodRestsBetweenLoopsAndCalmTheLongest()
    {
        var rests = Enum.GetValues<MascotMood>().ToDictionary(m => m, MascotRules.Rest);
        Assert.All(rests.Values, r => Assert.True(r > TimeSpan.Zero));
        Assert.Equal(MascotMood.Calm, rests.MaxBy(r => r.Value).Key);
    }

    [Fact]
    public void FrozenShowsTheStillFrame()
    {
        var p = Player();
        p.Set(MascotMood.Calm);
        p.Advance();
        p.Set(MascotMood.Panic);
        p.Freeze();
        Assert.Equal((MascotMood.Panic, 2, false), (p.Shown, p.Frame, p.Playing));
    }
}
