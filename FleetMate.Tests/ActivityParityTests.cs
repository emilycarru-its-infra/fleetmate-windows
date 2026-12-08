using FleetMate.Core.Config;
using FleetMate.Core.Knowledge;
using FleetMate.Core.Links;
using FleetMate.Core.Models.Devices;
using FleetMate.Core.Models.Identity;
using FleetMate.Core.Models.Inventory;
using FleetMate.Core.Models.Projects;
using FleetMate.Core.Models.Tickets;
using FleetMate.Core.Services.Activity;
using FleetMate.Core.Services.Search;
using Xunit;

namespace FleetMate.Tests;

/// <summary>The Recent Activity feed's edition rule and links, the Activity Log's rows and levels, and the search rows both apps share.</summary>
public class ActivityParityTests
{
    private static readonly DateTime Now = new(2026, 10, 4, 12, 0, 0, DateTimeKind.Utc);

    [Fact]
    public void Feed_LeavesOutATabTheEditionLacks()
    {
        var sources = new RecentActivityFeed.Sources
        {
            Tickets = new[] { new TdxTicket { Id = 1, Title = "Printer", ModifiedDate = Now.AddHours(-1) } },
            Devices = new[] { new IntuneDevice { Id = "a", DeviceName = "LAB-01", LastSyncDateTime = Now.AddHours(-1) } },
        };

        Assert.Single(RecentActivityFeed.Build("Tickets", sources, Now, edition: AppEdition.TicketsMate));
        Assert.Empty(RecentActivityFeed.Build("Devices", sources, Now, edition: AppEdition.TicketsMate));
        Assert.Single(RecentActivityFeed.Build("Devices", sources, Now, edition: AppEdition.FleetMate));
    }

    [Fact]
    public void FeedItems_CarryTheLinkThatOpensThem()
    {
        var pr = new UnifiedPullRequest
        {
            Source = PullRequestSource.GitHub, Number = 7, Container = "acme", Repository = "fleet", Title = "Widget",
            RecentComments = new() { new PullRequestComment { AuthorName = "ada", Body = "nit", Date = Now.AddHours(-2) } },
        };
        var queue = new PullRequestQueue();
        queue.Insert(pr);

        var sources = new RecentActivityFeed.Sources
        {
            Tickets = new[] { new TdxTicket { Id = 5150, Title = "Printer", ModifiedDate = Now.AddHours(-1) } },
            Devices = new[] { new IntuneDevice { Id = "dev-1", DeviceName = "LAB-01", LastSyncDateTime = Now.AddHours(-1) } },
            Assets = new[] { new SnipeAsset { Id = 42, Name = "Laptop", UpdatedAt = new SnipeDateTime { DateTime = Now.AddHours(-1).ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss") } } },
            PullRequests = queue,
        };

        Assert.Equal("fleetmate://ticket/5150", RecentActivityFeed.Build("Tickets", sources, Now).Single().Link);
        Assert.Equal("fleetmate://device/dev-1", RecentActivityFeed.Build("Devices", sources, Now).Single().Link);
        Assert.Equal("fleetmate://asset/42", RecentActivityFeed.Build("Inventory", sources, Now).Single().Link);
        Assert.Equal("fleetmate://pull/github/acme/fleet/7", RecentActivityFeed.Build("Development", sources, Now).Single().Link);
        foreach (var tab in new[] { "Tickets", "Devices", "Inventory", "Development" })
            Assert.NotNull(FleetMateLink.TryParse(RecentActivityFeed.Build(tab, sources, Now).Single().Link, out _));
    }

    [Theory]
    [InlineData("Tickets", true)]
    [InlineData("Development", true)]
    [InlineData("Manage", false)]
    [InlineData("Identity", false)]
    public void EmptyText_SaysWhetherTheTabHasAFeed(string tab, bool hasFeed)
    {
        Assert.Equal(hasFeed, RecentActivityFeed.HasFeed(tab));
        Assert.Equal(hasFeed ? "Nothing recent." : "No activity feed for this tab.", RecentActivityFeed.EmptyText(tab));
    }

    [Fact]
    public void ActivityLogRows_ListNewestFirstAndFlagFailures()
    {
        var log = new ActivityLog();
        var ok = log.Begin("Sync devices", "Microsoft Graph", new[] { "SN1" });
        log.Record("Microsoft Graph", "POST", new Uri("https://graph.example.com/v1.0/x"), 204, DateTimeOffset.Now, TimeSpan.FromMilliseconds(12), action: ok);
        log.Finish(ok, null);
        var bad = log.Begin("Erase devices", "Microsoft Graph");
        log.Finish(bad, "HTTP 429");

        var rows = ActivityLogView.Rows(log.Snapshot(), null, needsAttentionOnly: false);
        Assert.Equal(new[] { "Erase devices", "Sync devices" }, rows.Select(r => r.Title));
        Assert.Equal(new[] { true, false }, rows.Select(r => r.NeedsAttention));
        Assert.Equal(1, rows[1].RequestCount);
        Assert.Equal("SN1", rows[1].Serials);

        var attention = ActivityLogView.Rows(log.Snapshot(), null, needsAttentionOnly: true);
        Assert.Equal("Erase devices", Assert.Single(attention).Title);
        Assert.Empty(ActivityLogView.Rows(log.Snapshot(), "sync", needsAttentionOnly: true));
    }

    [Fact]
    public void ActivityLogView_WordsThePlaceholderAndSummary()
    {
        Assert.Equal("No activity yet.", ActivityLogView.Placeholder(0, 0));
        Assert.Equal("No actions match.", ActivityLogView.Placeholder(3, 0));
        Assert.Equal("Select an action to see its requests.", ActivityLogView.Placeholder(3, 2));
        Assert.Equal("", ActivityLogView.Summary(0, 0, 0));
        Assert.Equal("2 of 5 actions, 1 need attention", ActivityLogView.Summary(5, 2, 1));
    }

    [Fact]
    public void MaskedExport_MasksSerialsInTheShownEntries()
    {
        var log = new ActivityLog();
        var action = log.Begin("Sync devices", "Microsoft Graph", new[] { "TESTSERIAL0099" });
        log.Finish(action, null);

        var text = ActivityLogView.MaskedExport(log.Snapshot(), null, false);

        Assert.DoesNotContain("TESTSERIAL0099", text);
        Assert.Contains("Sync devices", text);
    }

    [Fact]
    public void ActivityDemoData_SeedsOnceWithFailuresAndRequests()
    {
        var log = new ActivityLog();
        ActivityDemoData.Seed(log);
        var count = log.Snapshot().Count;
        ActivityDemoData.Seed(log);

        Assert.Equal(count, log.Snapshot().Count);
        Assert.Contains(log.Snapshot(), a => a.NeedsAttention);
        Assert.Contains(log.Snapshot(), a => a.Requests.Count > 1);
        Assert.All(log.Snapshot().SelectMany(a => a.Requests), r => Assert.EndsWith(".example.com", r.Host));
    }

    [Fact]
    public void SearchRows_LeaveOutCategoriesOfTabsTheEditionLacks()
    {
        var groups = GlobalSearch.Search("printer", new SearchSources
        {
            Tickets = new[] { new TdxTicket { Id = 5150, Title = "Printer jam" } },
            Groups = new[] { new EntraGroup { Id = "g1", DisplayName = "Printer Admins" } },
            WorkItems = new[] { new WorkItem { Id = 1234, Fields = new WorkItemFields { Title = "Printer keys" } } },
        });

        Assert.Equal(3, SearchRows.From(groups, null, "printer").Count);
        var tickets = SearchRows.From(groups, null, "printer", AppEdition.TicketsMate);
        Assert.Equal("Tickets", Assert.Single(tickets).Heading);
        Assert.Equal("fleetmate://ticket/5150", tickets[0].Link);
    }

    [Fact]
    public void SearchRows_ListHandbookPagesLastAndOnlyWhereTheEditionHasInventory()
    {
        var index = new HandbookIndex(new[]
        {
            HandbookIndex.Page("printers/setup.md", "---\ntitle: Printer setup\n---\nqueue drivers")!,
        });
        var groups = GlobalSearch.Search("printer", new SearchSources
        {
            Tickets = new[] { new TdxTicket { Id = 5150, Title = "Printer jam" } },
        });

        var rows = SearchRows.From(groups, index, "printer", AppEdition.FleetMate);
        Assert.Equal(new[] { "Tickets", "Handbook" }, rows.Select(r => r.Heading));
        Assert.Equal("Printer setup", rows[1].Page!.Title);
        Assert.StartsWith("Printers", rows[1].Detail);

        Assert.Single(SearchRows.From(groups, index, "printer", AppEdition.TicketsMate));
    }

    [Theory]
    [InlineData(SearchCategory.Users, "Identity")]
    [InlineData(SearchCategory.Groups, "Identity")]
    [InlineData(SearchCategory.WorkItems, "Projects")]
    [InlineData(SearchCategory.Issues, "Projects")]
    [InlineData(SearchCategory.PipelineRuns, "Development")]
    public void EveryCategoryNamesTheTabThatOpensIt(SearchCategory category, string tab) =>
        Assert.Equal(tab, SearchRows.TabFor(category));
}
