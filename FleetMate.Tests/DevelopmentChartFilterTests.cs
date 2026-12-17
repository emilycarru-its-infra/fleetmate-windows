using FleetMate.Core.Models.Projects;
using Xunit;

namespace FleetMate.Tests;

/// <summary>A click on a graph shows exactly the bucket it counted.</summary>
public class DevelopmentChartFilterTests
{
    private static readonly DateTime Now = new(2026, 3, 18, 12, 0, 0, DateTimeKind.Local);

    private static UnifiedPullRequest Pr(int number, DateTime? created = null, string author = "demo-author", string repo = "alpha",
        PullRequestState state = PullRequestState.Open, bool conflicts = false) => new()
    {
        Source = PullRequestSource.GitHub,
        Number = number,
        Title = $"DEMO change {number}",
        AuthorName = author,
        Container = "example",
        Repository = repo,
        State = state,
        HasConflicts = conflicts,
        CreatedAt = created ?? Now.AddDays(-2),
    };

    [Fact]
    public void Pulls_EveryBucketMatchesWhatTheGraphCounted()
    {
        var prs = new List<UnifiedPullRequest>
        {
            Pr(1), Pr(2, author: "demo-other", repo: "beta"), Pr(3, created: Now, state: PullRequestState.Draft),
            Pr(4, created: Now.AddDays(-40), conflicts: true), Pr(5, author: ""),
        };

        foreach (var slice in DevelopmentFigures.AgeSlices(prs, Now))
            Assert.Equal(slice.Value, DevelopmentChartFilter.Apply(new(ChartDimension.Age, slice.Label), prs, Now).Count);
        foreach (var slice in DevelopmentFigures.ReviewSlices(prs))
            Assert.Equal(slice.Value, DevelopmentChartFilter.Apply(new(ChartDimension.ReviewStatus, slice.Label), prs, Now).Count);
        foreach (var slice in DevelopmentFigures.RepositorySlices(prs))
            Assert.Equal(slice.Value, DevelopmentChartFilter.Apply(new(ChartDimension.Repository, slice.Label), prs, Now).Count);
        foreach (var slice in DevelopmentFigures.PullAuthorSlices(prs))
            Assert.Equal(slice.Value, DevelopmentChartFilter.Apply(new(ChartDimension.Author, slice.Label), prs, Now).Count);
        foreach (var week in DevelopmentFigures.PerWeek(prs.Select(p => p.CreatedAt), 12, Now))
            Assert.Equal(week.Count, DevelopmentChartFilter.Apply(DevelopmentChartFilter.Dated(ChartDimension.OpenedWeek, week.Start), prs, Now).Count);
    }

    [Fact]
    public void Commits_BucketsKeepOnlyTheirCommitsAndDropEmptyRepositories()
    {
        var alpha = new RepositoryCommits
        {
            Source = PullRequestSource.GitHub, Container = "example", Repository = "alpha",
            Commits = { new PullRequestCommit { Id = "a1", Date = Now, AuthorName = "demo-one" }, new PullRequestCommit { Id = "a2", Date = Now.AddDays(-1), AuthorName = "demo-two" } },
        };
        var beta = new RepositoryCommits
        {
            Source = PullRequestSource.AzureDevOps, Container = "Demo", Repository = "beta",
            Commits = { new PullRequestCommit { Id = "b1", Date = Now.AddDays(-1), AuthorName = "demo-two" } },
        };
        var repos = new[] { alpha, beta };

        var yesterday = DevelopmentChartFilter.Dated(ChartDimension.CommitDay, Now.AddDays(-1));
        var byDay = DevelopmentChartFilter.Apply(yesterday, repos);
        Assert.Equal(new[] { "a2", "b1" }, byDay.SelectMany(r => r.Commits).Select(c => c.Id));

        var byAuthor = DevelopmentChartFilter.Apply(new(ChartDimension.Author, "demo-one"), repos);
        Assert.Equal("example/alpha", Assert.Single(byAuthor).DisplayName);
        Assert.Equal("a1", Assert.Single(byAuthor[0].Commits).Id);

        var bySource = DevelopmentChartFilter.Apply(new(ChartDimension.CommitSource, PullRequestSource.AzureDevOps.DisplayName()), repos);
        Assert.Equal("Demo/beta", Assert.Single(bySource).DisplayName);

        var weekday = DevelopmentFigures.Weekdays(repos.SelectMany(r => r.Commits).Select(c => c.Date)).First(s => s.Value > 0);
        Assert.Equal(weekday.Value, DevelopmentChartFilter.Apply(new(ChartDimension.Weekday, weekday.Label), repos).Sum(r => r.Commits.Count));

        Assert.Same(alpha, DevelopmentChartFilter.Apply(new(ChartDimension.Repository, "example/alpha"), repos)[0]);
        Assert.Equal(2, DevelopmentChartFilter.Apply(null, repos).Count);
    }

    [Fact]
    public void Runs_BucketsMatchWhatTheGraphCounted()
    {
        PipelineRun Run(string pipeline, PipelineRunStatus status, string? by = "demo-user", int daysAgo = 0) => new()
        {
            Source = PullRequestSource.AzureDevOps, Container = "Demo", Repository = "alpha", PipelineName = pipeline, Status = status,
            TriggeredBy = by, StartedAt = Now.AddDays(-daysAgo), FinishedAt = Now.AddDays(-daysAgo).AddMinutes(4), RunId = Random.Shared.Next(),
        };
        var runs = new List<PipelineRun>
        {
            Run("build", PipelineRunStatus.Succeeded), Run("build", PipelineRunStatus.Failed, daysAgo: 1), Run("deploy", PipelineRunStatus.Partial, "demo-other"),
            Run("deploy", PipelineRunStatus.Cancelled, daysAgo: 2), Run("deploy", PipelineRunStatus.Succeeded),
        };

        foreach (var slice in DevelopmentFigures.OutcomeSlices(runs))
            Assert.Equal(slice.Value, DevelopmentChartFilter.Apply(new(ChartDimension.Outcome, slice.Label), runs).Count);
        foreach (var slice in DevelopmentFigures.FailuresByPipeline(runs))
            Assert.Equal(slice.Value, DevelopmentChartFilter.Apply(new(ChartDimension.FailingPipeline, slice.Label), runs).Count);
        foreach (var slice in DevelopmentFigures.TriggerSlices(runs))
            Assert.Equal(slice.Value, DevelopmentChartFilter.Apply(new(ChartDimension.TriggeredBy, slice.Label), runs).Count);
        foreach (var slice in DevelopmentFigures.RunRepositorySlices(runs))
            Assert.Equal(slice.Value, DevelopmentChartFilter.Apply(new(ChartDimension.Repository, slice.Label), runs).Count);

        var (days, series) = DevelopmentFigures.RunsPerDay(runs, Now);
        for (var i = 0; i < days.Count; i++)
            Assert.Equal(series.Sum(s => s.Counts[i]),
                DevelopmentChartFilter.Apply(DevelopmentChartFilter.Dated(ChartDimension.RunDay, days[i]), runs).Count);

        Assert.Equal(3, DevelopmentChartFilter.Apply(new(ChartDimension.Pipeline, "deploy"), runs).Count);
    }

    [Fact]
    public void ClickingTheSameBucketAgainClears_AnotherReplaces()
    {
        var a = new DevelopmentChartFilter(ChartDimension.Age, "Today");
        var b = new DevelopmentChartFilter(ChartDimension.Age, "1–7 days");

        Assert.Equal(a, DevelopmentChartFilter.Toggle(null, a));
        Assert.Null(DevelopmentChartFilter.Toggle(a, a));
        Assert.Equal(b, DevelopmentChartFilter.Toggle(a, b));
        Assert.Equal("Age: Today", a.Title);
        Assert.Equal("Repository: example/alpha", new DevelopmentChartFilter(ChartDimension.Repository, "example/alpha").Title);
    }

    [Theory]
    [InlineData(ChartDimension.Repository, "example/alpha", DevelopmentSegment.Pulls, GraphCategory.Repository, "example/alpha")]
    [InlineData(ChartDimension.Repository, "example/alpha", DevelopmentSegment.Commits, GraphCategory.CommitRepository, "example/alpha")]
    [InlineData(ChartDimension.Repository, "example/alpha", DevelopmentSegment.Pipelines, GraphCategory.PipelineRepository, "example/alpha")]
    [InlineData(ChartDimension.Outcome, "Failed", DevelopmentSegment.Pipelines, GraphCategory.PipelineStatus, "Failed")]
    [InlineData(ChartDimension.Author, "Alex", DevelopmentSegment.Pulls, GraphCategory.Search, "Alex")]
    [InlineData(ChartDimension.Outcome, "Cancelled", DevelopmentSegment.Pipelines, null, null)]
    [InlineData(ChartDimension.Age, "Today", DevelopmentSegment.Pulls, null, null)]
    public void AnAppWithoutBucketsOpensTheNearestListFilter(
        ChartDimension dimension, string value, DevelopmentSegment segment, string? category, string? expected)
    {
        var filter = GraphFilter.Of(dimension, value).ForList(segment);
        Assert.Equal(category, filter?.Category);
        Assert.Equal(expected, filter?.Value);
    }

    [Fact]
    public void EveryClickableFigureOnThePullsPipelinesAndCommitsCardsCarriesItsBucket()
    {
        var pulls = DevelopmentGraphCards.Pulls(new PullRequestQueue { PullRequests = { Pr(1) } }, false, Now);
        foreach (var title in new[] { "Review Status", "By Age", "By Repository", "By Author" })
            Assert.All(pulls.Single(c => c.Title == title).Bars.Where(b => b.Value > 0), b => Assert.NotNull(b.Open?.Bucket));
        Assert.All(pulls.Single(c => c.Title == "Opened per Week").Columns, c => Assert.NotNull(c.Open?.Bucket));
        Assert.Equal(GraphCategory.Chart, pulls.Single(c => c.Title == "By Age").Bars[0].Open!.Category);
    }
}
