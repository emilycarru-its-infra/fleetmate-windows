using FleetMate.Core.Services.Teams;
using FleetMate.Core.Teams;
using Xunit;

namespace FleetMate.Tests;

/// <summary>The Teams tab's flow against a fake index: nothing here reaches a network.</summary>
public class TeamsViewModelTests
{
    private sealed class FakeIndex : ITeamsIndex
    {
        public bool IsConfigured { get; set; } = true;
        public Func<CancellationToken, Task<TeamsChannelsResponse>> Channels { get; set; } = _ => Task.FromResult(DefaultChannels());
        public Func<TeamsSearchQuery, CancellationToken, Task<TeamsSearchResponse>> Search { get; set; } =
            (q, _) => Task.FromResult(Response(q.Text, Hit("th1", "First thread")));
        public Func<string, string, CancellationToken, Task<TeamsThread>> Thread { get; set; } =
            (id, channel, _) => Task.FromResult(ThreadOf(id, channel));
        public Func<string?, string?, int, CancellationToken, Task<TeamsBrowseResponse>> Browse { get; set; } =
            (_, _, offset, _) => Task.FromResult(Page("v1", offset, 3, 1, Hit("b1", "Browsed")));
        public Func<IReadOnlyCollection<string>, string?, int, CancellationToken, Task<TeamsBrowseResponse>> Feed { get; set; } =
            (_, _, _, _) => Task.FromResult(Page("v1", 0, 1, null, Hit("f1", "Followed")));
        public string AccountKey { get; set; } = new string('a', 64);
        public int ChannelCalls { get; private set; }
        public List<TeamsSearchQuery> Queries { get; } = new();
        public List<(string Id, string Channel)> ThreadCalls { get; } = new();
        public List<(string? Team, string? Channel, string? Author, string? Since, int Limit, int Offset)> BrowseCalls { get; } = new();
        public List<(string[] Channels, string? Query, string? Since, int Offset)> FeedCalls { get; } = new();

        public Task<TeamsChannelsResponse> GetChannelsAsync(CancellationToken ct) { ChannelCalls++; return Channels(ct); }
        public Task<TeamsSearchResponse> SearchAsync(TeamsSearchQuery query, CancellationToken ct) { Queries.Add(query); return Search(query, ct); }
        public Task<TeamsThread> GetThreadAsync(string threadId, string channelId, CancellationToken ct)
        {
            ThreadCalls.Add((threadId, channelId));
            return Thread(threadId, channelId, ct);
        }

        public Task<TeamsBrowseResponse> BrowseAsync(string? team, string? channel, string? author, string? since,
            int limit, int offset, CancellationToken ct)
        {
            BrowseCalls.Add((team, channel, author, since, limit, offset));
            return Browse(team, channel, offset, ct);
        }

        public Task<TeamsBrowseResponse> FollowedFeedAsync(IReadOnlyCollection<string> channels, string? query, string? author,
            string? since, int limit, int offset, CancellationToken ct)
        {
            FeedCalls.Add((channels.ToArray(), query, since, offset));
            return Feed(channels, query, offset, ct);
        }

        public Task<string> AccountKeyAsync(CancellationToken ct) => Task.FromResult(AccountKey);

        public int Forgets { get; private set; }

        public void ForgetAccount() => Forgets++;
    }

    private static TeamsBrowseResponse Page(string version, int offset, int total, int? next, params TeamsSearchHit[] hits) =>
        new("2026-11-30T00:00:00Z", version, total, hits, next);

    private static TeamsChannelsResponse DefaultChannels() => new("2026-11-30T00:00:00Z", new[]
    {
        new TeamsChannel("t-a", "Alpha Team", "c-1", "General", "standard", 4, "2026-11-30T10:00:00Z"),
        new TeamsChannel("t-a", "Alpha Team", "c-2", "Help", "standard", 6, "2026-11-29T10:00:00Z"),
        new TeamsChannel("t-b", "Beta Team", "c-3", "Planning", "standard", 2, null),
    });

    private static TeamsSearchHit Hit(string id, string subject, string? url = "https://teams.microsoft.com/l/message/1") =>
        new(id, "t-a", "Alpha Team", "c-1", "General", subject, "Snippet", "Avery", "2026-11-30T10:00:00Z",
            "2026-11-30T11:00:00Z", 1, new[] { "Avery" }, 1, url);

    private static TeamsSearchResponse Response(string query, params TeamsSearchHit[] hits) => new(query, null, hits.Length, hits);

    private static TeamsThread ThreadOf(string id, string channel) => new(id, "t-a", "Alpha Team", channel, "General", "Subject", null,
        new[] { new TeamsMessage("m1", null, "Avery", "2026-11-30T10:00:00Z", null, "Body", Array.Empty<TeamsAttachment>(), null) });

    private static TeamsViewModel Build(FakeIndex index, string? team = null, string? channels = null, string? hosts = null) =>
        new(index, team, channels, hosts, () => new DateTime(2026, 12, 3));

    // MARK: - Not configured

    [Fact]
    public async Task ATabWithNoBackendSaysSoAndCallsNothing()
    {
        var index = new FakeIndex { IsConfigured = false };
        var vm = Build(index);
        await vm.LoadChannelsAsync();
        vm.Query = "printer";
        await vm.SearchAsync();

        Assert.False(vm.IsConfigured);
        Assert.False(vm.CanSearch);
        Assert.Equal(TeamsPresentation.NotConfigured, vm.StatusText);
        Assert.Equal(0, index.ChannelCalls);
        Assert.Empty(index.Queries);
        Assert.False(vm.HasSearched);
    }

    // MARK: - Channels

    [Fact]
    public async Task LoadingChannelsBuildsTheListAndSummarisesAllChannels()
    {
        var vm = Build(new FakeIndex());
        Assert.Equal(TeamsPresentation.LoadingChannels, vm.StatusText);
        await vm.LoadChannelsAsync();

        Assert.True(vm.ChannelsLoaded);
        Assert.Equal(new[] { "All Channels", "Following", "Your Library", "Teams" }, vm.Tree.Nodes.Select(n => n.Header));
        Assert.Equal(TeamsScope.All, vm.Scope);
        Assert.StartsWith("3 indexed channels · 12 threads", vm.ChannelSummary);
        Assert.Equal(TeamsPresentation.SearchGuidance, vm.StatusText);
        Assert.False(vm.IsBusy);
        Assert.False(vm.CanRetry);
    }

    [Fact]
    public async Task TheDefaultTeamIsSelectedWhenTheListFirstLoadsButNotAfterARefresh()
    {
        var index = new FakeIndex();
        var vm = Build(index, team: "t-b");
        await vm.LoadChannelsAsync();
        Assert.Equal("Beta Team", vm.Scope.Title);
        Assert.StartsWith("1 indexed channels · 2 threads", vm.ChannelSummary);
        Assert.Equal("t-b", Assert.Single(index.BrowseCalls).Team);

        await vm.ChooseScopeAsync(TeamsScope.All);
        await vm.LoadChannelsAsync();
        Assert.Equal(TeamsScope.All, vm.Scope);
    }

    [Fact]
    public async Task AnEmptyIndexSaysThereAreNoChannels()
    {
        var vm = Build(new FakeIndex { Channels = _ => Task.FromResult(new TeamsChannelsResponse(null, Array.Empty<TeamsChannel>())) });
        await vm.LoadChannelsAsync();
        Assert.Equal(TeamsPresentation.NoChannels, vm.ChannelSummary);
    }

    [Fact]
    public async Task AChannelFailureShowsTheErrorAndRetryLoadsAgain()
    {
        var fail = true;
        var index = new FakeIndex
        {
            Channels = _ => fail ? Task.FromException<TeamsChannelsResponse>(new InvalidOperationException("Gateway\u0007 down"))
                                 : Task.FromResult(DefaultChannels()),
        };
        var vm = Build(index);
        await vm.LoadChannelsAsync();
        Assert.Equal("Couldn't load channels. Gateway down", vm.StatusText);
        Assert.True(vm.CanRetry);
        Assert.False(vm.IsBusy);

        fail = false;
        await vm.RetryAsync();
        Assert.Equal(2, index.ChannelCalls);
        Assert.False(vm.CanRetry);
        Assert.Equal(4, vm.Tree.Nodes.Count);
    }

    [Fact]
    public async Task ChoosingAScopeSearchesAgainOnlyOnceASearchIsShowing()
    {
        var index = new FakeIndex();
        var vm = Build(index);
        await vm.LoadChannelsAsync();
        var team = new TeamsScope("t-a", null, "Alpha Team");

        await vm.ChooseScopeAsync(team);
        Assert.Empty(index.Queries);
        Assert.Equal("Alpha Team", vm.Scope.Title);

        vm.Query = "printer";
        await vm.SearchAsync();
        await vm.ChooseScopeAsync(new TeamsScope("t-a", "c-2", "Alpha Team › Help"));
        Assert.Equal(2, index.Queries.Count);
        Assert.Equal("c-2", index.Queries[1].Channel);
        Assert.Equal("t-a", index.Queries[1].Team);
    }

    // MARK: - Search

    [Fact]
    public async Task SearchSendsTheChosenFiltersAndListsTheHits()
    {
        var index = new FakeIndex { Search = (q, _) => Task.FromResult(Response(q.Text, Hit("a", "One"), Hit("b", "Two"))) };
        var vm = Build(index);
        await vm.LoadChannelsAsync();
        await vm.ChooseScopeAsync(new TeamsScope("t-a", null, "Alpha Team"));
        vm.Query = " printer ";
        vm.Person = "Avery";
        vm.Period = TeamsPeriod.Last7Days;
        await vm.SearchAsync();

        var query = Assert.Single(index.Queries);
        Assert.Equal("printer", query.Text);
        Assert.Equal("t-a", query.Team);
        Assert.Equal("Avery", query.Author);
        Assert.Equal("2026-11-26", query.Since);
        Assert.True(vm.HasSearched);
        Assert.Equal(new[] { "One", "Two" }, vm.Results.Select(r => r.Title));
        Assert.Equal("2 matching threads", vm.StatusText);
        Assert.False(vm.IsBusy);
    }

    [Fact]
    public async Task ABlankQueryDoesNotSearch()
    {
        var index = new FakeIndex();
        var vm = Build(index);
        vm.Query = "   ";
        Assert.False(vm.CanSearch);
        await vm.SearchAsync();
        Assert.Empty(index.Queries);
        Assert.False(vm.HasSearched);
    }

    [Fact]
    public async Task ANoHitSearchSaysSo()
    {
        var vm = Build(new FakeIndex { Search = (q, _) => Task.FromResult(Response(q.Text)) });
        vm.Query = "nothing";
        await vm.SearchAsync();
        Assert.Empty(vm.Results);
        Assert.Equal("No matching threads. Try different words or a wider scope.", vm.StatusText);
    }

    [Fact]
    public async Task ASearchFailureOffersRetryWhichSearchesAgain()
    {
        var fail = true;
        var index = new FakeIndex
        {
            Search = (q, _) => fail ? Task.FromException<TeamsSearchResponse>(new TeamsSearchException(TeamsSearchFailure.IndexNotReady, "Not ready"))
                                    : Task.FromResult(Response(q.Text, Hit("a", "One"))),
        };
        var vm = Build(index);
        await vm.LoadChannelsAsync();
        vm.Query = "printer";
        await vm.SearchAsync();
        Assert.Equal("Search failed. Not ready", vm.StatusText);
        Assert.True(vm.CanRetry);

        fail = false;
        await vm.RetryAsync();
        Assert.Equal(2, index.Queries.Count);
        Assert.Equal(1, index.ChannelCalls);
        Assert.Single(vm.Results);
        Assert.False(vm.CanRetry);
    }

    [Fact]
    public async Task ANewerSearchWinsWhateverOrderTheAnswersArriveIn()
    {
        var gates = new Dictionary<string, TaskCompletionSource<TeamsSearchResponse>>
        {
            ["old"] = new(TaskCreationOptions.RunContinuationsAsynchronously),
            ["new"] = new(TaskCreationOptions.RunContinuationsAsynchronously),
        };
        var vm = Build(new FakeIndex { Search = (q, _) => gates[q.Text].Task });

        vm.Query = "old";
        var first = vm.SearchAsync();
        vm.Query = "new";
        var second = vm.SearchAsync();
        gates["new"].SetResult(Response("new", Hit("n", "Newest")));
        await second;
        gates["old"].SetResult(Response("old", Hit("o", "Stale")));
        await first;

        Assert.Equal(new[] { "Newest" }, vm.Results.Select(r => r.Title));
        Assert.False(vm.IsBusy);
    }

    [Fact]
    public async Task StartingASearchClosesTheOpenThread()
    {
        var vm = Build(new FakeIndex());
        vm.Query = "printer";
        await vm.SearchAsync();
        await vm.OpenThreadAsync(vm.Results[0]);
        Assert.True(vm.HasThread);

        await vm.SearchAsync();
        Assert.False(vm.HasThread);
        Assert.Null(vm.Thread);
        Assert.Null(vm.SafeLink);
    }

    [Fact]
    public async Task ResettingReturnsToTheOpeningView()
    {
        var vm = Build(new FakeIndex());
        await vm.LoadChannelsAsync();
        vm.Query = "printer";
        vm.Person = "Avery";
        vm.Period = TeamsPeriod.Last30Days;
        await vm.SearchAsync();
        await vm.OpenThreadAsync(vm.Results[0]);

        vm.ResetSearch();
        Assert.Empty(vm.Results);
        Assert.False(vm.HasSearched);
        Assert.False(vm.HasThread);
        Assert.Equal("", vm.Query);
        Assert.Equal("", vm.Person);
        Assert.Equal(TeamsPeriod.AnyTime, vm.Period);
        Assert.Equal(TeamsPresentation.SearchGuidance, vm.StatusText);
    }

    // MARK: - Thread

    [Fact]
    public async Task OpeningAHitLoadsItsThreadByIdAndChannel()
    {
        var index = new FakeIndex();
        var vm = Build(index);
        vm.Query = "printer";
        await vm.SearchAsync();
        await vm.OpenThreadAsync(vm.Results[0]);

        Assert.Equal(("th1", "c-1"), Assert.Single(index.ThreadCalls));
        Assert.Same(vm.Results[0], vm.SelectedResult);
        Assert.Equal("Subject", vm.Thread!.Subject);
        Assert.Equal("Body", vm.Thread.Messages[0].Text);
        Assert.Equal("", vm.ThreadStatus);
        Assert.Equal("https://teams.microsoft.com/l/message/1", vm.SafeLink!.AbsoluteUri);
    }

    [Fact]
    public async Task AThreadShowsLoadingUntilItArrives()
    {
        var gate = new TaskCompletionSource<TeamsThread>(TaskCreationOptions.RunContinuationsAsynchronously);
        var vm = Build(new FakeIndex { Thread = (_, _, _) => gate.Task });
        vm.Query = "printer";
        await vm.SearchAsync();
        var open = vm.OpenThreadAsync(vm.Results[0]);
        Assert.Equal(TeamsPresentation.LoadingThread, vm.ThreadStatus);
        Assert.True(vm.IsThreadLoading);
        Assert.False(vm.IsThreadFailed);
        Assert.Null(vm.Thread);
        gate.SetResult(ThreadOf("th1", "c-1"));
        await open;
        Assert.NotNull(vm.Thread);
    }

    [Fact]
    public async Task AThreadFailureIsShownInPlaceOfTheThread()
    {
        var vm = Build(new FakeIndex { Thread = (_, _, _) => Task.FromException<TeamsThread>(new InvalidOperationException("Gone")) });
        vm.Query = "printer";
        await vm.SearchAsync();
        await vm.OpenThreadAsync(vm.Results[0]);
        Assert.Equal("Couldn't load thread. Gone", vm.ThreadStatus);
        Assert.True(vm.IsThreadFailed);
        Assert.False(vm.IsThreadLoading);
        Assert.Null(vm.Thread);
        Assert.True(vm.HasThread);
    }

    [Fact]
    public async Task AnOlderThreadNeverReplacesTheOneChosenAfterIt()
    {
        var gates = new Dictionary<string, TaskCompletionSource<TeamsThread>>
        {
            ["a"] = new(TaskCreationOptions.RunContinuationsAsynchronously),
            ["b"] = new(TaskCreationOptions.RunContinuationsAsynchronously),
        };
        var vm = Build(new FakeIndex
        {
            Search = (q, _) => Task.FromResult(Response(q.Text, Hit("a", "One"), Hit("b", "Two"))),
            Thread = (id, _, _) => gates[id].Task,
        });
        vm.Query = "x";
        await vm.SearchAsync();
        var first = vm.OpenThreadAsync(vm.Results[0]);
        var second = vm.OpenThreadAsync(vm.Results[1]);
        gates["b"].SetResult(ThreadOf("b", "c-1") with { Subject = "Two thread" });
        await second;
        gates["a"].SetResult(ThreadOf("a", "c-1") with { Subject = "One thread" });
        await first;

        Assert.Equal("Two thread", vm.Thread!.Subject);
        Assert.Same(vm.Results[1], vm.SelectedResult);
    }

    [Theory]
    [InlineData("https://teams.microsoft.com/l/message/1", true)]
    [InlineData("https://evil.test/", false)]
    [InlineData("file:///C:/Windows/System32/cmd.exe", false)]
    [InlineData("javascript:alert(1)", false)]
    [InlineData(null, false)]
    public async Task OnlyAnAllowedLinkIsOfferedToOpen(string? url, bool offered)
    {
        var vm = Build(new FakeIndex { Search = (q, _) => Task.FromResult(Response(q.Text, Hit("a", "One", url))) });
        vm.Query = "x";
        await vm.SearchAsync();
        await vm.OpenThreadAsync(vm.Results[0]);
        Assert.Equal(offered, vm.SafeLink != null);
    }

    [Fact]
    public async Task ConfiguredExtraHostsWidenTheLinksOffered()
    {
        var index = new FakeIndex { Search = (q, _) => Task.FromResult(Response(q.Text, Hit("a", "One", "https://wiki.example.edu/p"))) };
        var plain = Build(index);
        var widened = Build(index, hosts: "example.edu");
        foreach (var vm in new[] { plain, widened })
        {
            vm.Query = "x";
            await vm.SearchAsync();
            await vm.OpenThreadAsync(vm.Results[0]);
        }
        Assert.Null(plain.SafeLink);
        Assert.NotNull(widened.SafeLink);
    }

    [Fact]
    public async Task ClosingTheThreadKeepsTheResults()
    {
        var vm = Build(new FakeIndex());
        vm.Query = "x";
        await vm.SearchAsync();
        await vm.OpenThreadAsync(vm.Results[0]);
        vm.CloseThread();
        Assert.False(vm.HasThread);
        Assert.Null(vm.Thread);
        Assert.Single(vm.Results);
        await vm.OpenThreadAsync(null);
        Assert.False(vm.HasThread);
    }

    // MARK: - Demo index

    [Fact]
    public async Task DemoIndexAnswersFromMemoryAndEveryLinkPassesThePolicy()
    {
        var demo = new TeamsDemoIndex();
        var channels = await demo.GetChannelsAsync(CancellationToken.None);
        Assert.True(demo.IsConfigured);
        Assert.True(channels.Channels.Count >= 5);
        Assert.All(channels.Channels, c => Assert.True(c.Threads > 0));

        var all = await demo.SearchAsync(new TeamsSearchQuery("a"), CancellationToken.None);
        Assert.NotEmpty(all.Results);
        foreach (var hit in all.Results)
        {
            Assert.NotNull(TeamsPresentation.SafeLink(hit.WebUrl, null));
            var thread = await demo.GetThreadAsync(hit.ThreadId, hit.ChannelId, CancellationToken.None);
            Assert.Equal(hit.ReplyCount + 1, thread.Messages.Count);
        }
    }

    [Fact]
    public async Task DemoSearchHonoursTextScopePersonAndPeriod()
    {
        var demo = new TeamsDemoIndex();
        var printer = await demo.SearchAsync(new TeamsSearchQuery("printer"), CancellationToken.None);
        Assert.Contains(printer.Results, h => h.Subject!.Contains("Printer"));
        Assert.Empty((await demo.SearchAsync(new TeamsSearchQuery("zzzz-no-such-word"), CancellationToken.None)).Results);

        var help = (await demo.GetChannelsAsync(CancellationToken.None)).Channels.First(c => c.ChannelName == "Help Desk");
        var scoped = await demo.SearchAsync(new TeamsSearchQuery("a", Channel: help.ChannelId), CancellationToken.None);
        Assert.All(scoped.Results, h => Assert.Equal(help.ChannelId, h.ChannelId));

        var byPerson = await demo.SearchAsync(new TeamsSearchQuery("a", Author: "Casey"), CancellationToken.None);
        Assert.All(byPerson.Results, h => Assert.Contains("Casey Ortiz", h.Participants));

        var recent = await demo.SearchAsync(new TeamsSearchQuery("a", Since: "2099-01-01"), CancellationToken.None);
        Assert.Empty(recent.Results);
        await Assert.ThrowsAsync<TeamsSearchException>(() => demo.GetThreadAsync("nope", "ch-help", CancellationToken.None));
    }

    [Fact]
    public async Task DemoConversationsAreDatedFromNowSoAPeriodAlwaysFindsSome()
    {
        var demo = new TeamsDemoIndex(new DateTimeOffset(2026, 12, 3, 12, 0, 0, TimeSpan.Zero));
        var week = await demo.SearchAsync(new TeamsSearchQuery("a", Since: "2026-11-26"), CancellationToken.None);
        var month = await demo.SearchAsync(new TeamsSearchQuery("a", Since: "2026-11-03"), CancellationToken.None);
        Assert.NotEmpty(week.Results);
        Assert.True(month.Results.Count > week.Results.Count);
        Assert.DoesNotContain(week.Results, h => h.Subject!.Contains("Camera"));
        Assert.Equal(week.Results.OrderByDescending(h => h.LastActivityAt).Select(h => h.ThreadId), week.Results.Select(h => h.ThreadId));
    }

    [Fact]
    public async Task DemoRunsTheWholeTabFlow()
    {
        var vm = new TeamsViewModel(new TeamsDemoIndex(), today: () => new DateTime(2026, 12, 3));
        await vm.LoadChannelsAsync();
        Assert.True(vm.Tree.Nodes.Count > 2);
        vm.Query = "printer";
        await vm.SearchAsync();
        Assert.NotEmpty(vm.Results);
        await vm.OpenThreadAsync(vm.Results[0]);
        Assert.NotNull(vm.Thread);
        Assert.NotNull(vm.SafeLink);
    }

    // MARK: - Browsing

    private static TeamsViewModel BuildWithLibrary(FakeIndex index, ITeamsLibraryStore? store = null, string? team = null, string? pinned = null)
    {
        store ??= new InMemoryTeamsLibraryStore();
        return new TeamsViewModel(index, team, pinned, null, () => new DateTime(2026, 12, 3), _ => store,
            () => new DateTimeOffset(2026, 12, 3, 9, 0, 0, TimeSpan.Zero));
    }

    [Fact]
    public async Task ChoosingATeamOrChannelListsItsRecentThreadsAtOnce()
    {
        var index = new FakeIndex();
        var vm = Build(index);
        await vm.LoadChannelsAsync();
        Assert.Empty(index.BrowseCalls);
        Assert.False(vm.HasSearched);
        Assert.True(vm.ShowGuidance);

        vm.Person = "Avery";
        vm.Period = TeamsPeriod.Last7Days;
        await vm.ChooseScopeAsync(new TeamsScope("t-a", "c-2", "Alpha Team › Help"));

        var call = Assert.Single(index.BrowseCalls);
        Assert.Equal(("t-a", "c-2", "Avery", "2026-11-26", TeamsViewModel.PageSize, 0), call);
        Assert.Equal(new[] { "Browsed" }, vm.Results.Select(r => r.Title));
        Assert.True(vm.HasSearched);
        Assert.True(vm.ShowResults);
        Assert.True(vm.HasMore);
        Assert.StartsWith("3 threads · showing 1 · index as of 2026-", vm.StatusText);
        Assert.Empty(index.Queries);
    }

    [Fact]
    public async Task ChoosingAScopeWithSearchTextSearchesItInstead()
    {
        var index = new FakeIndex();
        var vm = Build(index);
        await vm.LoadChannelsAsync();
        vm.Query = "printer";
        await vm.ChooseScopeAsync(new TeamsScope("t-a", null, "Alpha Team"));
        Assert.Empty(index.BrowseCalls);
        Assert.Equal("t-a", Assert.Single(index.Queries).Team);
    }

    [Fact]
    public async Task ChoosingAllChannelsAfterBrowsingReturnsToTheOpeningView()
    {
        var vm = Build(new FakeIndex());
        await vm.LoadChannelsAsync();
        await vm.ChooseScopeAsync(new TeamsScope("t-a", null, "Alpha Team"));
        Assert.NotEmpty(vm.Results);
        await vm.ChooseScopeAsync(TeamsScope.All);
        Assert.Empty(vm.Results);
        Assert.False(vm.HasSearched);
        Assert.Equal(TeamsPresentation.SearchGuidance, vm.StatusText);
    }

    [Fact]
    public async Task LoadMoreAppendsTheNextPageWithoutRepeatingAThread()
    {
        var index = new FakeIndex
        {
            Browse = (_, _, offset, _) => Task.FromResult(offset == 0
                ? Page("v1", 0, 3, 2, Hit("a", "One"), Hit("b", "Two"))
                : Page("v1", 2, 3, null, Hit("b", "Two"), Hit("c", "Three"))),
        };
        var vm = Build(index);
        await vm.LoadChannelsAsync();
        await vm.ChooseScopeAsync(new TeamsScope("t-a", null, "Alpha Team"));
        Assert.True(vm.HasMore);

        await vm.LoadMoreAsync();
        Assert.Equal(new[] { "One", "Two", "Three" }, vm.Results.Select(r => r.Title));
        Assert.False(vm.HasMore);
        Assert.Equal(new[] { 0, 2 }, index.BrowseCalls.Select(c => c.Offset));
        Assert.Equal("3 threads", vm.StatusText[..9]);
    }

    [Fact]
    public async Task ARebuiltIndexRestartsTheListInsteadOfMixingVersions()
    {
        var version = "v1";
        var index = new FakeIndex
        {
            Browse = (_, _, offset, _) => Task.FromResult(offset == 0
                ? Page(version, 0, 3, 1, Hit("a", "One"))
                : Page("v2", 1, 3, null, Hit("z", "Other"))),
        };
        var vm = Build(index);
        await vm.LoadChannelsAsync();
        await vm.ChooseScopeAsync(new TeamsScope("t-a", null, "Alpha Team"));
        version = "v2";
        await vm.LoadMoreAsync();

        Assert.Equal(new[] { 0, 1, 0 }, index.BrowseCalls.Select(c => c.Offset));
        Assert.Equal(new[] { "One" }, vm.Results.Select(r => r.Title));
        Assert.Equal(TeamsPresentation.IndexRefreshed, vm.Notice);
        Assert.True(vm.HasNotice);
    }

    [Fact]
    public async Task ABrowseFailureOffersRetryAndAMissingEndpointSaysSo()
    {
        var failure = new TeamsSearchException(TeamsSearchFailure.Http, "Boom", 500);
        var index = new FakeIndex { Browse = (_, _, _, _) => Task.FromException<TeamsBrowseResponse>(failure) };
        var vm = Build(index);
        await vm.LoadChannelsAsync();
        await vm.ChooseScopeAsync(new TeamsScope("t-a", null, "Alpha Team"));
        Assert.Equal("Search failed. Boom", vm.StatusText);
        Assert.True(vm.CanRetry);

        index.Browse = (_, _, _, _) => Task.FromResult(Page("v1", 0, 1, null, Hit("a", "One")));
        await vm.RetryAsync();
        Assert.Equal(2, index.BrowseCalls.Count);
        Assert.Single(vm.Results);

        index.Browse = (_, _, _, _) => Task.FromException<TeamsBrowseResponse>(TeamsSearchException.ForStatus(404, ""));
        await vm.ChooseScopeAsync(new TeamsScope("t-a", "c-1", "Alpha Team › General"));
        Assert.Equal(TeamsPresentation.BrowsingUnavailable, vm.StatusText);
    }

    [Fact]
    public async Task AnAccessRefusalClearsWhatWasListedAndTheOpenThread()
    {
        var index = new FakeIndex();
        var vm = Build(index);
        await vm.LoadChannelsAsync();
        await vm.ChooseScopeAsync(new TeamsScope("t-a", null, "Alpha Team"));
        await vm.OpenThreadAsync(vm.Results[0]);
        index.Browse = (_, _, _, _) => Task.FromException<TeamsBrowseResponse>(TeamsSearchException.ForStatus(403, "{}"));
        await vm.BrowseAsync(loadMore: true);
        Assert.Empty(vm.Results);
        Assert.False(vm.HasThread);
        Assert.False(vm.HasMore);
    }

    // MARK: - Following

    [Fact]
    public async Task FollowingAChannelSavesItAndShowsItUnderFollowing()
    {
        var store = new InMemoryTeamsLibraryStore();
        var vm = BuildWithLibrary(new FakeIndex(), store);
        await vm.LoadChannelsAsync();
        Assert.True(vm.CanSave);

        Assert.Null(await vm.ToggleFollowAsync("c-2"));
        Assert.Equal(new[] { "c-2" }, store.LoadFollowing());
        Assert.True(vm.IsFollowed("c-2"));
        var following = vm.Tree.Nodes.Single(n => n.Header == "Following");
        Assert.Equal(new[] { "All Followed Posts (1)", "Alpha Team › Help" }, following.Children.Select(c => c.Header));

        Assert.Null(await vm.ToggleFollowAsync("c-2"));
        Assert.Empty(store.LoadFollowing());
        Assert.Single(vm.Tree.Nodes.Single(n => n.Header == "Following").Children);
    }

    [Fact]
    public async Task TheCurrentChannelKnowsWhetherItIsFollowed()
    {
        var vm = BuildWithLibrary(new FakeIndex(), new InMemoryTeamsLibraryStore(following: new[] { "c-1" }));
        await vm.LoadChannelsAsync();
        Assert.Null(vm.CurrentChannel);
        Assert.False(vm.HasCurrentChannel);
        await vm.ChooseScopeAsync(new TeamsScope("t-a", "c-1", "Alpha Team › General"));
        Assert.Equal("c-1", vm.CurrentChannel!.ChannelId);
        Assert.True(vm.HasCurrentChannel);
        Assert.True(vm.IsCurrentChannelFollowed);
        await vm.ToggleFollowAsync("c-1");
        Assert.False(vm.IsCurrentChannelFollowed);

        var changed = new List<string?>();
        vm.PropertyChanged += (_, e) => changed.Add(e.PropertyName);
        await vm.ChooseScopeAsync(TeamsScope.Following);
        Assert.False(vm.HasCurrentChannel);
        Assert.Contains(nameof(vm.HasCurrentChannel), changed);
    }

    [Fact]
    public async Task TheFollowedFeedListsTheFollowedChannelsTogetherWithTheTextAndFilters()
    {
        var index = new FakeIndex();
        var vm = BuildWithLibrary(index, new InMemoryTeamsLibraryStore(following: new[] { "c-3", "c-1" }));
        await vm.LoadChannelsAsync();
        vm.Person = "Avery";
        await vm.ChooseScopeAsync(TeamsScope.Following);

        var call = Assert.Single(index.FeedCalls);
        Assert.Equal(new[] { "c-1", "c-3" }, call.Channels);
        Assert.Equal("", call.Query);
        Assert.Equal(new[] { "Followed" }, vm.Results.Select(r => r.Title));
        Assert.True(vm.IsFollowingView);
        Assert.True(vm.CanSearch);
        Assert.Contains("newest activity first · 2 followed channels", vm.StatusText);

        vm.Query = "printer";
        await vm.SearchAsync();
        Assert.Equal("printer", index.FeedCalls[1].Query);
        Assert.Empty(index.Queries);
    }

    [Fact]
    public async Task FollowingNothingExplainsHowToFollowAndCallsNothing()
    {
        var index = new FakeIndex();
        var vm = BuildWithLibrary(index);
        await vm.LoadChannelsAsync();
        await vm.ChooseScopeAsync(TeamsScope.Following);
        Assert.Empty(index.FeedCalls);
        Assert.Equal(TeamsPresentation.FollowGuidance, vm.StatusText);
        Assert.True(vm.ShowResults);
        Assert.Empty(vm.Results);
    }

    [Fact]
    public async Task UnfollowingWhileReadingTheFeedRefreshesIt()
    {
        var index = new FakeIndex();
        var vm = BuildWithLibrary(index, new InMemoryTeamsLibraryStore(following: new[] { "c-1", "c-2" }));
        await vm.LoadChannelsAsync();
        await vm.ChooseScopeAsync(TeamsScope.Following);
        await vm.ToggleFollowAsync("c-2");
        Assert.Equal(2, index.FeedCalls.Count);
        Assert.Equal(new[] { "c-1" }, index.FeedCalls[1].Channels);
    }

    [Fact]
    public async Task FollowingNeedsALibraryThatCouldBeRead()
    {
        var vm = Build(new FakeIndex());
        await vm.LoadChannelsAsync();
        Assert.False(vm.CanSave);
        Assert.NotNull(await vm.ToggleFollowAsync("c-1"));
        Assert.NotNull(await vm.SaveBookmarkAsync(Hit("a", "One"), "Name", ""));
    }

    [Fact]
    public async Task ALibraryThatCannotBeReadSaysWhyAndStaysReadOnlyUntilRetried()
    {
        var calls = 0;
        var vm = new TeamsViewModel(new FakeIndex(), openLibrary: _ =>
        {
            if (calls++ == 0) throw new TeamsLibraryException("Saved threads could not be read. The existing file has been preserved.");
            return new InMemoryTeamsLibraryStore();
        });
        await vm.LoadChannelsAsync();
        Assert.False(vm.CanSave);
        Assert.True(vm.HasLibraryProblem);
        Assert.StartsWith("Saved threads could not be read", vm.LibraryStatus);
        Assert.NotEmpty(vm.Tree.Nodes);

        await vm.RetryLibraryAsync();
        Assert.True(vm.CanSave);
        Assert.False(vm.HasLibraryProblem);
    }

    [Fact]
    public async Task AFailedAccountLookupLeavesTheTabWorkingWithoutALibrary()
    {
        var index = new FakeIndex();
        var vm = new TeamsViewModel(index, openLibrary: _ => throw new InvalidOperationException("must not open"));
        index.AccountKey = "";
        vm.Query = "x";
        await vm.LoadChannelsAsync();
        Assert.False(vm.CanSave);
        await vm.SearchAsync();
        Assert.NotEmpty(vm.Results);
    }

    // MARK: - Saved threads

    [Fact]
    public async Task SavingAThreadKeepsANameAndCollectionAndListsItInTheLibrary()
    {
        var store = new InMemoryTeamsLibraryStore();
        var vm = BuildWithLibrary(new FakeIndex(), store);
        await vm.LoadChannelsAsync();
        var hit = Hit("a", "Printer queue");

        Assert.Null(await vm.SaveBookmarkAsync(hit, "  Print\nqueue fix ", " Studio "));

        var saved = Assert.Single(store.Load());
        Assert.Equal("Print queue fix", saved.Title);
        Assert.Equal("Studio", saved.Collection);
        Assert.Equal(new DateTimeOffset(2026, 12, 3, 9, 0, 0, TimeSpan.Zero), saved.SavedAt);
        Assert.Equal(("c-1", "a"), (saved.ChannelId, saved.ThreadId));
        Assert.Equal(new[] { "Saved Threads (1)", "Studio" }, vm.Tree.Nodes.Single(n => n.Header == "Your Library").Children.Select(c => c.Header));
        Assert.Equal(new[] { "Studio" }, vm.Collections);
        Assert.Same(saved, vm.BookmarkFor(hit));
    }

    [Fact]
    public async Task SavingAgainChangesTheNameAndCollectionInsteadOfAddingACopy()
    {
        var store = new InMemoryTeamsLibraryStore();
        var vm = BuildWithLibrary(new FakeIndex(), store);
        await vm.LoadChannelsAsync();
        var hit = Hit("a", "One");
        await vm.SaveBookmarkAsync(hit, "First", "A");
        await vm.SaveBookmarkAsync(hit, "Second", "B");
        var saved = Assert.Single(store.Load());
        Assert.Equal(("Second", "B"), (saved.Title, saved.Collection));
        Assert.Equal(new[] { "B" }, vm.Collections);
    }

    [Fact]
    public async Task ANameIsRequiredAndTooLongOnesAreClipped()
    {
        var store = new InMemoryTeamsLibraryStore();
        var vm = BuildWithLibrary(new FakeIndex(), store);
        await vm.LoadChannelsAsync();
        Assert.Equal("Give the thread a name.", await vm.SaveBookmarkAsync(Hit("a", "One"), "  \n ", ""));
        Assert.Empty(store.Load());
        Assert.Null(await vm.SaveBookmarkAsync(Hit("a", "One"), new string('n', 300), new string('c', 100)));
        Assert.Equal(TeamsBookmark.MaxTitle, store.Load()[0].Title.Length);
        Assert.Equal(TeamsBookmark.MaxCollection, store.Load()[0].Collection.Length);
    }

    [Fact]
    public async Task ASaveThatCannotBeWrittenReportsWhyAndKeepsTheOldLibrary()
    {
        var vm = BuildWithLibrary(new FakeIndex(), new ThrowingStore());
        await vm.LoadChannelsAsync();
        Assert.Equal("Saved threads could not be written. disk full", await vm.SaveBookmarkAsync(Hit("a", "One"), "Name", ""));
        Assert.Null(vm.BookmarkFor(Hit("a", "One")));
        Assert.Equal("Saved Threads (0)", vm.Tree.Nodes.Single(n => n.Header == "Your Library").Children[0].Header);
    }

    private sealed class ThrowingStore : ITeamsLibraryStore
    {
        public IReadOnlyList<TeamsBookmark> Load() => Array.Empty<TeamsBookmark>();
        public IReadOnlyList<string> LoadFollowing() => Array.Empty<string>();
        public void Save(IReadOnlyList<TeamsBookmark> bookmarks) => throw new TeamsLibraryException("Saved threads could not be written. disk full");
        public void SaveFollowing(IReadOnlyList<string> channelIds) => throw new TeamsLibraryException("Saved threads could not be written. disk full");
    }

    [Fact]
    public async Task RemovingASavedThreadTakesItOutAndAnEmptyCollectionFallsBackToSavedThreads()
    {
        var store = new InMemoryTeamsLibraryStore();
        var vm = BuildWithLibrary(new FakeIndex(), store);
        await vm.LoadChannelsAsync();
        await vm.SaveBookmarkAsync(Hit("a", "One"), "One", "Studio");
        await vm.ChooseScopeAsync(TeamsScope.ForCollection("Studio"));
        Assert.Single(vm.SavedRows);

        Assert.Null(await vm.RemoveBookmarkAsync(vm.SavedRows[0].Bookmark));
        Assert.Empty(store.Load());
        Assert.Empty(vm.SavedRows);
        Assert.Equal(TeamsScope.Saved, vm.Scope);
        Assert.Equal(TeamsPresentation.NoSavedThreads, vm.StatusText);
    }

    [Fact]
    public async Task TheLibraryListsSavedThreadsNewestFirstFilteredByTheToolbarText()
    {
        var store = new InMemoryTeamsLibraryStore();
        var vm = BuildWithLibrary(new FakeIndex(), store);
        var tick = 0;
        vm = new TeamsViewModel(new FakeIndex(), null, null, null, () => new DateTime(2026, 12, 3), _ => store, () => new DateTimeOffset(2026, 12, 3, 9, tick++, 0, TimeSpan.Zero));
        await vm.LoadChannelsAsync();
        await vm.SaveBookmarkAsync(Hit("a", "One"), "Printer fix", "Studio");
        await vm.SaveBookmarkAsync(Hit("b", "Two"), "Projector bulbs", "");
        await vm.ChooseScopeAsync(TeamsScope.Saved);

        Assert.True(vm.IsLibraryView);
        Assert.False(vm.CanSearch);
        Assert.Equal(new[] { "Projector bulbs", "Printer fix" }, vm.SavedRows.Select(r => r.Title));
        Assert.Equal(new[] { "Saved threads", "Studio" }, vm.SavedRows.Select(r => r.Collection));
        Assert.Equal("2 saved threads", vm.StatusText);

        vm.Query = "studio";
        Assert.Equal(new[] { "Printer fix" }, vm.SavedRows.Select(r => r.Title));
        vm.Query = "nothing like it";
        Assert.Equal(TeamsPresentation.NoSavedMatches, vm.StatusText);

        vm.Query = "";
        await vm.ChooseScopeAsync(TeamsScope.ForCollection("Studio"));
        Assert.Equal(new[] { "Printer fix" }, vm.SavedRows.Select(r => r.Title));
    }

    [Fact]
    public async Task ASavedThreadWhoseChannelIsGoneFromTheDirectoryIsNotShown()
    {
        var store = new InMemoryTeamsLibraryStore(new[]
        {
            TeamsBookmark.From(Hit("a", "One"), "Mine", "", DateTimeOffset.UtcNow),
            TeamsBookmark.From(Hit("b", "Two") with { ChannelId = "c-gone" }, "Hidden", "Gone", DateTimeOffset.UtcNow),
        });
        var vm = BuildWithLibrary(new FakeIndex(), store);
        await vm.LoadChannelsAsync();
        await vm.ChooseScopeAsync(TeamsScope.Saved);
        Assert.Equal(new[] { "Mine" }, vm.SavedRows.Select(r => r.Title));
        Assert.DoesNotContain("Gone", vm.Collections);
        Assert.Equal("Saved Threads (1)", vm.Tree.Nodes.Single(n => n.Header == "Your Library").Children[0].Header);
    }

    [Fact]
    public async Task OpeningASavedThreadFetchesTheConversationAgain()
    {
        var index = new FakeIndex();
        var store = new InMemoryTeamsLibraryStore(new[] { TeamsBookmark.From(Hit("th9", "Nine"), "Nine", "", DateTimeOffset.UtcNow) });
        var vm = BuildWithLibrary(index, store);
        await vm.LoadChannelsAsync();
        await vm.ChooseScopeAsync(TeamsScope.Saved);
        await vm.OpenSavedAsync(vm.SavedRows[0]);

        Assert.Equal(("th9", "c-1"), Assert.Single(index.ThreadCalls));
        Assert.NotNull(vm.Thread);
        Assert.True(vm.IsSelectedSaved);
        Assert.Equal("Nine", vm.SelectedBookmark!.Title);
        Assert.NotNull(vm.SafeLink);
    }

    [Fact]
    public async Task ChoosingAScopeClosesTheOpenThread()
    {
        var vm = BuildWithLibrary(new FakeIndex());
        await vm.LoadChannelsAsync();
        await vm.ChooseScopeAsync(new TeamsScope("t-a", null, "Alpha Team"));
        await vm.OpenThreadAsync(vm.Results[0]);
        Assert.True(vm.HasThread);
        await vm.ChooseScopeAsync(TeamsScope.Saved);
        Assert.False(vm.HasThread);
    }

    // MARK: - Copy

    [Fact]
    public async Task TheThreadViewCarriesWhatEachCopyCommandPuts()
    {
        var index = new FakeIndex
        {
            Thread = (id, channel, _) => Task.FromResult(new TeamsThread(id, "t-a", "Alpha Team", channel, "General", "Subject", "https://teams.microsoft.com/l/message/9",
                new[]
                {
                    new TeamsMessage("m1", null, "Avery", "2026-11-30T10:00:00Z", "2026-11-30T10:05:00Z", "First *post*", new[] { new TeamsAttachment("a.png", "https://evil.test/a") }, "https://teams.microsoft.com/l/message/1"),
                    new TeamsMessage("m2", "m1", "Jordan", "2026-11-30T10:30:00Z", null, "Reply", Array.Empty<TeamsAttachment>(), "https://evil.test/m2"),
                })),
        };
        var vm = Build(index);
        vm.Query = "x";
        await vm.SearchAsync();
        await vm.OpenThreadAsync(vm.Results[0]);

        var thread = vm.Thread!;
        Assert.True(thread.Messages[0].Edited);
        Assert.False(thread.Messages[1].Edited);
        Assert.Equal("https://teams.microsoft.com/l/message/1", thread.Messages[0].Link);
        Assert.Null(thread.Messages[1].Link);
        Assert.False(thread.Messages[1].HasLink);
        Assert.Contains("Avery, ", thread.Messages[0].AutomationName);
        Assert.EndsWith(", edited", thread.Messages[0].AutomationName);
        Assert.StartsWith("Subject\n\nAlpha Team › General\n\nSource: https://teams.microsoft.com/l/message/9\n\nAvery · ", thread.CopyText);
        Assert.StartsWith("# Subject\n\nAlpha Team › General\n\n[Open in Teams]", thread.CopyMarkdown);
        Assert.Contains("First \\*post\\*", thread.Messages[0].CopyMarkdown);
        Assert.DoesNotContain("evil.test", thread.CopyText + thread.CopyMarkdown);
        Assert.Contains("Source: https://teams.microsoft.com/l/message/1", thread.Messages[0].CopyText);
    }

    [Fact]
    public async Task CopyPreviewIsTheTitleTheStartOfThePostAndAnAllowedSource()
    {
        var vm = Build(new FakeIndex { Search = (q, _) => Task.FromResult(Response(q.Text, Hit("a", "Printer jam", "https://teams.microsoft.com/l/message/1"), Hit("b", "Other", "https://evil.test/x"))) });
        vm.Query = "x";
        await vm.SearchAsync();
        Assert.Equal("Printer jam\nSnippet\nSource: https://teams.microsoft.com/l/message/1", vm.PreviewText(vm.Results[0]));
        Assert.Equal("Other\nSnippet", vm.PreviewText(vm.Results[1]));
    }

    // MARK: - Demo library

    [Fact]
    public async Task DemoModeFollowsAndSavesInMemoryAndTheSectionsShowSomething()
    {
        var demo = new TeamsDemoIndex(new DateTimeOffset(2026, 12, 3, 12, 0, 0, TimeSpan.Zero));
        var store = demo.CreateLibrary();
        var vm = new TeamsViewModel(demo, today: () => new DateTime(2026, 12, 3), openLibrary: _ => store);
        await vm.LoadChannelsAsync();
        Assert.True(vm.CanSave);
        Assert.Equal(2, vm.FollowedCount);
        Assert.Equal(new[] { "Print studio" }, vm.Collections);

        await vm.ChooseScopeAsync(TeamsScope.Following);
        Assert.NotEmpty(vm.Results);
        Assert.All(vm.Results, r => Assert.Contains(r.Hit.ChannelId, new[] { "ch-help", "ch-render" }));

        await vm.ChooseScopeAsync(TeamsScope.Saved);
        Assert.Equal(2, vm.SavedRows.Count);
        await vm.OpenSavedAsync(vm.SavedRows[0]);
        Assert.NotNull(vm.Thread);

        await vm.ChooseScopeAsync(vm.Tree.Nodes.Single(n => n.Header == "Teams").Children[0].Children[0].Scope!);
        Assert.NotEmpty(vm.Results);
        Assert.Null(await vm.ToggleFollowAsync("ch-labs"));
        Assert.Equal(3, store.LoadFollowing().Count);
    }

    [Fact]
    public async Task DemoBrowsePagesNewestFirstAndFiltersByPersonAndPeriod()
    {
        var demo = new TeamsDemoIndex(new DateTimeOffset(2026, 12, 3, 12, 0, 0, TimeSpan.Zero));
        var first = await demo.BrowseAsync("team-ops", null, null, null, 2, 0, CancellationToken.None);
        Assert.Equal(4, first.Total);
        Assert.Equal(2, first.Results.Count);
        Assert.Equal(2, first.NextOffset);
        var second = await demo.BrowseAsync("team-ops", null, null, null, 2, 2, CancellationToken.None);
        Assert.Null(second.NextOffset);
        Assert.Equal(first.Results.Concat(second.Results).OrderByDescending(h => h.LastActivityAt).Select(h => h.ThreadId),
            first.Results.Concat(second.Results).Select(h => h.ThreadId));
        Assert.Empty((await demo.BrowseAsync(null, "ch-help", "Casey", null, 30, 0, CancellationToken.None)).Results);
        var feed = await demo.FollowedFeedAsync(new[] { "ch-help" }, "password", null, null, 30, 0, CancellationToken.None);
        Assert.Equal("t3", Assert.Single(feed.Results).ThreadId);
    }

    // MARK: - Account changes

    [Fact]
    public async Task AChangedAccountDropsTheFirstAccountsLibraryAndListing()
    {
        var index = new FakeIndex();
        var vm = BuildWithLibrary(index, new InMemoryTeamsLibraryStore(new[] { TeamsBookmark.From(Hit("a", "One"), "Mine", "Studio", DateTimeOffset.UtcNow) }, new[] { "c-1" }));
        await vm.LoadChannelsAsync();
        await vm.ChooseScopeAsync(new TeamsScope("t-a", null, "Alpha Team"));
        Assert.NotEmpty(vm.Results);
        Assert.Equal(1, vm.FollowedCount);

        index.Browse = (_, _, _, _) => Task.FromException<TeamsBrowseResponse>(TeamsSearchException.AccountChanged());
        await vm.BrowseAsync(loadMore: false);

        Assert.Empty(vm.Results);
        Assert.False(vm.CanSave);
        Assert.Equal(0, vm.FollowedCount);
        Assert.Empty(vm.AuthorizedBookmarks);
        Assert.Empty(vm.SavedRows);
        Assert.True(vm.HasLibraryProblem);
        Assert.Contains("sign-in changed", vm.LibraryStatus);
        Assert.Equal("Saved Threads (0)", vm.Tree.Nodes.Single(n => n.Header == "Your Library").Children[0].Header);
        Assert.True(vm.CanRetry);
    }

    [Fact]
    public async Task NothingIsWrittenForASecondAccountEvenBeforeAServiceCallFails()
    {
        var index = new FakeIndex();
        var store = new InMemoryTeamsLibraryStore();
        var vm = BuildWithLibrary(index, store);
        await vm.LoadChannelsAsync();
        index.AccountKey = new string('b', 64);

        Assert.Contains("sign-in changed", await vm.SaveBookmarkAsync(Hit("a", "One"), "Name", "") ?? "");
        Assert.NotNull(await vm.ToggleFollowAsync("c-1"));
        Assert.Empty(store.Load());
        Assert.Empty(store.LoadFollowing());
        Assert.False(vm.CanSave);
    }

    [Fact]
    public async Task ReloadingChannelsAcceptsTheNewAccountAndOpensItsOwnLibrary()
    {
        var index = new FakeIndex();
        var stores = new Dictionary<string, InMemoryTeamsLibraryStore>
        {
            [new string('a', 64)] = new(following: new[] { "c-1" }),
            [new string('b', 64)] = new(),
        };
        var vm = new TeamsViewModel(index, openLibrary: key => stores[key]);
        await vm.LoadChannelsAsync();
        Assert.Equal(1, vm.FollowedCount);
        var before = index.Forgets;

        index.AccountKey = new string('b', 64);
        await vm.LoadChannelsAsync();

        Assert.Equal(before + 1, index.Forgets);
        Assert.True(vm.CanSave);
        Assert.Equal(0, vm.FollowedCount);
        Assert.Null(await vm.ToggleFollowAsync("c-2"));
        Assert.Equal(new[] { "c-1" }, stores[new string('a', 64)].LoadFollowing());
        Assert.Equal(new[] { "c-2" }, stores[new string('b', 64)].LoadFollowing());
    }
}
