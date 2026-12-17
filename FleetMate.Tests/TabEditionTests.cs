using System.Xml.Linq;
using FleetMate.Core.Config;
using FleetMate.Core.Links;
using FleetMate.Core.Models;
using FleetMate.Core.Services.Activity;
using FleetMate.Core.Services.Search;
using Xunit;
using L = FleetMate.Core.Links.FleetMateLink;

namespace FleetMate.Tests;

/// <summary>
/// InfraMate and ArchMate: Development and Projects are real pages, every
/// other tab is a placeholder that search, Recent Activity and links pass by,
/// and each keeps its own scheme, folders and settings.
/// </summary>
public class TabEditionTests
{
    public static TheoryData<string> TabEditions => new() { "InfraMate", "ArchMate" };

    private static AppEdition Edition(string name) => AppEdition.FromMetadata(name);

    [Fact]
    public void InfraMateTabsFollowTheMacApp()
    {
        var e = AppEdition.InfraMate;
        Assert.Equal(new[] { "Development", "Projects", "Inventory", "Identity", "Tenant", "Servers", "Network" }, e.Tabs);
        Assert.Equal(new[] { "Development", "Projects", "Inventory", "Identity", "Tenant", "Servers", "Network" },
            e.TabList!.Select(t => t.Title));
        Assert.Equal(new[] { "development", "projects", "inventory", "identity", "tenant", "servers", "network" },
            e.TabList!.Select(t => t.Slug));
    }

    [Fact]
    public void ArchMateTabsFollowTheMacApp()
    {
        var e = AppEdition.ArchMate;
        Assert.Equal(new[] { "Development", "Projects", "Applications", "Architecture", "DataIR" }, e.Tabs);
        Assert.Equal(new[] { "Development", "Projects", "Applications", "Architecture", "Data & IR" },
            e.TabList!.Select(t => t.Title));
        Assert.Equal(new[] { "development", "projects", "applications", "architecture", "data-ir" },
            e.TabList!.Select(t => t.Slug));
    }

    [Theory]
    [MemberData(nameof(TabEditions))]
    public void OnlyDevelopmentAndProjectsAreWorkingTabs(string name)
    {
        var e = Edition(name);
        foreach (var tab in e.TabList!)
        {
            var working = tab.Tag is "Development" or "Projects";
            Assert.Equal(working, e.HasTab(tab.Tag));
            Assert.Equal(!working, tab.IsPlaceholder);
            Assert.NotEmpty(tab.Glyph);
            if (tab.IsPlaceholder) Assert.NotEmpty(tab.Details);
        }
        Assert.Equal(new[] { "Development", "Projects" }, e.TabsIn(AppTabs.Order.ToArray()));
        Assert.True(e.HasAgentTerminal);
        Assert.False(e.HasSingleTab);
        Assert.False(e.OperatorChoosesTabs);
    }

    [Fact]
    public void InfraMatesInventoryAndIdentityAreNotFleetMatesPages()
    {
        // Same tags as FleetMate's modules, but read only and not connected:
        // placeholders, so neither module's page, search nor feed reaches them.
        Assert.True(AppTabs.Describe(AppEdition.InfraMate, "Inventory").IsPlaceholder);
        Assert.True(AppTabs.Describe(AppEdition.InfraMate, "Identity").IsPlaceholder);
        Assert.False(AppEdition.InfraMate.KeepsModule("Inventory"));
        Assert.False(AppEdition.InfraMate.KeepsModule("Identity"));
        Assert.False(AppTabs.Describe(AppEdition.FleetMate, "Inventory").IsPlaceholder);
    }

    [Theory]
    [MemberData(nameof(TabEditions))]
    public void TheEditionShowsItsOwnTabsWhateverIsHidden(string name)
    {
        var e = Edition(name);
        var hidden = new HashSet<string>(AppTabs.Order.Where(t => t != "Tickets"));
        Assert.Equal(e.Tabs, AppTabs.Visible(e, hidden));
        Assert.Equal("Development", AppTabs.StartTab(e, AppTabs.Visible(e, hidden)));
        Assert.Equal(e.Tabs![^1], AppTabs.ForShortcut(AppTabs.Visible(e, hidden), e.Tabs.Count));
    }

    [Theory]
    [MemberData(nameof(TabEditions))]
    public void TheDefinitionKeepsItsOwnPlaces(string name)
    {
        var e = Edition(name);
        var lower = name.ToLowerInvariant();
        Assert.Equal(lower, e.LinkScheme);
        Assert.Equal("." + lower, e.UserFolderName);
        Assert.Equal($@"SOFTWARE\{name}", e.UserRegistryPath);
        Assert.Equal($@"SOFTWARE\Policies\{name}", e.PolicyRegistryPath);
        Assert.Equal(Path.Combine(e.LocalAppDataDirectory, "Logs"), e.LogDirectory);
        Assert.Equal($"{name}.ico", e.IconFile);
        Assert.Null(e.MachineConfigPath);
        Assert.Null(e.InboxHelperExecutable);
        Assert.False(e.SharesTdxSession);
        Assert.Empty(e.TdxPeers);
        Assert.DoesNotContain(e, AppEdition.FleetMate.TdxPeers);
        Assert.Equal("Development", e.LaunchTab);
        Assert.Equal(EditionLinkRoutes.Tabs, e.LinkRoutes);
        Assert.Equal(new[] { "Development", "Projects" }, e.Modules);
        Assert.Equal(new[] { AuthSystemId.DevOps, AuthSystemId.GitHub }, e.SignInSystems);
        Assert.True(e.ProbesCliAccounts);
        Assert.False(e.TicketsBadgesDefault);
        Assert.Same(e, AppEdition.FromMetadata(name));
        Assert.StartsWith(name + " ", e.WelcomeBody);
        Assert.StartsWith(name + " never stores", e.WelcomeNote);
        Assert.NotEmpty(e.Tagline);
    }

    [Theory]
    [MemberData(nameof(TabEditions))]
    public void SettingsShowWhatDevelopmentProjectsAndTheTerminalNeed(string name)
    {
        var e = Edition(name);
        var shown = SettingsSection.Optional.Where(e.HasSettingsSection).ToArray();
        Assert.Equal(new[] { SettingsSection.Terminal, SettingsSection.Repositories, SettingsSection.DevOps, SettingsSection.Handbook }, shown);
        Assert.Equal(new[] { "Azure DevOps", "Handbook and skills" },
            DesktopSettingsFields.ConnectionsFor(e).Select(f => f.Card).Distinct());
        Assert.Equal(new[] { "Welcome", "Connections", "Development", "Repositories", "Summary" },
            SetupWizardPlan.Steps(e, new HashSet<string>(), includeRepositories: true));
        Assert.Equal(new[] { "Projects", "Handbook and Skills" },
            SetupWizardPlan.ConnectionSections(e.EffectiveHidden(new HashSet<string>())).Select(s => s.Title));
    }

    [Fact]
    public void FleetMateAndTicketsMateKeepEveryConnection()
    {
        Assert.Same(DesktopSettingsFields.Connections, DesktopSettingsFields.ConnectionsFor(AppEdition.FleetMate));
        Assert.Same(DesktopSettingsFields.Connections, DesktopSettingsFields.ConnectionsFor(AppEdition.TicketsMate));
    }

    // MARK: - Links

    [Theory]
    [InlineData("inframate://identity", "Identity")]
    [InlineData("inframate://development", "Development")]
    [InlineData("INFRAMATE://Network/", "Network")]
    [InlineData("inframate:servers", "Servers")]
    [InlineData("\"inframate://tenant\"", "Tenant")]
    public void InfraMateTabLinksOpenTheirTab(string link, string tag)
    {
        Assert.True(L.IsFor(link, AppEdition.InfraMate));
        var parsed = Assert.IsType<L.Tab>(L.Parse(link, AppEdition.InfraMate));
        Assert.Equal(tag, parsed.Tag);
        Assert.Equal(tag, LinkRoutes.TabFor(parsed));
        Assert.Equal(parsed, L.Parse(link));
    }

    [Fact]
    public void ArchMateDataIrLinkOpensItsTab()
    {
        Assert.Equal(new L.Tab("DataIR", "data-ir"), L.Parse("archmate://data-ir", AppEdition.ArchMate));
        Assert.Equal(new L.Tab("Applications", "applications"), L.Parse("archmate://applications"));
    }

    [Theory]
    [MemberData(nameof(TabEditions))]
    public void DevelopmentAndProjectsLinksOpenInEitherScheme(string name)
    {
        var e = Edition(name);
        Assert.Equal(new L.WorkItem(7), L.Parse($"{e.LinkScheme}://workitem/7", e));
        Assert.Equal(new L.PullRequest(new L.GitHub("octo", "app"), 42), L.Parse($"{e.LinkScheme}://pull/github/octo/app/42", e));
        // The app's own links (search results, Recent Activity) are fleetmate: ones.
        Assert.True(L.IsFor("fleetmate://workitem/7", e));
        Assert.Equal(new L.WorkItem(7), L.Parse("fleetmate://workitem/7", e));
        Assert.Equal(new L.Tab("Projects", "projects"), L.Parse(new L.Tab("Projects", "projects").ToLink(), e));
    }

    [Theory]
    [MemberData(nameof(TabEditions))]
    public void LinksForTabsTheEditionLacksAreRefused(string name)
    {
        var e = Edition(name);
        foreach (var link in new[] { "asset/3", "ticket/42", "device/abc", "user/u", "group/g", "reporting/dashboard", "teleport/1", "tickets", "devices" })
        {
            var error = Assert.Throws<FleetMateLinkException>(() => L.Parse($"{e.LinkScheme}://{link}", e));
            Assert.Equal(FleetMateLinkError.UnknownRoute, error.Kind);
            Assert.StartsWith($"{name} can't open", error.Message);
        }
        var malformed = Assert.Throws<FleetMateLinkException>(() => L.Parse($"{e.LinkScheme}://workitem/x", e));
        Assert.Equal($"{e.LinkScheme}://workitem/<id>", malformed.Expected);
    }

    [Fact]
    public void OtherEditionsSchemesAreNotTheirs()
    {
        Assert.False(L.IsFor("archmate://applications", AppEdition.InfraMate));
        Assert.False(L.IsFor("ticketsmate://ticket/1", AppEdition.ArchMate));
        Assert.False(L.IsFor("inframate://identity", AppEdition.FleetMate));
        Assert.False(L.IsFor("inframate://identity", AppEdition.TicketsMate));
        Assert.Throws<FleetMateLinkException>(() => L.Parse("archmate://applications", AppEdition.InfraMate));
    }

    // MARK: - Search and Recent Activity

    [Theory]
    [MemberData(nameof(TabEditions))]
    public void SearchAndActivityLeavePlaceholdersOut(string name)
    {
        var e = Edition(name);
        var groups = new[] { SearchCategory.PullRequests, SearchCategory.WorkItems, SearchCategory.Inventory, SearchCategory.Users, SearchCategory.Tickets }
            .Select(c => new SearchGroup(c, 1, new[] { new SearchHit(c, "Title", null, "", "k") }))
            .ToList();
        var rows = SearchRows.From(groups, null, "title", e);
        Assert.Equal(new[] { SearchCategory.PullRequests, SearchCategory.WorkItems }, rows.Select(r => r.Category!.Value));

        foreach (var tab in e.TabList!.Where(t => t.IsPlaceholder))
        {
            Assert.False(RecentActivityFeed.HasFeed(tab.Tag, e));
            Assert.Equal("No activity feed for this tab.", RecentActivityFeed.EmptyText(tab.Tag, e));
        }
        Assert.True(RecentActivityFeed.HasFeed("Development", e));
        Assert.True(RecentActivityFeed.HasFeed("Projects", e));
    }

    // MARK: - Editions.props

    [Fact]
    public void EditionsPropsListsEveryDefinitionAndEachHasAnIcon()
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root != null && !File.Exists(Path.Combine(root.FullName, "FleetMate.sln"))) root = root.Parent;
        Assert.NotNull(root);
        var props = XDocument.Load(Path.Combine(root!.FullName, "Editions.props"));
        string[] List(string name) => props.Descendants(name).Single().Value.Split(';', StringSplitOptions.RemoveEmptyEntries);

        Assert.Equal(AppEdition.All.Select(e => e.Name), List("KnownEditions"));
        Assert.Equal(new[] { "FleetMate", "TicketsMate" }, List("InstalledEditions"));
        foreach (var e in AppEdition.All)
            Assert.True(File.Exists(Path.Combine(root.FullName, "FleetMate.WinUI", "Assets", e.IconFile)), e.IconFile);
    }
}
