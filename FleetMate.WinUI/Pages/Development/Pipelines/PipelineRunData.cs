using FleetMate.Core.Development;
using FleetMate.Core.Models.Projects;

namespace FleetMate.WinUI.Pages.Development.Pipelines;

/// <summary>
/// Where a run's stages and logs come from: the fixtures in demo mode, never a
/// live call, otherwise the host. The current <see cref="App.Services"/> is
/// read on each call, so a configuration reload is picked up.
/// </summary>
internal static class PipelineRunData
{
    /// <summary>The run's timeline as the host reports it; <see cref="Present"/> marks what an approval holds.</summary>
    public static async Task<RunTimeline> RawTimelineAsync(PipelineRun run, CancellationToken ct)
    {
        var services = App.Services;
        return services.DemoMode
            ? DevelopmentDemoRunTimeline.Timeline(run)
            : await CommitsAndPipelinesService.RunTimelineAsync(services.Config, run, ct);
    }

    /// <summary>Show the approvals the tracker holds for the run on a timeline read earlier.</summary>
    public static RunTimeline Present(RunTimeline raw, PipelineRun run) => raw.WithApprovals(App.Services.PipelineApprovals.For(run));

    public static async Task<string> LogAsync(PipelineRun run, RunNode node, CancellationToken ct)
    {
        var services = App.Services;
        return services.DemoMode
            ? DevelopmentDemoRunTimeline.Log(run, node)
            : await CommitsAndPipelinesService.RunNodeLogAsync(services.Config, run, node, ct);
    }

    /// <summary>Each stage's whole log: the failed ones, or every stage that has jobs.</summary>
    public static async Task<List<RunStageLog>> StageLogsAsync(PipelineRun run, bool failedOnly, CancellationToken ct)
    {
        var services = App.Services;
        if (!services.DemoMode) return await CommitsAndPipelinesService.StageLogsAsync(services.Config, run, failedOnly, ct);
        var timeline = DevelopmentDemoRunTimeline.Timeline(run);
        var stages = failedOnly ? timeline.FailedStages() : timeline.Stages.Where(s => s.Jobs.Count > 0).ToList();
        return stages.Select(s => new RunStageLog(s, DevelopmentDemoRunTimeline.Log(run, timeline.Resolve(RunSelection.Stage(s.Id))!))).ToList();
    }
}
