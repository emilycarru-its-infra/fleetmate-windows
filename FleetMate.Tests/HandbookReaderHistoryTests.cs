using FleetMate.Core.Knowledge;
using Xunit;

namespace FleetMate.Tests;

public sealed class HandbookReaderHistoryTests
{
    private static HandbookPage Page(string path) =>
        new(path, path, Array.Empty<string>(), "/" + path, Array.Empty<string>(), "", null, null);

    [Fact]
    public void StartsWithNothingToGoBackTo()
    {
        var history = new HandbookReaderHistory();
        history.Start(Page("a"));
        Assert.Equal("a", history.Current?.Path);
        Assert.False(history.CanGoBack);
        Assert.Null(history.Back());
    }

    [Fact]
    public void FollowingLinksBuildsATrailBackThroughIt()
    {
        var history = new HandbookReaderHistory();
        history.Start(Page("a"));
        history.Follow(Page("b"));
        history.Follow(Page("c"));
        Assert.Equal("b", history.Back()?.Path);
        Assert.Equal("a", history.Back()?.Path);
        Assert.False(history.CanGoBack);
        Assert.Equal("a", history.Current?.Path);
    }

    [Fact]
    public void FollowingALinkToTheShowingPageDoesNotStackIt()
    {
        var history = new HandbookReaderHistory();
        history.Start(Page("a"));
        history.Follow(Page("A"));
        Assert.False(history.CanGoBack);
    }

    [Fact]
    public void OpeningAPageFromOutsideStartsANewTrail()
    {
        var history = new HandbookReaderHistory();
        history.Start(Page("a"));
        history.Follow(Page("b"));
        history.Start(Page("c"));
        Assert.False(history.CanGoBack);
        Assert.Equal("c", history.Current?.Path);
    }
}

public sealed class DemoHandbookLinkTests
{
    [Fact]
    public void ADemoPageLinksToAnotherDemoPageAndOutToTheBrowser()
    {
        var index = FleetMate.Core.Inventory.InventoryDemoData.Handbook();
        var page = index.Related(new[] { "widget-api" }).First(p => p.Path.EndsWith("widget-api.md"));

        var inside = HandbookLinks.Classify("/engineering/services/release-checklist/", page, index, null);
        Assert.Equal(HandbookLinkKind.OpenPage, inside.Kind);
        Assert.Equal("Release checklist", inside.Page?.Title);

        var outside = HandbookLinks.Classify("https://example.com/docs", page, index, null);
        Assert.Equal(HandbookLinkKind.OpenInBrowser, outside.Kind);

        Assert.Equal(HandbookLinkKind.Ignore, HandbookLinks.Classify(@"\\server\share", page, index, null).Kind);
    }
}
