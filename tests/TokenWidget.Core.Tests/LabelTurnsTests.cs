using Xunit;
using TokenWidget.Core.Usage;


public class LabelTurnsTests
{
    private static readonly TimeSpan Ten = TimeSpan.FromSeconds(10);

    [Fact]
    public void OneAccountNeverTurns()
    {
        Assert.Equal((0, 0, 0.0), LabelTurns.At(TimeSpan.FromMinutes(5), Ten, 1, animate: true));
        Assert.Equal(TimeSpan.MaxValue, LabelTurns.Wait(TimeSpan.FromMinutes(5), Ten, 1, true, TimeSpan.FromMilliseconds(16)));
    }

    [Fact]
    public void EachAccountHoldsForTheIntervalThenSlidesToTheNext()
    {
        Assert.Equal((0, 0, 0.0), LabelTurns.At(TimeSpan.Zero, Ten, 2, true));
        Assert.Equal((0, 0, 0.0), LabelTurns.At(Ten - TimeSpan.FromTicks(1), Ten, 2, true));
        var (index, next, progress) = LabelTurns.At(Ten + LabelTurns.Slide / 2, Ten, 2, true);
        Assert.Equal((0, 1), (index, next));
        Assert.Equal(0.5, progress, 3);
        Assert.Equal((1, 1, 0.0), LabelTurns.At(Ten + LabelTurns.Slide, Ten, 2, true));
        // Three accounts go round and come back to the first.
        var period = Ten + LabelTurns.Slide;
        Assert.Equal(2, LabelTurns.At(period * 2, Ten, 3, true).Index);
        Assert.Equal(0, LabelTurns.At(period * 3, Ten, 3, true).Index);
        Assert.Equal((2, 0), LabelTurns.At(period * 2 + Ten + TimeSpan.FromMilliseconds(1), Ten, 3, true) is var (i, n, _) ? (i, n) : default);
    }

    [Fact]
    public void WithAnimationsOffATurnSwapsAtOnce()
    {
        Assert.Equal((1, 1, 0.0), LabelTurns.At(Ten, Ten, 2, animate: false));
        Assert.Equal((0, 0, 0.0), LabelTurns.At(Ten * 2, Ten, 2, animate: false));
        Assert.Equal(Ten, LabelTurns.Wait(Ten, Ten, 2, false, TimeSpan.FromMilliseconds(16)));
    }

    [Fact]
    public void ItWaitsOutTheHoldAndMovesEveryFrameWhileSliding()
    {
        var frame = TimeSpan.FromMilliseconds(16);
        Assert.Equal(TimeSpan.FromSeconds(7), LabelTurns.Wait(TimeSpan.FromSeconds(3), Ten, 2, true, frame));
        Assert.Equal(frame, LabelTurns.Wait(Ten + TimeSpan.FromMilliseconds(100), Ten, 2, true, frame));
    }

    [Fact]
    public void TheSlideEasesAtBothEnds()
    {
        Assert.Equal(0, LabelTurns.Ease(0));
        Assert.Equal(1, LabelTurns.Ease(1));
        Assert.Equal(0.5, LabelTurns.Ease(0.5), 6);
        Assert.True(LabelTurns.Ease(0.1) < 0.1 && LabelTurns.Ease(0.9) > 0.9);
    }
}
