using System.Text.Json;

namespace FleetMate.Core.Development;

/// <summary>One row of the run outline: a stage, a job or a step, at its depth.</summary>
public sealed record RunOutlineEntry(RunSelection Selection, int Depth, string Name, RunNodeState State,
    DateTime? StartedAt, DateTime? FinishedAt, bool HasChildren, bool IsExpanded)
{
    public bool IsWaiting => State == RunNodeState.Waiting;

    public string Key => Selection.Kind + ":" + Selection.Id;

    /// <summary>What a screen reader says: "Run tests, Failed, 12s".</summary>
    public string Description(DateTime now)
    {
        var kind = Selection.Kind switch
        {
            RunSelection.NodeKind.Stage => "Stage ",
            _ => "",
        };
        var time = RunTimeline.Duration(StartedAt, FinishedAt, State, now) is { } d && State != RunNodeState.Pending
            ? ", " + Seconds(d)
            : "";
        return $"{kind}{Name}, {State.Label()}{time}";
    }

    /// <summary>"42s", "3m 05s", "1h 12m"; empty for a step that has not started.</summary>
    public string Time(DateTime now) =>
        State == RunNodeState.Pending || State == RunNodeState.Waiting || RunTimeline.Duration(StartedAt, FinishedAt, State, now) is not { } d
            ? ""
            : Seconds(d);

    private static string Seconds(TimeSpan d) => DevelopmentText.FormatDuration(d);
}

/// <summary>The outline's rows and which of them are open: the rules, kept out of the window so they can be tested.</summary>
public static class RunOutline
{
    /// <summary>Expansion keys of every stage and job.</summary>
    public static HashSet<string> AllKeys(RunTimeline timeline)
    {
        var keys = new HashSet<string>();
        foreach (var stage in timeline.Stages)
        {
            keys.Add(Key(RunSelection.Stage(stage.Id)));
            foreach (var job in stage.Jobs) keys.Add(Key(RunSelection.Job(job.Id)));
        }
        return keys;
    }

    public static string Key(RunSelection selection) => selection.Kind + ":" + selection.Id;

    /// <summary>
    /// What is open when a run is first shown: every stage, and the jobs that
    /// hold a step still to run or a step that went wrong, and the one with the selection.
    /// </summary>
    public static HashSet<string> DefaultOpen(RunTimeline timeline, RunSelection? selection)
    {
        var open = new HashSet<string>();
        foreach (var stage in timeline.Stages)
        {
            open.Add(Key(RunSelection.Stage(stage.Id)));
            foreach (var job in stage.Jobs)
            {
                var interesting = job.State is RunNodeState.Failed or RunNodeState.Running or RunNodeState.Waiting or RunNodeState.Partial
                    || job.Steps.Any(s => s.State is RunNodeState.Failed or RunNodeState.Running or RunNodeState.Waiting);
                if (interesting || selection?.JobId == job.Id) open.Add(Key(RunSelection.Job(job.Id)));
            }
        }
        return open;
    }

    /// <summary>
    /// The visible rows, top to bottom. A stage with no name draws no row, so
    /// its jobs sit at the top level.
    /// </summary>
    public static List<RunOutlineEntry> Flatten(RunTimeline timeline, IReadOnlySet<string> open)
    {
        var rows = new List<RunOutlineEntry>();
        foreach (var stage in timeline.Stages)
        {
            var named = !string.IsNullOrEmpty(stage.Name);
            var stageSelection = RunSelection.Stage(stage.Id);
            var stageOpen = !named || open.Contains(Key(stageSelection));
            if (named)
                rows.Add(new RunOutlineEntry(stageSelection, 0, stage.Name, stage.State, stage.StartedAt, stage.FinishedAt,
                    stage.Jobs.Count > 0, stageOpen));
            if (!stageOpen) continue;
            var depth = named ? 1 : 0;
            foreach (var job in stage.Jobs)
            {
                var jobSelection = RunSelection.Job(job.Id);
                var jobOpen = open.Contains(Key(jobSelection));
                rows.Add(new RunOutlineEntry(jobSelection, depth, job.Name, job.State, job.StartedAt, job.FinishedAt,
                    job.Steps.Count > 0, jobOpen));
                if (!jobOpen) continue;
                foreach (var step in job.Steps)
                    rows.Add(new RunOutlineEntry(RunSelection.Step(job.Id, step.Id), depth + 1, step.Name, step.State,
                        step.StartedAt, step.FinishedAt, false, false));
            }
        }
        return rows;
    }

    /// <summary>The keys that must be open for the row of <paramref name="selection"/> to show.</summary>
    public static IEnumerable<string> Ancestors(RunTimeline timeline, RunSelection selection)
    {
        if (selection.Kind == RunSelection.NodeKind.Stage) yield break;
        foreach (var stage in timeline.Stages)
            if (stage.Jobs.Any(j => j.Id == selection.JobId))
            {
                if (!string.IsNullOrEmpty(stage.Name)) yield return Key(RunSelection.Stage(stage.Id));
                if (selection.Kind == RunSelection.NodeKind.Step) yield return Key(RunSelection.Job(selection.JobId!));
                yield break;
            }
    }
}

/// <summary>
/// How wide the outline is, and the file it is remembered in. The width is
/// kept between a floor that leaves the names readable and a ceiling that
/// leaves the log room.
/// </summary>
public sealed record RunOutlineLayout
{
    public const double DefaultWidth = 290;
    public const double MinWidth = 200;
    public const double MaxWidth = 520;

    /// <summary>Below this the outline stacks over the log instead of sitting beside it.</summary>
    public const double StackBelow = 720;

    /// <summary>The log keeps at least this much beside the outline.</summary>
    public const double MinLogWidth = 320;

    public double Width { get; init; } = DefaultWidth;

    public static double Clamp(double width, double available = double.PositiveInfinity)
    {
        var ceiling = Math.Min(MaxWidth, Math.Max(MinWidth, available - MinLogWidth));
        return double.IsNaN(width) ? DefaultWidth : Math.Min(Math.Max(width, MinWidth), ceiling);
    }

    public string Serialize() => JsonSerializer.Serialize(new Dictionary<string, double> { ["outlineWidth"] = Math.Round(Width) });

    /// <summary>Reads a saved width; anything unreadable gives the default.</summary>
    public static RunOutlineLayout Parse(string? json)
    {
        try
        {
            if (!string.IsNullOrWhiteSpace(json))
            {
                using var doc = JsonDocument.Parse(json);
                if (doc.RootElement.ValueKind == JsonValueKind.Object
                    && doc.RootElement.TryGetProperty("outlineWidth", out var w) && w.ValueKind == JsonValueKind.Number)
                    return new RunOutlineLayout { Width = Clamp(w.GetDouble()) };
            }
        }
        catch (JsonException) { }
        return new RunOutlineLayout();
    }
}
