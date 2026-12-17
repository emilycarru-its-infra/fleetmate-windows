using FleetMate.Core.Models.Projects;
using Xunit;

namespace FleetMate.Tests;

/// <summary>Mine and Others on the Pulls list: exclusive, counted, and unavailable until a host names who is signed in.</summary>
public class DevelopmentScopeTests
{
    private static UnifiedPullRequest Pr(int number, PullRequestSource source, params PullRequestRelation[] relations) => new()
    {
        Source = source,
        Number = number,
        Title = $"DEMO change {number}",
        AuthorName = "demo-author",
        Container = "example",
        Repository = "demo-repo",
        State = PullRequestState.Open,
        Relations = new HashSet<PullRequestRelation>(relations),
    };

    private static readonly UnifiedPullRequest Mine = Pr(1, PullRequestSource.GitHub, PullRequestRelation.CreatedByMe);
    private static readonly UnifiedPullRequest Assigned = Pr(2, PullRequestSource.AzureDevOps, PullRequestRelation.Organization, PullRequestRelation.AssignedToMe);
    private static readonly UnifiedPullRequest OrgOnly = Pr(3, PullRequestSource.GitHub, PullRequestRelation.Organization);
    private static readonly UnifiedPullRequest Stranger = Pr(4, PullRequestSource.AzureDevOps);
    private static readonly UnifiedPullRequest[] All = { Mine, Assigned, OrgOnly, Stranger };

    [Fact]
    public void Others_IsTheOppositeOfMine()
    {
        var mine = DevelopmentFilter.Apply(All, DevelopmentSourceFilter.All, DevelopmentScope.Mine, null, null);
        var others = DevelopmentFilter.Apply(All, DevelopmentSourceFilter.All, DevelopmentScope.Others, null, null);

        Assert.Equal(new[] { Mine, Assigned }.ToHashSet(), mine.ToHashSet());
        Assert.Equal(new[] { OrgOnly, Stranger }.ToHashSet(), others.ToHashSet());
        Assert.Equal(All.Length, mine.Count + others.Count);
    }

    [Fact]
    public void ScopeCounts_SplitWithinSourceAndHideTheSplitWithoutIdentity()
    {
        var known = DevelopmentFilter.ScopeCounts(All, DevelopmentSourceFilter.All, null, null, viewerKnown: true);
        Assert.Equal((4, 2, 2), (known.Everything, known.Mine, known.Others));

        var github = DevelopmentFilter.ScopeCounts(All, DevelopmentSourceFilter.GitHub, null, null, viewerKnown: true);
        Assert.Equal((2, 1, 1), (github.Everything, github.Mine, github.Others));

        var unknown = DevelopmentFilter.ScopeCounts(All, DevelopmentSourceFilter.All, null, null, viewerKnown: false);
        Assert.Equal(4, unknown.Everything);
        Assert.Null(unknown.Mine);
        Assert.Null(unknown.Others);
    }

    [Fact]
    public void SourceCounts_FollowTheScope()
    {
        var everything = DevelopmentFilter.SourceCounts(All, DevelopmentScope.Everything, null, null, viewerKnown: true);
        Assert.Equal((4, 2, 2), (everything.All, everything.DevOps, everything.GitHub));

        var others = DevelopmentFilter.SourceCounts(All, DevelopmentScope.Others, null, null, viewerKnown: true);
        Assert.Equal((2, 1, 1), (others.All, others.DevOps, others.GitHub));

        var unavailable = DevelopmentFilter.SourceCounts(All, DevelopmentScope.Mine, null, null, viewerKnown: false);
        Assert.Equal((0, 0, 0), (unavailable.All, unavailable.DevOps, unavailable.GitHub));
    }

    [Fact]
    public void WithoutAnIdentity_MineAndOthersListNothing_ButEverythingStillWorks()
    {
        Assert.Empty(DevelopmentFilter.Apply(All, DevelopmentSourceFilter.All, DevelopmentScope.Mine, null, null, viewerKnown: false));
        Assert.Empty(DevelopmentFilter.Apply(All, DevelopmentSourceFilter.All, DevelopmentScope.Others, null, null, viewerKnown: false));
        Assert.Equal(4, DevelopmentFilter.Apply(All, DevelopmentSourceFilter.All, DevelopmentScope.Everything, null, null, viewerKnown: false).Count);

        Assert.True(DevelopmentFilter.ScopeUnavailable(DevelopmentScope.Others, viewerKnown: false));
        Assert.False(DevelopmentFilter.ScopeUnavailable(DevelopmentScope.Everything, viewerKnown: false));
        Assert.False(DevelopmentFilter.ScopeUnavailable(DevelopmentScope.Mine, viewerKnown: true));
        Assert.Contains("Mine and Others", DevelopmentFilter.ScopeUnavailableMessage);
    }

    [Fact]
    public void ViewerKnown_NeedsAHostToHaveNamedSomeone()
    {
        var queue = new PullRequestQueue();
        Assert.False(DevelopmentFilter.ViewerKnown(null));
        Assert.False(DevelopmentFilter.ViewerKnown(queue));
        queue.ViewerNames.Add("demo-user");
        Assert.True(DevelopmentFilter.ViewerKnown(queue));
    }
}
