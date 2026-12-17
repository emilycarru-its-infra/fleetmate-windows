using FleetMate.Core.Models.Projects;

namespace FleetMate.Core.Development;

/// <summary>Where a stage, job or step is in its life: one vocabulary for Azure DevOps and GitHub Actions.</summary>
public enum RunNodeState
{
    Pending,
    Running,
    Succeeded,
    Partial,
    Failed,
    Cancelled,
    Skipped,

    /// <summary>Held by an approval or check that is waiting for a person.</summary>
    Waiting,
}

public static class RunNodeStates
{
    public static string Label(this RunNodeState state) => state switch
    {
        RunNodeState.Pending => "Not started",
        RunNodeState.Running => "Running",
        RunNodeState.Succeeded => "Succeeded",
        RunNodeState.Partial => "Succeeded with issues",
        RunNodeState.Failed => "Failed",
        RunNodeState.Cancelled => "Cancelled",
        RunNodeState.Skipped => "Skipped",
        _ => "Waiting for approval",
    };

    /// <summary>Still to run or running, so its log can grow.</summary>
    public static bool IsActive(this RunNodeState state) => state is RunNodeState.Running or RunNodeState.Waiting;

    public static bool IsFinished(this RunNodeState state) => state is not (RunNodeState.Pending or RunNodeState.Running or RunNodeState.Waiting);

    /// <summary>The status the shared status glyph draws; a waiting node adds the approval badge on top.</summary>
    public static PipelineRunStatus ToStatus(this RunNodeState state) => state switch
    {
        RunNodeState.Running => PipelineRunStatus.Running,
        RunNodeState.Succeeded => PipelineRunStatus.Succeeded,
        RunNodeState.Partial => PipelineRunStatus.Partial,
        RunNodeState.Failed => PipelineRunStatus.Failed,
        RunNodeState.Cancelled => PipelineRunStatus.Cancelled,
        RunNodeState.Skipped => PipelineRunStatus.Skipped,
        _ => PipelineRunStatus.Queued,
    };

    /// <summary>One state for a group of nodes: what a stage with no record of its own, or a GitHub run, shows.</summary>
    public static RunNodeState Aggregate(IEnumerable<RunNodeState> states)
    {
        var all = states.ToList();
        if (all.Count == 0) return RunNodeState.Pending;
        if (all.Contains(RunNodeState.Waiting)) return RunNodeState.Waiting;
        if (all.Contains(RunNodeState.Running)) return RunNodeState.Running;
        if (all.Contains(RunNodeState.Failed)) return RunNodeState.Failed;
        var open = all.Any(s => s == RunNodeState.Pending);
        if (open && all.Any(s => s.IsFinished() && s != RunNodeState.Skipped)) return RunNodeState.Running;
        if (open) return RunNodeState.Pending;
        if (all.Contains(RunNodeState.Cancelled)) return RunNodeState.Cancelled;
        if (all.Contains(RunNodeState.Partial)) return RunNodeState.Partial;
        if (all.All(s => s == RunNodeState.Skipped)) return RunNodeState.Skipped;
        return RunNodeState.Succeeded;
    }
}

/// <summary>One step of a job, with its own log.</summary>
public sealed record RunStep
{
    public string Id { get; init; } = "";
    public string Name { get; init; } = "";
    public RunNodeState State { get; init; }
    public DateTime? StartedAt { get; init; }
    public DateTime? FinishedAt { get; init; }

    /// <summary>The host's own handle for this step's log; null until it has one.</summary>
    public string? LogId { get; init; }

    /// <summary>The host's identifier for the step, such as the id an approval carries.</summary>
    public string? Identifier { get; init; }

    /// <summary>The task the step runs, such as <c>ManualValidation@0</c>.</summary>
    public string? Task { get; init; }

    public IReadOnlyList<string> Issues { get; init; } = Array.Empty<string>();

    /// <summary>1 for the first try; higher after a retry.</summary>
    public int Attempt { get; init; } = 1;

    public TimeSpan? Duration(DateTime now) => RunTimeline.Duration(StartedAt, FinishedAt, State, now);
}

public sealed record RunJob
{
    public string Id { get; init; } = "";
    public string Name { get; init; } = "";
    public RunNodeState State { get; init; }
    public DateTime? StartedAt { get; init; }
    public DateTime? FinishedAt { get; init; }

    /// <summary>The job's whole log, when the host keeps one.</summary>
    public string? LogId { get; init; }

    public IReadOnlyList<RunStep> Steps { get; init; } = Array.Empty<RunStep>();
    public int Attempt { get; init; } = 1;

    public TimeSpan? Duration(DateTime now) => RunTimeline.Duration(StartedAt, FinishedAt, State, now);
}

public sealed record RunStage
{
    public string Id { get; init; } = "";

    /// <summary>Empty for a run the host does not split into stages: its jobs sit in one unnamed stage.</summary>
    public string Name { get; init; } = "";

    public RunNodeState State { get; init; }
    public DateTime? StartedAt { get; init; }
    public DateTime? FinishedAt { get; init; }

    /// <summary>The name a stage is retried by on Azure DevOps.</summary>
    public string? Identifier { get; init; }

    public IReadOnlyList<RunJob> Jobs { get; init; } = Array.Empty<RunJob>();
    public int Attempt { get; init; } = 1;
}

/// <summary>What the outline has selected.</summary>
public sealed record RunSelection
{
    public enum NodeKind { Stage, Job, Step }

    public NodeKind Kind { get; init; }
    public string Id { get; init; } = "";

    /// <summary>The job a step belongs to.</summary>
    public string? JobId { get; init; }

    public static RunSelection Stage(string id) => new() { Kind = NodeKind.Stage, Id = id };
    public static RunSelection Job(string id) => new() { Kind = NodeKind.Job, Id = id, JobId = id };
    public static RunSelection Step(string jobId, string stepId) => new() { Kind = NodeKind.Step, Id = stepId, JobId = jobId };
}

/// <summary>A selection resolved against a timeline.</summary>
public sealed record RunNode(RunSelection Selection, string Name, RunNodeState State, RunStage Stage, RunJob? Job, RunStep? Step)
{
    /// <summary>The host's handle for the log of this node: the step's, else the job's.</summary>
    public string? LogId => Selection.Kind switch
    {
        RunSelection.NodeKind.Step => Step?.LogId,
        RunSelection.NodeKind.Job => Job?.LogId,
        _ => null,
    };
}

/// <summary>
/// A run's stages, jobs and steps as one snapshot. A host with no stages, such
/// as GitHub Actions, puts every job in one stage whose name is empty.
/// </summary>
public sealed record RunTimeline
{
    public IReadOnlyList<RunStage> Stages { get; init; } = Array.Empty<RunStage>();

    public static RunTimeline Empty { get; } = new();

    public IEnumerable<RunJob> Jobs => Stages.SelectMany(s => s.Jobs);

    /// <summary>No job anywhere: nothing has started, or the host gave nothing.</summary>
    public bool IsEmpty => !Jobs.Any();

    /// <summary>True while anything is still to run or running.</summary>
    public bool IsActive => Stages.Any(s => s.State.IsActive() || s.Jobs.Any(j => j.State.IsActive() || j.Steps.Any(k => k.State.IsActive())));

    /// <summary>A stage, job or step ended in failure.</summary>
    public bool HasFailed => Stages.Any(s => s.State == RunNodeState.Failed || s.Jobs.Any(j => j.State == RunNodeState.Failed));

    public static TimeSpan? Duration(DateTime? started, DateTime? finished, RunNodeState state, DateTime now)
    {
        if (started is not { } start) return null;
        var end = finished ?? (state.IsActive() ? now : start);
        return end > start ? end - start : TimeSpan.Zero;
    }

    /// <summary>
    /// Marks the steps whose identifier is in <paramref name="waiting"/> as
    /// waiting, and the jobs and stages that hold them. Identifiers are
    /// compared without regard to case.
    /// </summary>
    public RunTimeline Marking(IReadOnlySet<string> waiting)
    {
        if (waiting.Count == 0) return this;
        var held = new HashSet<string>(waiting, StringComparer.OrdinalIgnoreCase);
        var stages = new List<RunStage>();
        foreach (var stage in Stages)
        {
            var jobs = new List<RunJob>();
            foreach (var job in stage.Jobs)
            {
                var any = false;
                var steps = job.Steps.Select(step =>
                {
                    if (step.Identifier is { } id && held.Contains(id) && !step.State.IsFinished())
                    {
                        any = true;
                        return step with { State = RunNodeState.Waiting };
                    }
                    return step;
                }).ToList();
                jobs.Add(any ? job with { Steps = steps, State = RunNodeState.Waiting } : job);
            }
            stages.Add(jobs.Any(j => j.State == RunNodeState.Waiting) ? stage with { Jobs = jobs, State = RunNodeState.Waiting } : stage with { Jobs = jobs });
        }
        return this with { Stages = stages };
    }

    /// <summary>
    /// The timeline with approvals shown where they hold the run. An approval
    /// the timeline has no step for (an environment check) gets a step of its
    /// own in the first stage still to run, else the last stage.
    /// </summary>
    public RunTimeline WithApprovals(IEnumerable<PipelineApproval> approvals)
    {
        var pending = approvals.ToList();
        if (pending.Count == 0) return this;
        var result = Marking(pending.Select(a => a.Id).ToHashSet(StringComparer.OrdinalIgnoreCase));
        var known = result.Jobs.SelectMany(j => j.Steps).Select(s => s.Identifier).Where(i => i != null)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        var stages = result.Stages.ToList();
        foreach (var approval in pending.Where(a => !known.Contains(a.Id)))
        {
            if (stages.Count == 0) break;
            var index = stages.FindIndex(s => !s.State.IsFinished() && s.State != RunNodeState.Running);
            if (index < 0) index = stages.Count - 1;
            var stage = stages[index];
            var step = new RunStep
            {
                Id = $"approval-{approval.Id}",
                Name = "Environment approval",
                State = RunNodeState.Waiting,
                StartedAt = approval.CreatedOn,
                Identifier = approval.Id,
            };
            var holder = $"approvals-{stage.Id}";
            var jobs = stage.Jobs.ToList();
            var at = jobs.FindIndex(j => j.Id == holder);
            if (at >= 0) jobs[at] = jobs[at] with { Steps = jobs[at].Steps.Append(step).ToList(), State = RunNodeState.Waiting };
            else jobs.Add(new RunJob { Id = holder, Name = "Approvals and checks", State = RunNodeState.Waiting, Steps = new[] { step } });
            stages[index] = stage with { Jobs = jobs, State = RunNodeState.Waiting };
        }
        return result with { Stages = stages };
    }

    /// <summary>
    /// What to open first: the first step that failed, else one waiting for an
    /// approval, else the one running, else the last that ran.
    /// </summary>
    public RunSelection? ActiveSelection()
    {
        RunSelection? Pick(RunNodeState wanted)
        {
            foreach (var stage in Stages)
                foreach (var job in stage.Jobs)
                {
                    foreach (var step in job.Steps)
                        if (step.State == wanted) return RunSelection.Step(job.Id, step.Id);
                    if (job.Steps.Count == 0 && job.State == wanted) return RunSelection.Job(job.Id);
                }
            return null;
        }

        var picked = Pick(RunNodeState.Failed) ?? Pick(RunNodeState.Waiting) ?? Pick(RunNodeState.Running);
        if (picked != null) return picked;
        foreach (var stage in Stages.Reverse())
            foreach (var job in stage.Jobs.Reverse())
            {
                var step = job.Steps.LastOrDefault(s => s.State is not (RunNodeState.Pending or RunNodeState.Skipped));
                if (step != null) return RunSelection.Step(job.Id, step.Id);
                if (job.State != RunNodeState.Pending) return RunSelection.Job(job.Id);
            }
        return Stages.FirstOrDefault() is { } first ? RunSelection.Stage(first.Id) : null;
    }

    public RunNode? Resolve(RunSelection? selection)
    {
        if (selection == null) return null;
        foreach (var stage in Stages)
        {
            if (selection.Kind == RunSelection.NodeKind.Stage)
            {
                if (stage.Id == selection.Id) return new RunNode(selection, stage.Name, stage.State, stage, null, null);
                continue;
            }
            foreach (var job in stage.Jobs)
            {
                if (job.Id != selection.JobId) continue;
                if (selection.Kind == RunSelection.NodeKind.Job) return new RunNode(selection, job.Name, job.State, stage, job, null);
                var step = job.Steps.FirstOrDefault(s => s.Id == selection.Id);
                return step == null ? null : new RunNode(selection, step.Name, step.State, stage, job, step);
            }
        }
        return null;
    }

    /// <summary>The failed stages in the order they ran. On a run with one unnamed stage, that stage when anything failed.</summary>
    public IReadOnlyList<RunStage> FailedStages() => Stages.Where(s => s.State == RunNodeState.Failed).ToList();
}
