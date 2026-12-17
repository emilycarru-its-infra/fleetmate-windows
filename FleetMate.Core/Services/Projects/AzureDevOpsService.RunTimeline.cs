using System.Net.Http.Headers;
using FleetMate.Core.Development;
using FleetMate.Core.Models.Projects;

namespace FleetMate.Core.Services.Projects;

/// <summary>A build's stages, jobs and steps, the log of one of them, and retrying the stages that failed.</summary>
public partial class AzureDevOpsService
{
    public async Task<RunTimeline> GetRunTimelineAsync(string project, long buildId)
    {
        if (!await SetAuthorizationAsync()) throw new InvalidOperationException("Not authenticated to Azure DevOps");
        var json = await GetJsonAsync($"{Uri.EscapeDataString(project)}/_apis/build/builds/{buildId}/timeline?api-version=7.0");
        return RunTimelineParsing.FromAzureDevOps(json);
    }

    /// <summary>One record's log as plain text, its tail when it is long. A record with no log gives an empty string.</summary>
    public async Task<string> GetRunLogAsync(string project, long buildId, string? logId, CancellationToken ct = default)
    {
        if (string.IsNullOrEmpty(logId)) return "";
        if (!await SetAuthorizationAsync()) throw new InvalidOperationException("Not authenticated to Azure DevOps");
        using var request = new HttpRequestMessage(HttpMethod.Get,
            $"{Uri.EscapeDataString(project)}/_apis/build/builds/{buildId}/logs/{Uri.EscapeDataString(logId)}?api-version=7.0");
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("text/plain"));
        using var response = await _client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
        response.EnsureSuccessStatusCode();
        await using var stream = await response.Content.ReadAsStreamAsync(ct);
        using var reader = new StreamReader(stream);
        return await RunLogReading.TailAsync(reader, ct: ct);
    }

    /// <summary>
    /// Queues the failed stages again, each re-running only its failed jobs.
    /// A stage is retried by its identifier, which the timeline gives it.
    /// </summary>
    public async Task<PullRequestActionResult> RetryFailedStagesAsync(string project, long buildId, IEnumerable<RunStage> stages)
    {
        var retry = stages.Where(s => !string.IsNullOrEmpty(s.Identifier)).ToList();
        if (retry.Count == 0) return PullRequestActionResult.Failed("No stage of this run failed.");
        foreach (var stage in retry)
        {
            var result = await SendAuthorizedAsync(HttpMethod.Patch,
                $"{Uri.EscapeDataString(project)}/_apis/build/builds/{buildId}/stages/{Uri.EscapeDataString(stage.Identifier!)}?api-version=7.1",
                new { state = "retry", forceRetryAllJobs = false },
                $"retry failed jobs of stage {stage.Identifier} in build {buildId}");
            if (!result.Success) return result;
        }
        return PullRequestActionResult.Ok();
    }
}
