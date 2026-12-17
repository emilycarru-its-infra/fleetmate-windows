using FleetMate.Core.Services.Teams;
using FleetMate.Core.Teams;
using Xunit;

namespace FleetMate.Tests;

/// <summary>The Teams tab's shared wording and decisions, which the WPF and WinUI pages both draw.</summary>
public class TeamsPresentationTests
{
    private static TeamsChannel Channel(string team, string teamName, string id, string name, int threads = 3, string? last = "2026-11-30T10:00:00Z") =>
        new(team, teamName, id, name, "standard", threads, last);

    private static readonly TeamsChannel[] Channels =
    {
        Channel("t-b", "Beta Team", "c-b1", "Planning"),
        Channel("t-a", "Alpha Team", "c-a2", "Zebra"),
        Channel("t-a", "Alpha Team", "c-a1", "apple"),
    };

    private static TeamsSearchHit Hit(string? subject = "Subject", string snippet = "Snippet", int replies = 2, string? webUrl = null) =>
        new("th", "t-a", "Alpha Team", "c-a1", "apple", subject, snippet, "Author", "2026-11-30T10:00:00Z",
            "2026-11-30T12:00:00Z", replies, new[] { "Author" }, 1, webUrl);

    // MARK: - Period and query

    [Theory]
    [InlineData(0, TeamsPeriod.AnyTime)]
    [InlineData(1, TeamsPeriod.Last7Days)]
    [InlineData(2, TeamsPeriod.Last30Days)]
    [InlineData(3, TeamsPeriod.Last90Days)]
    [InlineData(4, TeamsPeriod.LastYear)]
    [InlineData(9, TeamsPeriod.AnyTime)]
    [InlineData(-1, TeamsPeriod.AnyTime)]
    public void PeriodFollowsThePickerIndex(int index, TeamsPeriod expected) =>
        Assert.Equal(expected, TeamsPresentation.PeriodFromIndex(index));

    [Fact]
    public void SinceCountsBackFromToday()
    {
        var today = new DateTime(2026, 12, 3, 15, 30, 0);
        Assert.Null(TeamsPresentation.Since(TeamsPeriod.AnyTime, today));
        Assert.Equal("2026-11-26", TeamsPresentation.Since(TeamsPeriod.Last7Days, today));
        Assert.Equal("2026-11-03", TeamsPresentation.Since(TeamsPeriod.Last30Days, today));
        Assert.Equal("2026-09-04", TeamsPresentation.Since(TeamsPeriod.Last90Days, today));
        Assert.Equal("2025-12-03", TeamsPresentation.Since(TeamsPeriod.LastYear, today));
    }

    [Fact]
    public void QueryTrimsTextAndDropsABlankPerson()
    {
        var scope = new TeamsScope("t-a", "c-a1", "Alpha Team › apple");
        var query = TeamsPresentation.BuildQuery("  printer  ", scope, "   ", TeamsPeriod.Last7Days, new DateTime(2026, 12, 3));
        Assert.Equal("printer", query.Text);
        Assert.Equal("t-a", query.Team);
        Assert.Equal("c-a1", query.Channel);
        Assert.Null(query.Author);
        Assert.Equal("2026-11-26", query.Since);
        Assert.Equal(100, query.Limit);
        Assert.Equal("Pat", TeamsPresentation.BuildQuery("x", TeamsScope.All, " Pat ", TeamsPeriod.AnyTime, DateTime.Today).Author);
    }

    [Fact]
    public void QueryFitsWhatTheServiceAccepts()
    {
        using var service = new TeamsSearchService("https://search.example.org/api", "api://example/.default", tokenSource: () => null);
        var query = TeamsPresentation.BuildQuery("printer", TeamsScope.All, "", TeamsPeriod.Last30Days, new DateTime(2026, 12, 3));
        Assert.Contains("since=2026-11-03", service.BuildSearchUri(query).Query);
    }

    // MARK: - Channel list

    private static IEnumerable<string> Headers(IEnumerable<TeamsChannelNode> nodes) => nodes.Select(n => n.Header);

    private static TeamsChannelNode Section(TeamsChannelTree tree, string name) => tree.Nodes.Single(n => n.Header == name);

    [Fact]
    public void TreeHasTheSectionsInOrderAndTeamsByNameWithTheirChannelsByName()
    {
        var tree = TeamsPresentation.BuildChannelTree(Channels, null, null, TeamsScope.All, false);
        Assert.Equal(new[] { "All Channels", "Following", "Your Library", "Teams" }, Headers(tree.Nodes));
        var teams = Section(tree, "Teams").Children;
        Assert.Equal(new[] { "Alpha Team", "Beta Team" }, Headers(teams));
        Assert.Equal(new[] { "Recent Team Posts", "apple", "Zebra" }, Headers(teams[0].Children));
        Assert.Equal(TeamsScope.All, tree.Initial);
        Assert.Null(teams[0].Scope);
        Assert.Equal(new TeamsScope("t-a", null, "Alpha Team"), teams[0].Children[0].Scope);
        Assert.Equal("Alpha Team › apple", teams[0].Children[1].Scope!.Title);
        Assert.Equal("c-a1", teams[0].Children[1].ChannelId);
    }

    [Fact]
    public void FollowingAndYourLibraryShowTheirCountsAndCollections()
    {
        var library = new TeamsLibrarySummary(new HashSet<string> { "c-a2", "c-b1" }, 3, new[] { "Print studio", "Rooms" });
        var tree = TeamsPresentation.BuildChannelTree(Channels, null, null, TeamsScope.All, true, library);

        var following = Section(tree, "Following");
        Assert.Equal(new[] { "All Followed Posts (2)", "Alpha Team › Zebra", "Beta Team › Planning" }, Headers(following.Children));
        Assert.Equal(TeamsScope.Following, following.Children[0].Scope);
        Assert.All(following.Children.Skip(1), c => { Assert.True(c.IsShortcut); Assert.True(c.IsFollowed); });

        var yours = Section(tree, "Your Library");
        Assert.Equal(new[] { "Saved Threads (3)", "Print studio", "Rooms" }, Headers(yours.Children));
        Assert.Equal(TeamsScope.Saved, yours.Children[0].Scope);
        Assert.Equal(TeamsScope.ForCollection("Rooms"), yours.Children[2].Scope);

        var zebra = Section(tree, "Teams").Children[0].Children.Single(c => c.Header == "Zebra");
        Assert.True(zebra.IsFollowed);
        Assert.False(zebra.IsShortcut);
        Assert.False(Section(tree, "Teams").Children[0].Children.Single(c => c.Header == "apple").IsFollowed);
    }

    [Fact]
    public void AnEmptyLibraryStillShowsItsSectionsWithZeroCounts()
    {
        var tree = TeamsPresentation.BuildChannelTree(Channels, null, null, TeamsScope.All, true);
        Assert.Equal(new[] { "All Followed Posts (0)" }, Headers(Section(tree, "Following").Children));
        Assert.Equal(new[] { "Saved Threads (0)" }, Headers(Section(tree, "Your Library").Children));
    }

    [Fact]
    public void DefaultTeamComesFirstAndOpensSelectedOnlyOnTheFirstLoad()
    {
        var first = TeamsPresentation.BuildChannelTree(Channels, " t-b ", null, TeamsScope.All, false);
        Assert.Equal(new[] { "Beta Team", "Alpha Team" }, Headers(Section(first, "Teams").Children));
        Assert.Equal("Beta Team", first.Initial.Title);
        Assert.Equal("t-b", first.Initial.Team);

        var reload = TeamsPresentation.BuildChannelTree(Channels, "t-b", null, TeamsScope.All, true);
        Assert.Equal(TeamsScope.All, reload.Initial);
    }

    [Fact]
    public void PreloadedChannelsGetASectionOfTheirOwnOnlyWhenThereAreAny()
    {
        Assert.DoesNotContain("Preloaded", Headers(TeamsPresentation.BuildChannelTree(Channels, null, null, TeamsScope.All, true).Nodes));
        var tree = TeamsPresentation.BuildChannelTree(Channels, null, "c-b1, missing,c-a1", TeamsScope.All, true);
        Assert.Equal(new[] { "All Channels", "Following", "Your Library", "Preloaded", "Teams" }, Headers(tree.Nodes));
        var group = Section(tree, "Preloaded");
        Assert.Null(group.Scope);
        Assert.Equal(new[] { "Beta Team › Planning", "Alpha Team › apple" }, Headers(group.Children));
        Assert.All(group.Children, c => Assert.True(c.IsShortcut));
    }

    [Fact]
    public void AChosenScopeStaysSelectedWhenTheListReloads()
    {
        var chosen = new TeamsScope("t-a", "c-a2", "Alpha Team › Zebra");
        Assert.Equal(chosen, TeamsPresentation.BuildChannelTree(Channels, null, null, chosen, true).Initial);
        var team = new TeamsScope("t-b", null, "Beta Team");
        Assert.Equal(team, TeamsPresentation.BuildChannelTree(Channels, null, null, team, true).Initial);
        Assert.Equal(TeamsScope.Following, TeamsPresentation.BuildChannelTree(Channels, null, null, TeamsScope.Following, true).Initial);
        Assert.Equal(TeamsScope.Saved, TeamsPresentation.BuildChannelTree(Channels, null, null, TeamsScope.Saved, true).Initial);
    }

    [Fact]
    public void ACollectionThatNoLongerExistsFallsBackToSavedThreads()
    {
        var library = new TeamsLibrarySummary(new HashSet<string>(), 1, new[] { "Rooms" });
        Assert.Equal(TeamsScope.ForCollection("Rooms"),
            TeamsPresentation.BuildChannelTree(Channels, null, null, TeamsScope.ForCollection("Rooms"), true, library).Initial);
        Assert.Equal(TeamsScope.Saved,
            TeamsPresentation.BuildChannelTree(Channels, null, null, TeamsScope.ForCollection("Gone"), true, library).Initial);
    }

    [Fact]
    public void ChannelNamesLoseControlCharactersAndTooltipsCountThreads()
    {
        var tree = TeamsPresentation.BuildChannelTree(
            new[] { Channel("t-x", "Team\u202E X", "c-x", "Chan\u0007nel") }, null, null, TeamsScope.All, true);
        var team = Section(tree, "Teams").Children[0];
        Assert.Equal("Team X", team.Header);
        Assert.Equal("Channel", team.Children[1].Header);
        Assert.StartsWith("3 indexed threads · latest activity ", team.Children[1].ToolTip);
    }

    [Fact]
    public void RowsFlattenTheTreeIndentedByDepth()
    {
        var library = new TeamsLibrarySummary(new HashSet<string> { "c-a1" }, 0, Array.Empty<string>());
        var tree = TeamsPresentation.BuildChannelTree(Channels, null, "c-a1", TeamsScope.All, true, library);
        var rows = TeamsPresentation.Flatten(tree.Nodes);
        Assert.Equal(new[]
        {
            "All Channels",
            "Following", "All Followed Posts (1)", "Alpha Team › apple",
            "Your Library", "Saved Threads (0)",
            "Preloaded", "Alpha Team › apple",
            "Teams", "Alpha Team", "Recent Team Posts", "apple", "Zebra", "Beta Team", "Recent Team Posts", "Planning",
        }, rows.Select(r => r.Header));
        Assert.Equal(new[] { 0, 0, 1, 1, 0, 1, 0, 1, 0, 1, 2, 2, 2, 1, 2, 2 }, rows.Select(r => r.Level));
        Assert.False(rows[1].IsSelectable);
        Assert.True(rows[1].IsHeading);
        Assert.True(rows[2].IsSelectable);
        Assert.False(rows[2].IsHeading);
        Assert.True(rows[3].InPinned);
        Assert.True(rows[7].InPinned);
        Assert.False(rows[11].InPinned);
    }

    [Fact]
    public void OnlyAChannelCanBeFollowedAndItsMenuSaysWhichWay()
    {
        var library = new TeamsLibrarySummary(new HashSet<string> { "c-a1" }, 0, Array.Empty<string>());
        var rows = TeamsPresentation.Flatten(TeamsPresentation.BuildChannelTree(Channels, null, null, TeamsScope.All, true, library).Nodes);
        var apple = rows.First(r => r.ChannelId == "c-a1" && !r.InPinned);
        var zebra = rows.First(r => r.ChannelId == "c-a2");
        Assert.True(apple.CanFollow);
        Assert.Equal("Unfollow Channel", apple.FollowLabel);
        Assert.Equal("apple, followed", apple.AutomationName);
        Assert.Equal("Follow Channel", zebra.FollowLabel);
        Assert.Equal("Zebra", zebra.AutomationName);
        Assert.All(rows.Where(r => r.ChannelId == null), r => Assert.False(r.CanFollow));
    }

    [Fact]
    public void TheSelectedRowIsTheScopesOwnLineNotItsShortcut()
    {
        var library = new TeamsLibrarySummary(new HashSet<string> { "c-a1" }, 0, Array.Empty<string>());
        var rows = TeamsPresentation.Flatten(TeamsPresentation.BuildChannelTree(Channels, null, "c-a1", TeamsScope.All, true, library).Nodes);
        var scope = new TeamsScope("t-a", "c-a1", "Alpha Team › apple");
        var row = TeamsPresentation.RowFor(rows, scope)!;
        Assert.False(row.InPinned);
        Assert.Equal("apple", row.Header);
        Assert.Equal("All Channels", TeamsPresentation.RowFor(rows, TeamsScope.All)!.Header);
        Assert.Equal("All Followed Posts (1)", TeamsPresentation.RowFor(rows, TeamsScope.Following)!.Header);
        Assert.Equal("Saved Threads (0)", TeamsPresentation.RowFor(rows, TeamsScope.Saved)!.Header);
        Assert.Null(TeamsPresentation.RowFor(rows, new TeamsScope("x", null, "x")));
    }

    [Fact]
    public void ScopeSummaryCountsChannelsAndThreadsInTheScope()
    {
        var all = TeamsPresentation.ScopeSummary(Channels, TeamsScope.All)!;
        Assert.StartsWith("3 indexed channels · 9 threads · latest activity ", all);
        Assert.EndsWith(". Search to find a conversation in this scope.", all);
        Assert.StartsWith("2 indexed channels · 6 threads",
            TeamsPresentation.ScopeSummary(Channels, new TeamsScope("t-a", null, "Alpha Team")));
        Assert.StartsWith("1 indexed channels · 3 threads",
            TeamsPresentation.ScopeSummary(Channels, new TeamsScope("t-a", "c-a2", "x")));
        Assert.Null(TeamsPresentation.ScopeSummary(Channels, new TeamsScope("nobody", null, "x")));
        Assert.Null(TeamsPresentation.ScopeSummary(Array.Empty<TeamsChannel>(), TeamsScope.All));
    }

    [Fact]
    public void ScopeSummaryOmitsActivityWhenNoChannelHasAny() =>
        Assert.Equal("1 indexed channels · 3 threads. Search to find a conversation in this scope.",
            TeamsPresentation.ScopeSummary(new[] { Channel("t", "T", "c", "C", last: null) }, TeamsScope.All));

    // MARK: - Results

    [Fact]
    public void SearchStatusSaysHowManyAndWhenTheIndexWasBuilt()
    {
        string Status(int total, int shown, string? asOf) => TeamsPresentation.SearchStatus(
            new TeamsSearchResponse("q", asOf, total, Enumerable.Range(0, shown).Select(_ => Hit()).ToList()));
        Assert.Equal("No matching threads. Try different words or a wider scope.", Status(0, 0, null));
        Assert.Equal("3 matching threads", Status(3, 3, null));
        Assert.Equal("250 matching threads · showing the first 100", Status(250, 100, null));
        Assert.StartsWith("3 matching threads · index as of 2026-", Status(3, 3, "2026-11-04T12:00:00Z"));
    }

    [Fact]
    public void FailuresKeepTheServersTextButNotItsControlCharacters()
    {
        var ex = new InvalidOperationException("Bad\u001B[31m gateway");
        Assert.Equal("Couldn't load channels. Bad[31m gateway", TeamsPresentation.ChannelsFailed(ex));
        Assert.StartsWith("Search failed. ", TeamsPresentation.SearchFailed(ex));
        Assert.StartsWith("Couldn't load thread. ", TeamsPresentation.ThreadFailed(ex));
    }

    [Fact]
    public void ResultRowTitlesFallBackToTheSnippetAndCleanEveryField()
    {
        var row = new TeamsResultRow(Hit(subject: "  ", snippet: "Line one\nline\u202E two"));
        Assert.Equal("Line one line two", row.Title);
        Assert.Equal("Alpha Team › apple", row.Location);
        Assert.Equal("Line one\nline two", row.Snippet);
        Assert.StartsWith("2 replies · 2026-11-30", new TeamsResultRow(Hit()).Activity);
        Assert.StartsWith("1 reply · ", new TeamsResultRow(Hit(replies: 1)).Activity);
        Assert.StartsWith("0 replies · ", new TeamsResultRow(Hit(replies: 0)).Activity);
        Assert.StartsWith("Subject, Alpha Team › apple, 2 replies", new TeamsResultRow(Hit()).AutomationName);
    }

    // MARK: - Thread

    private static TeamsThread Thread(string? subject, params TeamsMessage[] messages) =>
        new("th", "t-a", "Alpha Team", "c-a1", "apple", subject, null, messages);

    private static TeamsMessage Message(string? author, string text, params string[] attachments) =>
        new("m", null, author, "2026-11-30T10:00:00Z", null, text,
            attachments.Select(a => new TeamsAttachment(a, "https://evil.test/x")).ToList(), null);

    [Fact]
    public void ThreadViewKeepsOrderAndShowsAttachmentNamesOnly()
    {
        var view = TeamsPresentation.Thread(Thread("Printers", Message("Avery", "First", "a.png"), Message(null, "Second")));
        Assert.Equal("Printers", view.Subject);
        Assert.Equal(new[] { "Avery", "Unknown author" }, view.Messages.Select(m => m.Author));
        Assert.Equal(new[] { "a.png" }, view.Messages[0].Attachments);
        Assert.Empty(view.Messages[1].Attachments);
    }

    [Fact]
    public void ThreadTextIsOtherPeoplesPostsSoControlCharactersAreDropped()
    {
        var view = TeamsPresentation.Thread(Thread("Sub\u202Eject", Message("Al\u200Bex\n", "Hi\u001B[2J there\tok", "evil\u202Etxt.exe")));
        Assert.Equal("Subject", view.Subject);
        Assert.Equal("Alex", view.Messages[0].Author);
        Assert.Equal("Hi[2J there\tok", view.Messages[0].Text);
        Assert.Equal("eviltxt.exe", view.Messages[0].Attachments[0]);
    }

    [Fact]
    public void ThreadPlainTextMatchesTheLayoutTheWpfPageShows()
    {
        var text = TeamsPresentation.Thread(Thread("Printers", Message("Avery", "First", "a.png"))).PlainText();
        var nl = Environment.NewLine;
        Assert.Equal($"Printers{nl}{nl}Avery · {TeamsText.LocalTime("2026-11-30T10:00:00Z")}{nl}First{nl}Attachment: a.png{nl}{nl}", text);
        Assert.Equal($"Avery · {TeamsText.LocalTime("2026-11-30T10:00:00Z")}{nl}First{nl}{nl}",
            TeamsPresentation.Thread(Thread(null, Message("Avery", "First"))).PlainText());
    }

    // MARK: - Links

    [Theory]
    [InlineData("https://teams.microsoft.com/l/message/1", null, true)]
    [InlineData("https://contoso.sharepoint.com/a.docx", null, true)]
    [InlineData("https://wiki.example.edu/p", "example.edu", true)]
    [InlineData("https://wiki.example.edu/p", null, false)]
    [InlineData("http://teams.microsoft.com/l/message/1", null, false)]
    [InlineData("file:///C:/Windows/System32/cmd.exe", null, false)]
    [InlineData("javascript:alert(1)", null, false)]
    [InlineData("https://teams.microsoft.com.evil.test/", null, false)]
    [InlineData(null, null, false)]
    public void OnlyAllowedLinksAreOffered(string? url, string? extra, bool allowed) =>
        Assert.Equal(allowed, TeamsPresentation.SafeLink(url, extra) != null);

    // MARK: - Layout

    [Theory]
    [InlineData(1400, false, TeamsPaneMode.ResultsOnly)]
    [InlineData(1400, true, TeamsPaneMode.Split)]
    [InlineData(820, true, TeamsPaneMode.Split)]
    [InlineData(819, true, TeamsPaneMode.ThreadOnly)]
    [InlineData(400, true, TeamsPaneMode.ThreadOnly)]
    public void ThreadSitsBesideResultsOnlyWhenThereIsRoom(double width, bool thread, TeamsPaneMode expected) =>
        Assert.Equal(expected, TeamsPresentation.PaneMode(width, thread));
}
