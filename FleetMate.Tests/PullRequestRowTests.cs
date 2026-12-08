using FleetMate.Core.Development;
using FleetMate.Core.Models.Projects;
using Xunit;

namespace FleetMate.Tests;

/// <summary>
/// The queue row's display logic. Most of it is conditional on more than one
/// field, which is exactly the kind of rule that looks obviously right and is
/// wrong at the boundary.
/// </summary>
public class PullRequestRowViewModelTests
{
    /// <summary>What a queue row shows for a pull request, through the Core wording both apps use.</summary>
    private sealed class RowText(UnifiedPullRequest pr)
    {
        public string Byline => DevelopmentText.PullRequestByline(pr);
        public string StateLabel => DevelopmentText.StateLabel(pr);
        public string SourceLabel => pr.Source.ShortName();
        public string RepositoryLabel => PullRequestPresentation.RepositoryLabel(pr);
        public string BranchLabel => PullRequestPresentation.BranchLabel(pr);
        public string CommentLabel => PullRequestPresentation.CommentLabel(pr);
        public string ReviewerLabel => PullRequestPresentation.ReviewerLabel(pr);
        public bool ShowsComments => CommentLabel.Length > 0;
        public bool ShowsReviewers => ReviewerLabel.Length > 0;
        public bool ShowsActions => PullRequestPresentation.OffersActions(pr);
    }

    private static RowText Row(
        PullRequestSource source = PullRequestSource.AzureDevOps,
        PullRequestState state = PullRequestState.Open,
        DateTime? created = null,
        DateTime? updated = null,
        int comments = 0,
        bool conflicts = false,
        params string[] reviewers) => new(
        new UnifiedPullRequest
        {
            Source = source,
            Number = 42,
            Title = "Add the widget",
            AuthorName = "Ada Lovelace",
            Container = "acme",
            Repository = "fleet",
            SourceBranch = "feature/widget",
            TargetBranch = "main",
            State = state,
            CreatedAt = created,
            UpdatedAt = updated,
            CommentCount = comments,
            HasConflicts = conflicts,
            Reviewers = reviewers.Select(r => new PullRequestReviewer { DisplayName = r }).ToList(),
        });

    [Fact]
    public void BylineNamesTheAuthorAndReference()
    {
        var byline = Row(created: DateTime.UtcNow.AddDays(-3)).Byline;

        Assert.StartsWith("Ada Lovelace · !42 · ", byline);
    }

    [Fact]
    public void BylineSaysCreatedWhenNothingHasTouchedIt()
    {
        var created = DateTime.UtcNow.AddDays(-3);
        // Same second, as both providers stamp a brand-new PR.
        var row = Row(created: created, updated: created);

        Assert.Contains("Created", row.Byline);
        Assert.DoesNotContain("Updated", row.Byline);
    }

    [Fact]
    public void BylineSaysUpdatedOnceItHasBeenTouched()
    {
        var row = Row(created: DateTime.UtcNow.AddDays(-9), updated: DateTime.UtcNow.AddDays(-1));

        Assert.Contains("Updated", row.Byline);
    }

    [Theory]
    [InlineData(0.5, "just now")]
    [InlineData(30, "30m ago")]
    [InlineData(150, "2h ago")]
    [InlineData(2880, "2d ago")]
    public void AgeReadsInTheQueuesOwnUnits(double minutesAgo, string expected)
    {
        var row = Row(created: DateTime.UtcNow.AddMinutes(-minutesAgo));

        Assert.Contains(expected, row.Byline);
    }

    [Fact]
    public void AgeDegradesGracefullyWithNoTimestamps()
    {
        // A row with no dates must still render rather than throwing in a template.
        Assert.Contains("recently", Row().Byline);
    }

    [Theory]
    [InlineData(PullRequestState.Open, false, "Open")]
    [InlineData(PullRequestState.Draft, false, "Draft")]
    [InlineData(PullRequestState.Merged, false, "Merged")]
    [InlineData(PullRequestState.Closed, false, "Closed")]
    // Conflicts outrank "open": it is the thing the row needs to say.
    [InlineData(PullRequestState.Open, true, "Conflicts")]
    public void StateLabelReflectsStateAndConflicts(
        PullRequestState state, bool conflicts, string expected)
    {
        Assert.Equal(expected, Row(state: state, conflicts: conflicts).StateLabel);
    }

    [Fact]
    public void ActionsShowOnlyForLiveAzureDevOpsPullRequests()
    {
        // Offering Complete on a merged PR is a button that always errors.
        Assert.True(Row(PullRequestSource.AzureDevOps, PullRequestState.Open).ShowsActions);
        Assert.True(Row(PullRequestSource.AzureDevOps, PullRequestState.Draft).ShowsActions);
        Assert.False(Row(PullRequestSource.AzureDevOps, PullRequestState.Merged).ShowsActions);
        Assert.False(Row(PullRequestSource.AzureDevOps, PullRequestState.Closed).ShowsActions);
    }

    [Fact]
    public void GitHubRowsNeverOfferTheseActions()
    {
        // Complete and Abandon are Azure DevOps operations; GitHub has neither.
        Assert.False(Row(PullRequestSource.GitHub, PullRequestState.Open).ShowsActions);
    }

    [Fact]
    public void CommentsAreHiddenWhenThereAreNone()
    {
        Assert.False(Row(comments: 0).ShowsComments);
        Assert.Equal("", Row(comments: 0).CommentLabel);

        Assert.True(Row(comments: 5).ShowsComments);
        Assert.Equal("5", Row(comments: 5).CommentLabel);
    }

    [Fact]
    public void ReviewersRenderAsInitials()
    {
        var row = Row(reviewers: new[] { "Ada Lovelace", "Grace Hopper" });

        Assert.Equal("AL · GH", row.ReviewerLabel);
        Assert.True(row.ShowsReviewers);
    }

    [Fact]
    public void ReviewersAreHiddenWhenNobodyIsOnIt()
    {
        Assert.False(Row().ShowsReviewers);
    }

    [Fact]
    public void LabelsIdentifyTheRepositoryAndBranches()
    {
        var row = Row();

        Assert.Equal("acme/fleet", row.RepositoryLabel);
        Assert.Equal("feature/widget → main", row.BranchLabel);
        Assert.Equal("DevOps", row.SourceLabel);
    }

    [Fact]
    public void SourceLabelIsCompactEnoughForAChip()
    {
        // "Azure DevOps" is too wide for the row badge.
        Assert.Equal("DevOps", Row(PullRequestSource.AzureDevOps).SourceLabel);
        Assert.Equal("GitHub", Row(PullRequestSource.GitHub).SourceLabel);
    }
}
