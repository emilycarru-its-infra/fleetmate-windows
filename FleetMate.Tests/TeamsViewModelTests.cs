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
        public int ChannelCalls { get; private set; }
        public List<TeamsSearchQuery> Queries { get; } = new();
        public List<(string Id, string Channel)> ThreadCalls { get; } = new();

        public Task<TeamsChannelsResponse> GetChannelsAsync(CancellationToken ct) { ChannelCalls++; return Channels(ct); }
        public Task<TeamsSearchResponse> SearchAsync(TeamsSearchQuery query, CancellationToken ct) { Queries.Add(query); return Search(query, ct); }
        public Task<TeamsThread> GetThreadAsync(string threadId, string channelId, CancellationToken ct)
        {
            ThreadCalls.Add((threadId, channelId));
            return Thread(threadId, channelId, ct);
        }
    }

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
        Assert.Equal(new[] { "All channels", "Alpha Team", "Beta Team" }, vm.Tree.Nodes.Select(n => n.Header));
        Assert.Equal(TeamsScope.All, vm.Scope);
        Assert.StartsWith("3 indexed channels · 12 threads", vm.ChannelSummary);
        Assert.Equal(TeamsPresentation.SearchGuidance, vm.StatusText);
        Assert.False(vm.IsBusy);
        Assert.False(vm.CanRetry);
    }

    [Fact]
    public async Task TheDefaultTeamIsSelectedWhenTheListFirstLoadsButNotAfterARefresh()
    {
        var vm = Build(new FakeIndex(), team: "t-b");
        await vm.LoadChannelsAsync();
        Assert.Equal("Beta Team", vm.Scope.Title);
        Assert.StartsWith("1 indexed channels · 2 threads", vm.ChannelSummary);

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
        Assert.Equal(3, vm.Tree.Nodes.Count);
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
}
