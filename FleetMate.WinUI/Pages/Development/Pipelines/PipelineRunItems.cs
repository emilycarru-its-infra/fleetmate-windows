using CommunityToolkit.Mvvm.ComponentModel;
using FleetMate.Core.Development;
using FleetMate.Core.Models.Projects;

namespace FleetMate.WinUI.Pages.Development.Pipelines;

/// <summary>One row in the Pipelines list. Its byline carries an active run's running time, refreshed in place.</summary>
public sealed partial class PipelineRunItem(PipelineRun run, bool awaitingApproval) : ObservableObject
{
    public PipelineRun Run { get; } = run;
    public bool AwaitingApproval { get; } = awaitingApproval;
    public PipelineRunStatus Status => Run.Status;

    public string Title => DevelopmentText.RunTitle(Run);
    public string SourceLabel => Run.Source.ShortName();
    public string Subtitle => DevelopmentText.RunSubtitle(Run);
    public string Byline => DevelopmentText.RunByline(Run);
    public string StatusLabel => DevelopmentText.RunStatusLabel(Run, AwaitingApproval);

    public void RefreshTiming() => OnPropertyChanged(nameof(Byline));

    /// <summary>What a screen reader says for the row.</summary>
    public override string ToString() => $"{Title}, {StatusLabel}, {Subtitle}, {Byline}";
}
