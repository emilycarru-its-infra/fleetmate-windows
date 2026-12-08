using System.Windows;
using System.Windows.Media;
using FleetMate.Core.Development;
using FleetMate.Core.Models.Projects;

namespace FleetMate.GUI.Views.Shared;

/// <summary>
/// One row in the pull request queue, with everything the template needs already
/// formatted.
///
/// The formatting lives here rather than in converters because most of it is
/// conditional on more than one field — "Updated 3d ago" vs "Created 3d ago"
/// depends on both timestamps, and the action buttons depend on source and state
/// together. A converter per rule would scatter that logic across the XAML.
/// </summary>
public sealed class PullRequestRowViewModel
{
    public required UnifiedPullRequest PullRequest { get; init; }

    public string Title => PullRequest.Title;
    public string Reference => PullRequest.Reference;
    public string SourceLabel => PullRequest.Source.ShortName();
    public string RepositoryLabel => PullRequestPresentation.RepositoryLabel(PullRequest);
    public string BranchLabel => PullRequestPresentation.BranchLabel(PullRequest);
    public string WebUrl => PullRequest.WebUrl;

    /// <summary>
    /// "Ada Lovelace · !4821 · Updated 3d ago". One line so a dense queue stays
    /// scannable; the Azure DevOps queue reads the same way.
    /// </summary>
    public string Byline => DevelopmentText.PullRequestByline(PullRequest);

    public string CommentLabel => PullRequestPresentation.CommentLabel(PullRequest);
    public Visibility CommentVisibility =>
        PullRequest.CommentCount > 0 ? Visibility.Visible : Visibility.Collapsed;

    public string StateLabel => DevelopmentText.StateLabel(PullRequest);

    public Brush StateBrush => PullRequest.State switch
    {
        PullRequestState.Draft => Brushes.Gray,
        PullRequestState.Merged => new SolidColorBrush(Color.FromRgb(0x6E, 0x54, 0x94)),
        PullRequestState.Closed => Brushes.Gray,
        _ => PullRequest.HasConflicts
            ? new SolidColorBrush(Color.FromRgb(0xE0, 0x7A, 0x1F))
            : new SolidColorBrush(Color.FromRgb(0x2D, 0xA4, 0x4E)),
    };

    /// <summary>Reviewer initials, e.g. "AL · GH". Empty when nobody is on it.</summary>
    public string ReviewerLabel => PullRequestPresentation.ReviewerLabel(PullRequest);

    public Visibility ReviewerVisibility =>
        PullRequest.Reviewers.Count > 0 ? Visibility.Visible : Visibility.Collapsed;

    /// <summary>
    /// Complete and Abandon are Azure DevOps only, and only while the PR is still
    /// live — offering them on a merged PR would be a button that always errors.
    /// </summary>
    public Visibility ActionVisibility =>
        PullRequestPresentation.OffersActions(PullRequest)
            ? Visibility.Visible
            : Visibility.Collapsed;
}
