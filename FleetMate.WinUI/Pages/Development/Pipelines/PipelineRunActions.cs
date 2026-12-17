using FleetMate.Core.Development;
using FleetMate.Core.Models.Projects;
using FleetMate.WinUI.Shell;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Serilog;

namespace FleetMate.WinUI.Pages.Development.Pipelines;

internal readonly record struct RunActionOutcome(bool Success, string Message);

/// <summary>
/// What a run's menu does beyond the basics, shared by the run pane and the
/// list's menu: copy its log or its stages, hand the failed stages to an agent,
/// and queue only the failed jobs again.
/// </summary>
internal static class PipelineRunActions
{
    public static async Task<RunActionOutcome> CopyLogAsync(PipelineRun run, FrameworkElement? anchor)
    {
        try
        {
            var logs = await PipelineRunData.StageLogsAsync(run, failedOnly: false, CancellationToken.None);
            if (logs.All(l => l.Text.Length == 0)) return new(false, PipelineRunDetailText.EmptyLog(run));
            var text = logs.Count == 1 && logs[0].Stage.Name.Length == 0 ? RunReport.Copy(run, logs[0].Text) : RunReport.Copy(run, logs);
            return AgentHandOff.CopyWithPreview(text, anchor) ? new(true, "Log copied.") : new(false, "The clipboard is not available.");
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "[pipelines] Copy Log failed for {Run}", run.Id);
            return new(false, $"Copy Log failed: {ex.Message}");
        }
    }

    public static async Task<RunActionOutcome> CopyStagesAsync(PipelineRun run, bool failedOnly, FrameworkElement? anchor)
    {
        try
        {
            var logs = await PipelineRunData.StageLogsAsync(run, failedOnly, CancellationToken.None);
            if (logs.Count == 0) return new(false, failedOnly ? PipelineRunDetailText.NoFailedStages : PipelineRunDetailText.NoStages);
            return AgentHandOff.CopyWithPreview(RunReport.Copy(run, logs), anchor)
                ? new(true, failedOnly ? "Failed stages copied." : "Stages copied.")
                : new(false, "The clipboard is not available.");
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "[pipelines] Copy stages failed for {Run}", run.Id);
            return new(false, $"Copy failed: {ex.Message}");
        }
    }

    public static async Task<RunActionOutcome> SendFailedStagesAsync(PipelineRun run, FrameworkElement? anchor)
    {
        try
        {
            var logs = await PipelineRunData.StageLogsAsync(run, failedOnly: true, CancellationToken.None);
            if (logs.Count == 0) return new(false, PipelineRunDetailText.NoFailedStages);
            // RunReport redacts both; off the UI thread, since a whole run's log can be long.
            var prompt = await Task.Run(() => RunReport.Prompt(run, logs, RunReport.WriteFullLog(RunReport.Copy(run, logs), run.RunId)));
            AgentHandOff.SendText(prompt, anchor);
            return new(true, "Failed stages sent to the agent.");
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "[pipelines] Send failed stages failed for {Run}", run.Id);
            return new(false, $"Send to Agent failed: {ex.Message}");
        }
    }

    /// <summary>Queue only the failed jobs. Demo mode changes nothing anywhere.</summary>
    public static async Task<RunActionOutcome> RerunFailedAsync(PipelineRun run)
    {
        var services = App.Services;
        try
        {
            var result = services.DemoMode ? PullRequestActionResult.Ok() : await CommitsAndPipelinesService.RerunFailedAsync(services.Config, run);
            if (result is null) return new(false, "Azure DevOps is not configured.");
            return new(result.Success, PipelineRunDetailText.ActionResult("Re-run failed jobs", result));
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "[pipelines] Re-run failed jobs failed for {Run}", run.Id);
            return new(false, $"Re-run failed jobs failed: {ex.Message}");
        }
    }

    public static async Task<bool> ConfirmAsync(XamlRoot root, string title, string message, string action)
    {
        var dialog = new ContentDialog
        {
            XamlRoot = root,
            Title = title,
            Content = new TextBlock { Text = message, TextWrapping = TextWrapping.Wrap },
            PrimaryButtonText = action,
            CloseButtonText = "Keep",
            DefaultButton = ContentDialogButton.Close,
            Style = (Style)Application.Current.Resources["DefaultContentDialogStyle"],
        };
        return await dialog.ShowAsync() == ContentDialogResult.Primary;
    }

    /// <summary>A failure shown where there is no status line of its own.</summary>
    public static async Task ShowFailureAsync(XamlRoot root, string message)
    {
        var dialog = new ContentDialog
        {
            XamlRoot = root,
            Title = "That did not work",
            Content = new TextBlock { Text = message, TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true },
            CloseButtonText = "Close",
            Style = (Style)Application.Current.Resources["DefaultContentDialogStyle"],
        };
        await dialog.ShowAsync();
    }
}
