using System.Globalization;
using FleetMate.Core.Models.Projects;
using FleetMate.Core.Services.Projects;

namespace FleetMate.Core.Development;

/// <summary>Which graph a <see cref="DevelopmentChartFilter"/> bucket came from.</summary>
public enum ChartDimension
{
    OpenedWeek, ReviewStatus, Age, Repository, Author,
    CommitDay, Weekday, CommitSource,
    Outcome, RunDay, Pipeline, FailingPipeline, TriggeredBy,
}

/// <summary>
/// A filter set by clicking a bar, wedge or column in the Development graphs:
/// the list below shows only the rows in that bucket. The buckets are the ones
/// <see cref="DevelopmentFigures"/> counts, so a click always shows what the
/// bar said. Clicking the same bucket again clears it.
/// </summary>
public sealed record DevelopmentChartFilter(ChartDimension Dimension, string Value, DateTime? Start = null)
{
    /// <summary>The words before the value in the "Showing only" token.</summary>
    public string DimensionTitle => Dimension switch
    {
        ChartDimension.OpenedWeek => "Opened Week of",
        ChartDimension.ReviewStatus => "Review",
        ChartDimension.Age => "Age",
        ChartDimension.Repository => "Repository",
        ChartDimension.Author => "Author",
        ChartDimension.CommitDay or ChartDimension.RunDay => "Day",
        ChartDimension.Weekday => "Weekday",
        ChartDimension.CommitSource => "Source",
        ChartDimension.Outcome => "Outcome",
        ChartDimension.Pipeline => "Pipeline",
        ChartDimension.FailingPipeline => "Failing",
        _ => "Triggered By",
    };

    /// <summary>"Repository: example/demo", what the token shows.</summary>
    public string Title => $"{DimensionTitle}: {Value}";

    /// <summary>A day's or week's bucket, labelled with its date.</summary>
    public static DevelopmentChartFilter Dated(ChartDimension dimension, DateTime start) =>
        new(dimension, start.ToString("d MMM", CultureInfo.CurrentCulture), start.Date);

    /// <summary>The same bucket clicked again clears the filter; another bucket replaces it.</summary>
    public static DevelopmentChartFilter? Toggle(DevelopmentChartFilter? current, DevelopmentChartFilter picked) =>
        picked.Equals(current) ? null : picked;

    // MARK: - Matching

    public bool Matches(UnifiedPullRequest pr, DateTime now) => Dimension switch
    {
        ChartDimension.OpenedWeek => pr.CreatedAt is { } created && Start is { } start
            && DevelopmentFigures.WeekStart(DevelopmentFigures.Local(created)) == start.Date,
        ChartDimension.ReviewStatus => DevelopmentFigures.ReviewState(pr) == Value,
        ChartDimension.Age => DevelopmentFigures.AgeBucket(pr.CreatedAt, now) == Value,
        ChartDimension.Repository => DevelopmentFilter.RepositoryKey(pr) == Value,
        ChartDimension.Author => (string.IsNullOrWhiteSpace(pr.AuthorName) ? "Unknown" : pr.AuthorName) == Value,
        _ => true,
    };

    public bool Matches(RepositoryCommits repository, PullRequestCommit commit) => Dimension switch
    {
        ChartDimension.CommitDay => commit.Date is { } date && Start is { } start
            && DevelopmentFigures.Local(date).Date == start.Date,
        ChartDimension.Weekday => commit.Date is { } at
            && CultureInfo.CurrentCulture.DateTimeFormat.GetAbbreviatedDayName(DevelopmentFigures.Local(at).DayOfWeek) == Value,
        ChartDimension.Repository => repository.DisplayName == Value,
        ChartDimension.Author => (string.IsNullOrWhiteSpace(commit.AuthorName) ? "Unknown" : commit.AuthorName) == Value,
        ChartDimension.CommitSource => repository.Source.DisplayName() == Value,
        _ => true,
    };

    public bool Matches(PipelineRun run) => Dimension switch
    {
        ChartDimension.Outcome => DevelopmentFigures.Outcome(run.Status) == Value,
        ChartDimension.RunDay => (run.StartedAt ?? run.FinishedAt) is { } at && Start is { } start
            && DevelopmentFigures.Local(at).Date == start.Date,
        ChartDimension.Repository => CommitsAndPipelinesFilter.RunRepositoryKey(run) == Value,
        ChartDimension.Pipeline => run.PipelineName == Value,
        ChartDimension.FailingPipeline => run.PipelineName == Value
            && run.Status is PipelineRunStatus.Failed or PipelineRunStatus.Partial,
        ChartDimension.TriggeredBy => run.TriggeredBy == Value,
        _ => true,
    };

    // MARK: - Applying

    public static List<UnifiedPullRequest> Apply(DevelopmentChartFilter? filter, IEnumerable<UnifiedPullRequest> prs, DateTime now) =>
        filter == null ? prs.ToList() : prs.Where(pr => filter.Matches(pr, now)).ToList();

    /// <summary>
    /// Repositories keeping only the commits in the bucket, repositories left with none dropped.
    /// A repository the filter does not touch is returned as it is.
    /// </summary>
    public static List<RepositoryCommits> Apply(DevelopmentChartFilter? filter, IEnumerable<RepositoryCommits> repos)
    {
        if (filter == null) return repos.ToList();
        return repos
            .Select(r => r.Commits.All(c => filter.Matches(r, c))
                ? r
                : new RepositoryCommits
                {
                    Source = r.Source, Container = r.Container, Repository = r.Repository, RepositoryId = r.RepositoryId,
                    WebUrl = r.WebUrl, DefaultBranch = r.DefaultBranch,
                    Commits = r.Commits.Where(c => filter.Matches(r, c)).ToList(),
                })
            .Where(r => r.Commits.Count > 0)
            .ToList();
    }

    public static List<PipelineRun> Apply(DevelopmentChartFilter? filter, IEnumerable<PipelineRun> runs) =>
        filter == null ? runs.ToList() : runs.Where(filter.Matches).ToList();
}
