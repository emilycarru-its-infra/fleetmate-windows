using FleetMate.Core.Config;
using FleetMate.Core.Links;
using FleetMate.Core.Services.Activity;
using Xunit;
using L = FleetMate.Core.Links.FleetMateLink;

namespace FleetMate.Tests;

/// <summary>
/// An edition's own tabs, placeholders among them, and the links each
/// edition reads in its own scheme. FleetMate and TicketsMate read links as
/// they always have.
/// </summary>
public class EditionTabTests
{
    [Theory]
    [InlineData("Development", "development")]
    [InlineData("Data & IR", "data-ir")]
    [InlineData("  Two  Words ", "two-words")]
    [InlineData("A/B", "a-b")]
    public void SlugIsTheTitleInLowerCaseWithHyphens(string title, string slug) =>
        Assert.Equal(slug, EditionTab.SlugFor(title));

    [Fact]
    public void AModuleTabHasTheModulesTitleAndGlyphAndIsNoPlaceholder()
    {
        foreach (var module in AppModules.Tabs)
        {
            var tab = AppTabs.Describe(AppEdition.FleetMate, module.Tag);
            Assert.Equal(module.Title, tab.Title);
            Assert.Equal(module.Glyph, tab.Glyph);
            Assert.False(tab.IsPlaceholder);
        }
        Assert.Equal(EditionTab.Module("Tickets"), AppTabs.Describe(AppEdition.TicketsMate, "Tickets"));
    }

    [Fact]
    public void APlaceholderCarriesItsLines()
    {
        var tab = EditionTab.Placeholder("Example", "Example Tab", "\uE753", "What it will show.", "One.", "Two.");
        Assert.True(tab.IsPlaceholder);
        Assert.Equal("example-tab", tab.Slug);
        Assert.Equal(new[] { "One.", "Two." }, tab.Details);
        Assert.Equal(tab, EditionTab.Placeholder("Example", "Example Tab", "\uE753", "What it will show.", "One.", "Two."));
    }

    [Fact]
    public void FleetMateAndTicketsMateTabsAreUnchanged()
    {
        Assert.Null(AppEdition.FleetMate.TabList);
        Assert.Null(AppEdition.FleetMate.Tabs);
        Assert.Equal(new[] { "Tickets" }, AppEdition.TicketsMate.Tabs);
        Assert.Equal(EditionLinkRoutes.Every, AppEdition.FleetMate.LinkRoutes);
        Assert.Equal(EditionLinkRoutes.TicketOnly, AppEdition.TicketsMate.LinkRoutes);
        Assert.Equal("Projects", AppTabs.ForSlug(AppEdition.FleetMate, "projects")?.Tag);
        Assert.Null(AppTabs.ForSlug(AppEdition.TicketsMate, "projects"));
    }

    [Theory]
    [InlineData("fleetmate://workitem/7")]
    [InlineData("fleetmate://pull/github/octo/app/42")]
    [InlineData("fleetmate://open?url=https%3A%2F%2Fgithub.com%2Focto%2Fapp%2Fissues%2F7")]
    public void FleetMateReadsItsLinksAsBefore(string link)
    {
        Assert.True(L.IsFor(link, AppEdition.FleetMate));
        Assert.Equal(L.Parse(link), L.Parse(link, AppEdition.FleetMate));
    }

    [Fact]
    public void FleetMateHasNoTabLinks()
    {
        var error = Assert.Throws<FleetMateLinkException>(() => L.Parse("fleetmate://development", AppEdition.FleetMate));
        Assert.Equal(FleetMateLinkError.UnknownRoute, error.Kind);
    }

    [Fact]
    public void TicketsMateReadsOnlyItsOwnTicketLinks()
    {
        Assert.True(L.IsFor("ticketsmate://ticket/5", AppEdition.TicketsMate));
        Assert.False(L.IsFor("fleetmate://ticket/5", AppEdition.TicketsMate));
        Assert.Equal(new L.Ticket(5), L.Parse("ticketsmate://ticket/5", AppEdition.TicketsMate));
        Assert.Throws<FleetMateLinkException>(() => L.Parse("ticketsmate://tickets", AppEdition.TicketsMate));
        Assert.Throws<FleetMateLinkException>(() => L.Parse("fleetmate://ticket/5", AppEdition.TicketsMate));
    }

    [Fact]
    public void ATabLinkRoutesToItsTab()
    {
        var tab = new L.Tab("Development", "development");
        Assert.Equal("Development", LinkRoutes.TabFor(tab));
        Assert.Equal("fleetmate://development", tab.ToLink());
    }

    [Fact]
    public void RecentActivityAsksTheEditionForAFeed()
    {
        Assert.True(RecentActivityFeed.HasFeed("Tickets", AppEdition.TicketsMate));
        Assert.False(RecentActivityFeed.HasFeed("Development", AppEdition.TicketsMate));
        Assert.True(RecentActivityFeed.HasFeed("Inventory", AppEdition.FleetMate));
        Assert.True(RecentActivityFeed.HasFeed("Inventory", null));
        Assert.Equal("No activity feed for this tab.", RecentActivityFeed.EmptyText("Development", AppEdition.TicketsMate));
        Assert.Equal("Nothing recent.", RecentActivityFeed.EmptyText("Development", AppEdition.FleetMate));
    }
}
