using System.Text;
using FleetMate.Core.Models.Projects;

namespace FleetMate.Core.Development;

/// <summary>
/// A fictional run's stages, jobs, steps and logs for demo mode and the QA
/// capture: the shape matches the run's status, a failed run's failure sits in
/// its test step, and the running deploy waits on the demo approval.
/// </summary>
public static class DevelopmentDemoRunTimeline
{
    /// <summary>The id of the demo approval that holds the running deploy; it is the id of the step that waits.</summary>
    public const string ApprovalId = "6f1d2c3b-0000-4000-8000-000000003301";

    public static RunTimeline Timeline(PipelineRun run)
    {
        var t0 = run.StartedAt ?? DateTime.UtcNow.AddMinutes(-10);
        return run.Source == PullRequestSource.GitHub ? GitHub(run, t0) : AzureDevOps(run, t0);
    }

    private static RunTimeline AzureDevOps(PipelineRun run, DateTime t0)
    {
        var status = run.Status;
        var holdsApproval = run.RunId == 3301;
        var buildEnd = status switch
        {
            PipelineRunStatus.Failed => RunNodeState.Failed,
            PipelineRunStatus.Cancelled => RunNodeState.Cancelled,
            PipelineRunStatus.Partial => RunNodeState.Partial,
            PipelineRunStatus.Queued => RunNodeState.Pending,
            PipelineRunStatus.Running when !holdsApproval => RunNodeState.Running,
            _ => RunNodeState.Succeeded,
        };
        var cleanBuild = buildEnd is RunNodeState.Succeeded or RunNodeState.Partial;
        var staging = !cleanBuild ? (buildEnd == RunNodeState.Pending ? RunNodeState.Pending : RunNodeState.Skipped)
            : status is PipelineRunStatus.Partial ? RunNodeState.Succeeded : RunNodeState.Succeeded;
        var production = status switch
        {
            PipelineRunStatus.Succeeded => RunNodeState.Succeeded,
            PipelineRunStatus.Running when holdsApproval => RunNodeState.Running,
            PipelineRunStatus.Queued => RunNodeState.Pending,
            _ => RunNodeState.Skipped,
        };

        var tests = buildEnd switch
        {
            RunNodeState.Succeeded or RunNodeState.Partial => RunNodeState.Succeeded,
            _ => buildEnd,
        };
        var build = new[]
        {
            Step("checkout", "Checkout", cleanBuild || buildEnd is RunNodeState.Failed or RunNodeState.Cancelled or RunNodeState.Running ? RunNodeState.Succeeded : RunNodeState.Pending, t0, 4),
            Step("restore", "Restore packages", cleanBuild || buildEnd is RunNodeState.Failed or RunNodeState.Cancelled or RunNodeState.Running ? RunNodeState.Succeeded : RunNodeState.Pending, t0.AddSeconds(4), 22),
            Step("test", "Build and test", tests, t0.AddSeconds(26), 150),
            Step("coverage", "Publish coverage", buildEnd == RunNodeState.Partial ? RunNodeState.Partial : cleanBuild ? RunNodeState.Succeeded : RunNodeState.Skipped, t0.AddSeconds(176), 6),
        };
        var stages = new List<RunStage>
        {
            Stage("build", "Build", buildEnd, t0, Job("build-job", "Build and test", buildEnd, t0, build)),
            Stage("staging", "Deploy to staging", staging, t0.AddMinutes(3),
                Job("staging-job", "Deploy", staging, t0.AddMinutes(3),
                    Step("download", "Download artifact", staging, t0.AddMinutes(3), 8),
                    Step("deploy-staging", "Deploy to staging", staging, t0.AddMinutes(3).AddSeconds(8), 40))),
            Stage("production", "Deploy to production", production, t0.AddMinutes(4),
                Job("approval-job", "Approval", production == RunNodeState.Running ? RunNodeState.Running : production, t0.AddMinutes(4),
                    new RunStep
                    {
                        Id = "manual", Name = "Manual validation", State = production, StartedAt = production == RunNodeState.Skipped || production == RunNodeState.Pending ? null : t0.AddMinutes(4),
                        FinishedAt = production == RunNodeState.Succeeded ? t0.AddMinutes(6) : null, LogId = "manual",
                        Identifier = holdsApproval ? ApprovalId : "manual-validation", Task = "ManualValidation@0",
                    }),
                Job("production-job", "Deploy", production == RunNodeState.Running ? RunNodeState.Pending : production, t0.AddMinutes(6),
                    Step("deploy-production", "Deploy to production", production == RunNodeState.Running ? RunNodeState.Pending : production, t0.AddMinutes(6), 45))),
        };
        return new RunTimeline { Stages = stages };
    }

    private static RunTimeline GitHub(PipelineRun run, DateTime t0)
    {
        var status = run.Status;
        var queued = status == PipelineRunStatus.Queued;
        var running = status == PipelineRunStatus.Running;
        var testEnd = status switch
        {
            PipelineRunStatus.Failed => RunNodeState.Failed,
            PipelineRunStatus.Cancelled => RunNodeState.Cancelled,
            PipelineRunStatus.Partial => RunNodeState.Partial,
            PipelineRunStatus.Running => RunNodeState.Running,
            PipelineRunStatus.Queued => RunNodeState.Pending,
            _ => RunNodeState.Succeeded,
        };
        var buildState = queued ? RunNodeState.Pending : RunNodeState.Succeeded;
        var downstream = status == PipelineRunStatus.Succeeded ? RunNodeState.Succeeded : queued || running ? RunNodeState.Pending : RunNodeState.Skipped;
        var jobs = new List<RunJob>
        {
            Job("101", "Build", buildState, t0,
                Step("101-1", "Set up job", buildState, t0, 2),
                Step("101-2", "Check out", buildState, t0.AddSeconds(2), 3),
                Step("101-3", "Restore and build", buildState, t0.AddSeconds(5), 41)),
            Job("102", "Test (windows)", testEnd, t0.AddSeconds(50),
                Step("102-1", "Set up job", testEnd == RunNodeState.Pending ? RunNodeState.Pending : RunNodeState.Succeeded, t0.AddSeconds(50), 2),
                Step("102-2", "Run tests", testEnd, t0.AddSeconds(52), 96)),
            Job("103", "Test (linux)", status == PipelineRunStatus.Failed ? RunNodeState.Succeeded : testEnd, t0.AddSeconds(50),
                Step("103-1", "Set up job", queued ? RunNodeState.Pending : RunNodeState.Succeeded, t0.AddSeconds(50), 2),
                Step("103-2", "Run tests", status == PipelineRunStatus.Failed ? RunNodeState.Succeeded : testEnd, t0.AddSeconds(52), 88)),
            Job("104", "Publish", downstream, t0.AddMinutes(3),
                Step("104-1", "Pack", downstream, t0.AddMinutes(3), 6),
                Step("104-2", "Push package", downstream, t0.AddMinutes(3).AddSeconds(6), 9)),
        };
        // The one failed run is the Windows test; the linux job passed.
        return new RunTimeline
        {
            Stages = new[]
            {
                new RunStage
                {
                    Id = "run", Name = "", State = RunNodeStates.Aggregate(jobs.Select(j => j.State)), StartedAt = t0, Jobs = jobs,
                },
            },
        };
    }

    /// <summary>The log of a job or step, or a stage's jobs one after another.</summary>
    public static string Log(PipelineRun run, RunNode node)
    {
        var steps = node.Selection.Kind switch
        {
            RunSelection.NodeKind.Step => new[] { node.Step! },
            RunSelection.NodeKind.Job => node.Job!.Steps.ToArray(),
            _ => node.Stage.Jobs.SelectMany(j => j.Steps).ToArray(),
        };
        var sb = new StringBuilder();
        var clock = run.StartedAt ?? DateTime.UtcNow.AddMinutes(-10);
        foreach (var step in steps.Where(s => s.State is not (RunNodeState.Pending or RunNodeState.Skipped or RunNodeState.Waiting)))
            StepLog(sb, step, clock);
        return sb.ToString();
    }

    private static void StepLog(StringBuilder sb, RunStep step, DateTime clock)
    {
        string Stamp(int second) => (step.StartedAt ?? clock).AddSeconds(second).ToString("yyyy-MM-dd'T'HH:mm:ss.fffffff'Z'");
        void Line(int second, string text) => sb.Append(Stamp(second)).Append(' ').Append(text).Append('\n');

        Line(0, $"##[section]Starting: {step.Name}");
        Line(0, "==============================================================================");
        Line(0, $"Task         : {step.Task ?? step.Name}");
        Line(0, "==============================================================================");
        Line(1, "##[group]Run setup");
        for (var i = 1; i <= 6; i++) Line(1, $"  resolved input {i} for {step.Name.ToLowerInvariant()}");
        Line(1, "##[endgroup]");
        if (step.Name.Contains("test", StringComparison.OrdinalIgnoreCase))
        {
            Line(2, "##[group]Run dotnet test Widgets.sln");
            Line(2, "  Determining projects to restore...");
            Line(3, "  All projects are up-to-date for restore.");
            for (var i = 1; i <= 40; i++) Line(4 + i / 8, $"  Passed Widgets.Tests.QueryTests.Case{i:000} [{i % 7 + 1} ms]");
            Line(10, "##[endgroup]");
            if (step.State == RunNodeState.Failed)
            {
                Line(11, "  Failed WidgetQueryTests.SecondPageSkipsTheFirst [31 ms]");
                Line(11, "    Expected: 50");
                Line(11, "    Actual:   0");
                Line(11, "##[error]Test run failed: 1 of 212 tests failed.");
            }
            else if (step.State == RunNodeState.Partial) Line(11, "##[warning]Publishing coverage skipped: no report found.");
            else if (step.State == RunNodeState.Cancelled) Line(11, "##[warning]The run was cancelled.");
            else if (step.State == RunNodeState.Running) Line(11, "  Running 212 tests...");
            else Line(11, "Total: 212, Passed: 212, Failed: 0");
        }
        else
        {
            Line(2, $"  {step.Name} finished without output of note.");
            if (step.State == RunNodeState.Partial) Line(3, "##[warning]Publishing coverage skipped: no report found.");
        }
        if (step.State.IsFinished()) Line(12, $"##[section]Finishing: {step.Name}");
    }

    private static RunStage Stage(string id, string name, RunNodeState state, DateTime start, params RunJob[] jobs) => new()
    {
        Id = id, Name = name, State = state, StartedAt = state == RunNodeState.Pending || state == RunNodeState.Skipped ? null : start,
        FinishedAt = state.IsFinished() && state is not (RunNodeState.Pending or RunNodeState.Skipped) ? start.AddMinutes(3) : null,
        Identifier = id, Jobs = jobs,
    };

    private static RunJob Job(string id, string name, RunNodeState state, DateTime start, params RunStep[] steps) => new()
    {
        Id = id, Name = name, State = state, StartedAt = state is RunNodeState.Pending or RunNodeState.Skipped ? null : start,
        FinishedAt = state.IsFinished() && state is not RunNodeState.Skipped ? steps.Max(s => s.FinishedAt) : null,
        LogId = id, Steps = steps,
    };

    private static RunStep Step(string id, string name, RunNodeState state, DateTime start, int seconds) => new()
    {
        Id = id, Name = name, State = state,
        StartedAt = state is RunNodeState.Pending or RunNodeState.Skipped ? null : start,
        FinishedAt = state.IsFinished() && state is not RunNodeState.Skipped ? start.AddSeconds(seconds) : null,
        LogId = id,
    };
}
