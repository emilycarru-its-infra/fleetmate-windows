using System.Globalization;
using System.Text.Json;
using FleetMate.Core.Models.Projects;

namespace FleetMate.Core.Development;

/// <summary>
/// Reads each host's own answer into a <see cref="RunTimeline"/>. Pure
/// functions of the JSON, so every case is tested from made-up payloads.
/// </summary>
public static class RunTimelineParsing
{
    // MARK: - Azure DevOps

    /// <summary>
    /// An Azure DevOps build timeline: stages, then phases, then jobs, then
    /// tasks. A retried record appears once, as its latest attempt. A job whose
    /// stage is missing, and a task whose job is, are kept in an unnamed stage.
    /// </summary>
    public static RunTimeline FromAzureDevOps(JsonElement root)
    {
        if (!root.TryGetProperty("records", out var array) || array.ValueKind != JsonValueKind.Array) return RunTimeline.Empty;
        var records = LatestAttempts(array.EnumerateArray().Select(AzureRecord.Read).Where(r => r != null).Select(r => r!));
        var byId = records.ToDictionary(r => r.Id, StringComparer.OrdinalIgnoreCase);
        var ordered = records.OrderBy(r => r.Order).ThenBy(r => r.Name, StringComparer.Ordinal).ToList();

        string? StageOf(AzureRecord record)
        {
            var current = record;
            for (var hops = 0; hops < 8 && current.ParentId != null && byId.TryGetValue(current.ParentId, out var parent); hops++)
            {
                if (parent.Kind == "stage") return parent.Id;
                current = parent;
            }
            return null;
        }

        var jobRecords = ordered.Where(r => r.Kind == "job").ToList();
        var checks = ordered.Where(r => r.Kind == "checkpoint").ToList();
        var jobIds = jobRecords.Select(j => j.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var checkIds = checks.Select(c => c.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
        // A task is a step of its job; one whose job is not in the answer is gathered, not dropped.
        var orphans = ordered.Where(r => r.Kind == "task" && (r.ParentId == null || !jobIds.Contains(r.ParentId))).ToList();

        RunStage Build(AzureRecord? stage, string id, string name)
        {
            var key = stage?.Id;
            bool Here(AzureRecord r) => StageOf(r) == key;
            var jobs = new List<RunJob>();
            foreach (var job in jobRecords.Where(Here))
                jobs.Add(new RunJob
                {
                    Id = job.Id, Name = Or(job.Name, "Job"), State = job.State, StartedAt = job.Start, FinishedAt = job.Finish,
                    LogId = job.LogId, Attempt = job.Attempt,
                    Steps = ordered.Where(r => r.Kind == "task" && string.Equals(r.ParentId, job.Id, StringComparison.OrdinalIgnoreCase))
                        .Select(r => r.ToStep()).ToList(),
                });
            foreach (var check in checks.Where(Here))
            {
                var steps = ordered.Where(r => string.Equals(r.ParentId, check.Id, StringComparison.OrdinalIgnoreCase)).Select(r => r.ToStep()).ToList();
                if (steps.Count == 0) steps.Add(check.ToStep());
                jobs.Add(new RunJob
                {
                    Id = check.Id, Name = Or(check.Name, "Checks"), State = check.State, StartedAt = check.Start, FinishedAt = check.Finish,
                    LogId = check.LogId, Attempt = check.Attempt, Steps = steps,
                });
            }
            var strays = orphans.Where(r => !checkIds.Contains(r.ParentId ?? "") && Here(r)).Select(r => r.ToStep()).ToList();
            if (strays.Count > 0)
                jobs.Add(new RunJob
                {
                    Id = $"steps-{id}", Name = "Steps", State = RunNodeStates.Aggregate(strays.Select(s => s.State)),
                    StartedAt = strays.Min(s => s.StartedAt), FinishedAt = strays.Max(s => s.FinishedAt), Steps = strays,
                });
            return new RunStage
            {
                Id = id, Name = name, State = stage?.State ?? RunNodeStates.Aggregate(jobs.Select(j => j.State)),
                StartedAt = stage?.Start, FinishedAt = stage?.Finish, Identifier = stage?.Identifier,
                Attempt = stage?.Attempt ?? 1, Jobs = jobs,
            };
        }

        var stages = ordered.Where(r => r.Kind == "stage").Select(s => Build(s, s.Id, Or(s.Name, "Stage"))).ToList();
        var loose = Build(null, "run", stages.Count == 0 ? "" : "Other jobs");
        if (loose.Jobs.Count > 0 || stages.Count == 0) stages.Add(loose);
        return stages.Count == 1 && stages[0].Jobs.Count == 0 ? RunTimeline.Empty : new RunTimeline { Stages = stages };
    }

    /// <summary>Keeps one record per id: the highest attempt, the later one on a tie.</summary>
    private static List<AzureRecord> LatestAttempts(IEnumerable<AzureRecord> records)
    {
        var kept = new Dictionary<string, AzureRecord>(StringComparer.OrdinalIgnoreCase);
        var order = new List<string>();
        foreach (var record in records)
        {
            if (!kept.TryGetValue(record.Id, out var existing)) order.Add(record.Id);
            else if (record.Attempt < existing.Attempt) continue;
            kept[record.Id] = record;
        }
        return order.Select(id => kept[id]).ToList();
    }

    private sealed record AzureRecord(string Id, string? ParentId, string Kind, string? Name, RunNodeState State, DateTime? Start,
        DateTime? Finish, int Order, string? LogId, string? Identifier, string? Task, IReadOnlyList<string> Issues, int Attempt)
    {
        public static AzureRecord? Read(JsonElement e)
        {
            var id = Str(e, "id");
            if (string.IsNullOrEmpty(id)) return null;
            var log = e.TryGetProperty("log", out var l) && l.ValueKind == JsonValueKind.Object && l.TryGetProperty("id", out var lid)
                && lid.ValueKind == JsonValueKind.Number ? lid.GetInt64().ToString(CultureInfo.InvariantCulture) : null;
            string? task = null;
            if (e.TryGetProperty("task", out var t) && t.ValueKind == JsonValueKind.Object && Str(t, "name") is { Length: > 0 } taskName)
                task = Str(t, "version") is { Length: > 0 } v ? $"{taskName}@{v.Split('.')[0]}" : taskName;
            var issues = e.TryGetProperty("issues", out var list) && list.ValueKind == JsonValueKind.Array
                ? list.EnumerateArray().Select(i => Str(i, "message")).Where(m => !string.IsNullOrEmpty(m)).Select(m => m!).ToList()
                : new List<string>();
            return new AzureRecord(id, Str(e, "parentId"), (Str(e, "type") ?? "").ToLowerInvariant(), Str(e, "name"),
                AzureState(Str(e, "state"), Str(e, "result")), Date(e, "startTime"), Date(e, "finishTime"),
                e.TryGetProperty("order", out var o) && o.ValueKind == JsonValueKind.Number ? o.GetInt32() : 0,
                log, Str(e, "identifier"), task, issues,
                e.TryGetProperty("attempt", out var a) && a.ValueKind == JsonValueKind.Number ? Math.Max(1, a.GetInt32()) : 1);
        }

        public RunStep ToStep() => new()
        {
            Id = Id, Name = Or(Name, "Step"), State = State, StartedAt = Start, FinishedAt = Finish, LogId = LogId,
            Identifier = Identifier, Task = Task, Issues = Issues, Attempt = Attempt,
        };
    }

    public static RunNodeState AzureState(string? state, string? result)
    {
        switch ((state ?? "").ToLowerInvariant())
        {
            case "pending" or "notstarted": return RunNodeState.Pending;
            case "inprogress": return RunNodeState.Running;
        }
        return (result ?? "").ToLowerInvariant() switch
        {
            "succeeded" => RunNodeState.Succeeded,
            "succeededwithissues" or "partiallysucceeded" => RunNodeState.Partial,
            "failed" => RunNodeState.Failed,
            "canceled" or "cancelled" or "abandoned" => RunNodeState.Cancelled,
            "skipped" => RunNodeState.Skipped,
            _ => string.IsNullOrEmpty(state) ? RunNodeState.Pending : RunNodeState.Succeeded,
        };
    }

    // MARK: - GitHub Actions

    /// <summary>
    /// A GitHub Actions run's jobs and steps, in one unnamed stage. When a
    /// re-run left several attempts of a job, only the latest is kept. A job
    /// waiting for an environment's approval is waiting, not pending.
    /// </summary>
    public static RunTimeline FromGitHub(JsonElement root)
    {
        if (!root.TryGetProperty("jobs", out var array) || array.ValueKind != JsonValueKind.Array) return RunTimeline.Empty;
        var latest = new List<(JsonElement Job, int Attempt)>();
        foreach (var job in array.EnumerateArray())
        {
            if (!job.TryGetProperty("id", out var id) || id.ValueKind != JsonValueKind.Number) continue;
            var attempt = job.TryGetProperty("run_attempt", out var a) && a.ValueKind == JsonValueKind.Number ? a.GetInt32() : 1;
            var name = Str(job, "name");
            var at = latest.FindIndex(x => Str(x.Job, "name") == name);
            if (at < 0) latest.Add((job, attempt));
            else if (attempt >= latest[at].Attempt) latest[at] = (job, attempt);
        }

        var jobs = latest.Select(x =>
        {
            var job = x.Job;
            var jobId = job.GetProperty("id").GetInt64().ToString(CultureInfo.InvariantCulture);
            var steps = new List<RunStep>();
            if (job.TryGetProperty("steps", out var list) && list.ValueKind == JsonValueKind.Array)
                foreach (var step in list.EnumerateArray())
                {
                    var number = step.TryGetProperty("number", out var n) && n.ValueKind == JsonValueKind.Number ? n.GetInt32() : steps.Count + 1;
                    steps.Add(new RunStep
                    {
                        Id = $"{jobId}-{number}", Name = Or(Str(step, "name"), "Step"),
                        State = GitHubState(Str(step, "status"), Str(step, "conclusion")),
                        StartedAt = Date(step, "started_at"), FinishedAt = Date(step, "completed_at"),
                        LogId = jobId, Identifier = number.ToString(CultureInfo.InvariantCulture), Attempt = x.Attempt,
                    });
                }
            return new RunJob
            {
                Id = jobId, Name = Or(Str(job, "name"), "Job"), State = GitHubState(Str(job, "status"), Str(job, "conclusion")),
                StartedAt = Date(job, "started_at"), FinishedAt = Date(job, "completed_at"), LogId = jobId, Attempt = x.Attempt, Steps = steps,
            };
        }).ToList();

        if (jobs.Count == 0) return RunTimeline.Empty;
        return new RunTimeline
        {
            Stages = new[]
            {
                new RunStage
                {
                    Id = "run", Name = "", State = RunNodeStates.Aggregate(jobs.Select(j => j.State)),
                    StartedAt = jobs.Min(j => j.StartedAt), FinishedAt = jobs.All(j => j.State.IsFinished()) ? jobs.Max(j => j.FinishedAt) : null,
                    Jobs = jobs,
                },
            },
        };
    }

    public static RunNodeState GitHubState(string? status, string? conclusion)
    {
        switch ((status ?? "").ToLowerInvariant())
        {
            case "waiting": return RunNodeState.Waiting;
            case "queued" or "pending" or "requested": return RunNodeState.Pending;
            case "in_progress": return RunNodeState.Running;
        }
        return (conclusion ?? "").ToLowerInvariant() switch
        {
            "success" or "neutral" => RunNodeState.Succeeded,
            "failure" or "timed_out" or "startup_failure" => RunNodeState.Failed,
            "cancelled" or "stale" => RunNodeState.Cancelled,
            "skipped" => RunNodeState.Skipped,
            "action_required" => RunNodeState.Waiting,
            _ => string.IsNullOrEmpty(status) ? RunNodeState.Pending : RunNodeState.Succeeded,
        };
    }

    /// <summary>
    /// GitHub keeps one log per job. A step's part is the stretch from the
    /// first line stamped at or after the step began to the line before the
    /// next step began; lines before the first stamp belong to the first step.
    /// A step with no start time gets the whole log.
    /// </summary>
    public static string SliceJobLog(string text, RunJob job, RunStep step)
    {
        var index = job.Steps.ToList().FindIndex(s => s.Id == step.Id);
        if (index < 0 || step.StartedAt is not { } start) return text;
        var upper = job.Steps.Skip(index + 1).Select(s => s.StartedAt).FirstOrDefault(d => d != null);
        var kept = new List<string>();
        var inside = index == 0;
        foreach (var line in text.Split('\n'))
        {
            if (LogStamp(line) is { } stamp)
                inside = (index == 0 || stamp >= start) && (upper == null || stamp < upper);
            if (inside) kept.Add(line);
        }
        return string.Join("\n", kept);
    }

    /// <summary>The time at the start of a log line, to the second, when it has one.</summary>
    public static DateTime? LogStamp(string line)
    {
        var text = line.AsSpan().TrimStart('\uFEFF');
        if (text.Length < 20 || text[10] != 'T' || text[4] != '-') return null;
        return DateTime.TryParseExact(text[..19], "yyyy-MM-dd'T'HH:mm:ss", CultureInfo.InvariantCulture,
            DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out var stamp) ? stamp : null;
    }

    // MARK: - Shared

    private static string Or(string? text, string fallback) => string.IsNullOrWhiteSpace(text) ? fallback : text;

    private static string? Str(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    private static DateTime? Date(JsonElement e, string name) => PullRequestDateParser.Parse(Str(e, name));
}
