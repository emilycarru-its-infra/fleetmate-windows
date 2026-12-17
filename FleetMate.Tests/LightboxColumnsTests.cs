using FleetMate.Core.Models.Projects;
using Xunit;

namespace FleetMate.Tests;

/// <summary>The lightbox's column plan and its Back and Forward history.</summary>
public class LightboxColumnsTests
{
    [Theory]
    [InlineData(0)]
    [InlineData(480)]
    [InlineData(820)]
    public void ANarrowAreaStacks(double width)
    {
        var plan = LightboxColumns.Plan(width);
        Assert.Equal(LightboxArrangement.Stacked, plan.Arrangement);
        Assert.Equal(width, plan.ReadingWidth);
        Assert.Equal(0, plan.SideWidth);
        Assert.Equal(width, plan.ContentWidth);
    }

    [Fact]
    public void ALaptopWidthPutsTheFieldsBesideReadingAndDiscussion()
    {
        var plan = LightboxColumns.Plan(1100);
        Assert.Equal(LightboxArrangement.ReadingAndSide, plan.Arrangement);
        Assert.Equal(300, plan.SideWidth);
        Assert.Equal(1100 - 300 - 1, plan.ReadingWidth);
        Assert.Equal(1100, plan.ContentWidth);
    }

    [Fact]
    public void ALargeDisplayGivesTheDiscussionAColumn()
    {
        var plan = LightboxColumns.Plan(1800);
        Assert.Equal(LightboxArrangement.ReadingDiscussionAndSide, plan.Arrangement);
        Assert.InRange(plan.DiscussionWidth, LightboxColumns.DiscussionMin, LightboxColumns.DiscussionMax);
        Assert.InRange(plan.SideWidth, LightboxColumns.SideMin, LightboxColumns.SideMax);
        Assert.Equal(1800, plan.ContentWidth, 3);
    }

    [Fact]
    public void WithoutADiscussionThreeColumnsNeverHappen()
    {
        Assert.Equal(LightboxArrangement.ReadingAndSide, LightboxColumns.Plan(2400, hasDiscussion: false).Arrangement);
    }

    [Fact]
    public void WidthPastEveryMaximumStaysWithTheReadingColumn()
    {
        var plan = LightboxColumns.Plan(3000);
        Assert.Equal(LightboxColumns.DiscussionMax, plan.DiscussionWidth);
        Assert.Equal(LightboxColumns.SideMax, plan.SideWidth);
        Assert.Equal(3000, plan.ContentWidth, 3);
        Assert.Equal(LightboxColumns.ReadingMax, plan.ReadingTextWidth);
    }

    [Fact]
    public void TheNaturalWidthIsWhatEveryColumnAtItsMaximumNeeds()
    {
        Assert.Equal(960 + 840 + 400 + 2, LightboxColumns.NaturalWidth(hasDiscussion: true));
        Assert.Equal(960 + 1 + 400, LightboxColumns.NaturalWidth(hasDiscussion: false));
    }

    [Fact]
    public void ANonsenseWidthStacksAtZero() => Assert.Equal(0, LightboxColumns.Plan(double.NaN).ReadingWidth);

    [Fact]
    public void FollowingALinkDropsWhatLayAhead()
    {
        var history = new LightboxHistory<string>("a");
        history.Push("b");
        history.Push("c");
        history.Back();
        history.Back();
        Assert.Equal("a", history.Current);
        Assert.True(history.CanGoForward);
        history.Push("d");
        Assert.Equal(new[] { "a", "d" }, history.Entries);
        Assert.False(history.CanGoForward);
    }

    [Fact]
    public void BackAndForwardStopAtTheEnds()
    {
        var history = new LightboxHistory<int>(1);
        history.Back();
        Assert.Equal(1, history.Current);
        Assert.False(history.CanGoBack);
        history.Push(2);
        history.Forward();
        Assert.Equal(2, history.Current);
        Assert.False(history.CanGoForward);
        history.Back();
        Assert.Equal(1, history.Current);
        history.Forward();
        Assert.Equal(2, history.Current);
    }

    [Fact]
    public void ALinkToThePlaceAlreadyShownChangesNothing()
    {
        var history = new LightboxHistory<string>("a");
        history.Push("a");
        Assert.Single(history.Entries);
    }

    [Fact]
    public void ACrumbKeepsWhatLiesAfterIt()
    {
        var history = new LightboxHistory<string>("a");
        history.Push("b");
        history.Push("c");
        history.GoTo(0);
        Assert.Equal(3, history.Entries.Count);
        Assert.True(history.CanGoForward);
        history.GoTo(9);
        Assert.Equal("a", history.Current);
    }
}
