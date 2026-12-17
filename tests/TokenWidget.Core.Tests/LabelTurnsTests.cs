using TokenWidget.Core.Usage;
using Xunit;

public class LabelTurnsTests
{
    private static readonly TimeSpan Ten = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan Frame = TimeSpan.FromMilliseconds(16);
    private static readonly TurnMember Personal = new(""), Work = new("work");

    private static TimeSpan S(double seconds) => TimeSpan.FromSeconds(seconds);

    [Fact]
    public void One_account_never_turns()
    {
        var turns = new LabelRotation();
        Assert.Equal(new LabelTurn(0, 0, 0), turns.At(TimeSpan.FromMinutes(5), [Personal], Ten, animate: true));
        Assert.Equal(TimeSpan.MaxValue, turns.Wait(TimeSpan.FromMinutes(5), [Personal], Ten, Frame));
    }

    [Fact]
    public void Each_account_holds_then_the_next_slides_in()
    {
        var turns = new LabelRotation();
        TurnMember[] both = [Personal, Work];
        Assert.Equal(new LabelTurn(0, 0, 0), turns.At(TimeSpan.Zero, both, Ten, true));
        Assert.Equal(S(7), turns.Wait(S(3), both, Ten, Frame));
        Assert.Equal(new LabelTurn(0, 0, 0), turns.At(Ten - TimeSpan.FromTicks(1), both, Ten, true));
        Assert.Equal(new LabelTurn(0, 1, 0), turns.At(Ten, both, Ten, true));
        Assert.Equal(Frame, turns.Wait(Ten, both, Ten, Frame));
        var half = turns.At(Ten + LabelTurns.Slide / 2, both, Ten, true);
        Assert.Equal((0, 1), (half.Index, half.Next));
        Assert.Equal(0.5, half.Progress, 6);
        Assert.Equal(new LabelTurn(1, 1, 0), turns.At(Ten + LabelTurns.Slide, both, Ten, true));
        // Work holds its own full interval, then Personal comes back.
        Assert.Equal(new LabelTurn(1, 1, 0), turns.At(Ten * 2, both, Ten, true));
        Assert.Equal(new LabelTurn(1, 0, 0), turns.At(Ten * 2 + LabelTurns.Slide, both, Ten, true));
    }

    [Fact]
    public void Without_animation_a_turn_swaps_at_once()
    {
        var turns = new LabelRotation();
        TurnMember[] both = [Personal, Work];
        turns.At(TimeSpan.Zero, both, Ten, animate: false);
        Assert.Equal(new LabelTurn(1, 1, 0), turns.At(Ten, both, Ten, animate: false));
        Assert.Equal(new LabelTurn(0, 0, 0), turns.At(Ten * 2, both, Ten, animate: false));
    }

    [Fact]
    public void An_account_asking_for_approval_takes_the_label_until_answered()
    {
        var turns = new LabelRotation();
        TurnMember[] calm = [Personal, Work];
        TurnMember[] asking = [Personal with { Asking = true }, Work];
        turns.At(TimeSpan.Zero, calm, Ten, true);
        turns.At(Ten, calm, Ten, true);
        Assert.Equal(new LabelTurn(1, 1, 0), turns.At(Ten + LabelTurns.Slide, calm, Ten, true));
        // Work is on screen with most of its minute left: Personal rings and slides in right away.
        Assert.Equal(new LabelTurn(1, 0, 0), turns.At(S(12), asking, Ten, true));
        Assert.Equal(new LabelTurn(0, 0, 0), turns.At(S(12) + LabelTurns.Slide, asking, Ten, true));
        // It stays as long as it rings, with no timer running.
        Assert.Equal(new LabelTurn(0, 0, 0), turns.At(TimeSpan.FromMinutes(5), asking, Ten, true));
        Assert.Equal(TimeSpan.MaxValue, turns.Wait(TimeSpan.FromMinutes(5), asking, Ten, Frame));
        // Answered: one full interval more, then the turns go on.
        Assert.Equal(new LabelTurn(0, 0, 0), turns.At(TimeSpan.FromMinutes(6), calm, Ten, true));
        Assert.Equal(new LabelTurn(0, 0, 0), turns.At(TimeSpan.FromMinutes(6) + S(9), calm, Ten, true));
        Assert.Equal(new LabelTurn(0, 1, 0), turns.At(TimeSpan.FromMinutes(6) + Ten, calm, Ten, true));
    }

    [Fact]
    public void Two_accounts_asking_take_turns_among_themselves()
    {
        var turns = new LabelRotation();
        TurnMember[] members = [Personal with { Asking = true }, Work, new("client", Asking: true)];
        Assert.Equal(new LabelTurn(0, 0, 0), turns.At(TimeSpan.Zero, members, Ten, false));
        Assert.Equal(new LabelTurn(2, 2, 0), turns.At(Ten, members, Ten, false));
        Assert.Equal(new LabelTurn(0, 0, 0), turns.At(Ten * 2, members, Ten, false));
    }

    [Fact]
    public void A_resting_account_sits_out_while_another_is_busy()
    {
        var turns = new LabelRotation();
        TurnMember[] oneRests = [Personal, Work with { Resting = true }];
        TurnMember[] bothRest = [Personal with { Resting = true }, Work with { Resting = true }];
        Assert.Equal(new LabelTurn(0, 0, 0), turns.At(TimeSpan.Zero, oneRests, Ten, false));
        Assert.Equal(new LabelTurn(0, 0, 0), turns.At(TimeSpan.FromMinutes(3), oneRests, Ten, false));
        Assert.Equal(TimeSpan.MaxValue, turns.Wait(TimeSpan.FromMinutes(3), oneRests, Ten, Frame));
        // Both resting: nothing is more pressing, so they take turns again (after a full interval).
        Assert.Equal(new LabelTurn(0, 0, 0), turns.At(TimeSpan.FromMinutes(4), bothRest, Ten, false));
        Assert.Equal(new LabelTurn(1, 1, 0), turns.At(TimeSpan.FromMinutes(4) + Ten, bothRest, Ten, false));
        // Shown while it rests and another is busy: the busy one takes over at once.
        Assert.Equal(new LabelTurn(0, 0, 0), turns.At(TimeSpan.FromMinutes(4) + S(11), [Personal, Work with { Resting = true }], Ten, false));
    }

    [Fact]
    public void An_account_that_goes_away_hands_over_to_the_first_in_turn()
    {
        var turns = new LabelRotation();
        turns.At(TimeSpan.Zero, [Personal, Work], Ten, false);
        turns.At(Ten, [Personal, Work], Ten, false);
        Assert.Equal(new LabelTurn(0, 0, 0), turns.At(S(11), [Personal, new("client")], Ten, false));
    }

    [Fact]
    public void Resting_needs_an_hour_without_Claude_Code_and_without_a_rise()
    {
        var now = new DateTimeOffset(2026, 12, 17, 12, 0, 0, TimeSpan.Zero);
        Assert.True(LabelTurns.Resting(now, null, null));
        Assert.True(LabelTurns.Resting(now, now.AddHours(-2), now.AddMinutes(-61)));
        Assert.False(LabelTurns.Resting(now, now.AddMinutes(-30), null));
        Assert.False(LabelTurns.Resting(now, now.AddHours(-3), now.AddMinutes(-10)));
    }

    [Fact]
    public void Numbers_rise_only_going_up_not_on_a_reset()
    {
        var t = new DateTimeOffset(2026, 12, 17, 12, 0, 0, TimeSpan.Zero);
        (DateTimeOffset, IReadOnlyList<(string, int)>) At(int minutes, int session, int week) => (t.AddMinutes(minutes), [("session", session), ("weekly", week)]);
        Assert.Null(LabelTurns.LastRose([At(0, 40, 20), At(5, 40, 20)]));
        Assert.Equal(t.AddMinutes(10), LabelTurns.LastRose([At(0, 40, 20), At(5, 40, 20), At(10, 41, 20), At(15, 0, 20)]));
        Assert.Equal(t.AddMinutes(5), LabelTurns.LastRose([At(0, 40, 20), At(5, 40, 21)]));
    }

    [Fact]
    public void The_slide_eases_in_and_out()
    {
        Assert.Equal(0, LabelTurns.Ease(0));
        Assert.Equal(1, LabelTurns.Ease(1));
        Assert.Equal(0.5, LabelTurns.Ease(0.5), 6);
        Assert.True(LabelTurns.Ease(0.1) < 0.1 && LabelTurns.Ease(0.9) > 0.9);
    }
}
