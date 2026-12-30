using TokenWidget.Core.Activity;
using Xunit;

public sealed class SubagentHoverTests
{
    private readonly SubagentHover _hover = new();

    private double? Point(string? on, int ms) => _hover.Point(on, TimeSpan.FromMilliseconds(ms))?.TotalMilliseconds;

    [Fact]
    public void AListOpensOnceThePointerHasStayed()
    {
        Assert.Null(Point(null, 0));
        Assert.Equal(250, Point("web", 10));
        Assert.Equal(150, Point("web", 110));
        Assert.Null(_hover.Open);
        Assert.Null(Point("web", 260));
        Assert.Equal("web", _hover.Open);
        Assert.Null(Point("web", 5000));
    }

    [Fact]
    public void APassOverTheStripOpensNothing()
    {
        foreach (var (card, at) in new[] { ("a", 0), ("b", 90), ("c", 180), ("b", 270), ("a", 360) }) Assert.Equal(250, Point(card, at));
        Assert.Null(Point(null, 400));
        Assert.Null(Point(null, 900));
        Assert.Null(_hover.Open);
        // Coming back later starts over.
        Assert.Equal(250, Point("a", 1000));
    }

    [Fact]
    public void TheWayToTheListMayCrossAnotherCardOrTheScreen()
    {
        Point("a", 0);
        Point("a", 250);
        Assert.Equal(250, Point("b", 300));
        Assert.Equal(250, Point(null, 400));
        Assert.Equal("a", _hover.Open);
        Assert.Null(Point("a", 600));
        Assert.Equal("a", _hover.Open);
        // Staying on the other card shows its list instead, staying off closes it.
        Point("b", 700);
        Assert.Null(Point("b", 950));
        Assert.Equal("b", _hover.Open);
        Point(null, 1000);
        Assert.Null(Point(null, 1250));
        Assert.Null(_hover.Open);
    }

    [Fact]
    public void AfterAClickTheListWaitsUntilThePointerHasLeftTheCard()
    {
        Point("a", 0);
        Point("a", 250);
        _hover.Done("a");
        Assert.Null(_hover.Open);
        Assert.Null(Point("a", 300));
        Assert.Null(Point("a", 9000));
        Assert.Null(_hover.Open);
        // Clicked before its list was there: it does not come up over the window the click opened either.
        Point("b", 9100);
        _hover.Done("b");
        Assert.Null(Point("b", 9500));
        Assert.Null(_hover.Open);
        // Off the card and back.
        Point(null, 9600);
        Assert.Equal(250, Point("b", 9700));
        Assert.Null(Point("b", 9950));
        Assert.Equal("b", _hover.Open);
    }

    [Fact]
    public void ClosingAtOnceAlsoForgetsWhatWasOnItsWay()
    {
        Point("a", 0);
        Point("a", 250);
        Point("b", 300);
        _hover.Close();
        Assert.Null(_hover.Open);
        Assert.Equal(250, Point("b", 540));
    }
}
