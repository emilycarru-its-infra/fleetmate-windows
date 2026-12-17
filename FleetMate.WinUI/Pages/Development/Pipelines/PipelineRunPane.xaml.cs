using FleetMate.WinUI.Shell;
using FleetMate.Core.Development;
using FleetMate.Core.Models.Projects;
using FleetMate.Core.Services.Projects;
using FleetMate.Core.Shared;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Serilog;

namespace FleetMate.WinUI.Pages.Development.Pipelines;

/// <summary>
/// One pipeline run: status, branch, commit, requester and timing, Rerun or
/// Cancel, the approval banner, then the run's stages, jobs and steps in an
/// outline beside the selected one's log (<see cref="RunTimelineView"/>).
/// </summary>
public sealed partial class PipelineRunPane : UserControl
{
    private PipelineRun? _run;

    public PipelineRunPane()
    {
        InitializeComponent();
        AgentHandOff.AttachButton(SendToAgentButton, () => _run is { } run ? AgentContexts.PipelineRun(run) : null);
        Timeline.TimelineChanged += (_, _) =>
        {
            if (_run is { } run) RenderHeader(run);
        };
    }

    public PipelineRun? CurrentRun => _run;

    /// <summary>Raised after a rerun, a cancel or an approval answer, so the list can refresh.</summary>
    public event EventHandler? RunChanged;

    public bool IsShowing(PipelineRun run) => _run != null && PipelineRunCache.Key(_run) == PipelineRunCache.Key(run);

    /// <summary>The list has a newer copy of the run shown: redraw the header, and read the run again when its status moved.</summary>
    public void UpdateSummary(PipelineRun run)
    {
        if (!IsShowing(run)) return;
        var moved = _run?.Status != run.Status;
        _run = run;
        RenderHeader(run);
        if (moved) _ = Timeline.RefreshAsync();
    }

    /// <summary>Stop a run still loading, e.g. when Pipelines is hidden; what was shown so far stays.</summary>
    public void CancelPendingLog() => Timeline.Pause();

    /// <summary>Pipelines is shown again: pick the run back up where it left off.</summary>
    public void ResumeLog() => Timeline.Resume();

    public async Task ShowAsync(PipelineRun run)
    {
        if (!IsShowing(run)) CancelPendingLog();
        _run = run;
        ActionStatus.Visibility = Visibility.Collapsed;
        RenderHeader(run);
        _ = RefreshApprovalsAsync(run);
        await Timeline.ShowAsync(run);
    }

    private void RenderHeader(PipelineRun run)
    {
        var waiting = Approvals.Count > 0;
        TitleText.Text = DevelopmentText.RunTitle(run);
        WhereText.Text = DevelopmentText.RunSubtitle(run);
        StatusIcon.Status = run.Status;
        StatusIcon.AwaitingApproval = waiting;
        StatusText.Text = DevelopmentText.RunStatusLabel(run, waiting);
        DetailsText.Text = PipelineRunDetailText.Details(run);
        CancelButton.Visibility = DevelopmentUi.Show(PipelineRunDetailText.CanCancel(run));
        RerunButton.Visibility = DevelopmentUi.Show(PipelineRunDetailText.CanRerun(run));
        // Once the stages are read, what is offered follows what failed in them.
        var read = Timeline.Timeline.IsEmpty ? null : Timeline.Timeline;
        RerunFailedButton.Visibility = DevelopmentUi.Show(PipelineRunDetailText.CanRerunFailed(run, read));
        var failed = read?.HasFailed ?? run.Status == PipelineRunStatus.Failed;
        CopyFailedStagesButton.Visibility = SendFailedStagesButton.Visibility = DevelopmentUi.Show(failed);
        ApprovalBar.IsOpen = waiting;
        ApprovalBar.Message = waiting ? PipelineApprovalTracker.BannerText(Approvals.Count) : "";
    }

    private async void Reload_Click(object sender, RoutedEventArgs e) => await Timeline.ReloadAsync();

    // MARK: - Actions

    private void OpenInBrowser_Click(object sender, RoutedEventArgs e) => DevelopmentUi.OpenUrl(_run?.WebUrl);

    private void CopyForAgent_Click(object sender, RoutedEventArgs e)
    {
        if (_run is { } run) AgentHandOff.Copy([AgentContexts.PipelineRun(run)], sender as FrameworkElement);
    }

    private void CopyLink_Click(object sender, RoutedEventArgs e) => DevelopmentUi.Copy(_run?.WebUrl);

    private async void CopyLog_Click(object sender, RoutedEventArgs e) => await ReportAsync(run => PipelineRunActions.CopyLogAsync(run, this));

    private async void CopyFailedStages_Click(object sender, RoutedEventArgs e) =>
        await ReportAsync(run => PipelineRunActions.CopyStagesAsync(run, failedOnly: true, this));

    private async void CopyAllStages_Click(object sender, RoutedEventArgs e) =>
        await ReportAsync(run => PipelineRunActions.CopyStagesAsync(run, failedOnly: false, this));

    private async void SendFailedStages_Click(object sender, RoutedEventArgs e) =>
        await ReportAsync(run => PipelineRunActions.SendFailedStagesAsync(run, SendToAgentButton));

    /// <summary>Run an action on the run shown and say how it went on the status line, in the caution colour when it did not.</summary>
    private async Task ReportAsync(Func<PipelineRun, Task<RunActionOutcome>> act)
    {
        if (_run is not { } run) return;
        var outcome = await act(run);
        if (!IsShowing(run)) return;
        ActionStatus.Text = outcome.Message;
        ActionStatus.Foreground = DevelopmentUi.Theme(outcome.Success ? "TextFillColorSecondaryBrush" : "SystemFillColorCautionBrush");
        ActionStatus.Visibility = Visibility.Visible;
    }

    private async void RerunFailed_Click(object sender, RoutedEventArgs e)
    {
        if (_run is not { } run) return;
        if (await ConfirmAsync("Re-run failed jobs?", PipelineRunDetailText.RerunFailedPrompt(run), "Re-run Failed Jobs"))
            await RunActionAsync("Re-run failed jobs", CommitsAndPipelinesService.RerunFailedAsync);
    }

    private async void Rerun_Click(object sender, RoutedEventArgs e)
    {
        if (_run is not { } run) return;
        if (await ConfirmAsync("Rerun pipeline?", PipelineRunDetailText.RerunPrompt(run), "Rerun"))
            await RunActionAsync("Rerun", CommitsAndPipelinesService.RerunAsync);
    }

    private async void Cancel_Click(object sender, RoutedEventArgs e)
    {
        if (_run is not { } run) return;
        if (await ConfirmAsync("Cancel run?", PipelineRunDetailText.CancelPrompt(run), "Cancel Run"))
            await RunActionAsync("Cancel", CommitsAndPipelinesService.CancelAsync);
    }

    private async Task RunActionAsync(string action,
        Func<Core.Config.FleetMateConfig, PipelineRun, Task<PullRequestActionResult?>> act)
    {
        if (_run is not { } run) return;
        var services = App.Services;
        RerunButton.IsEnabled = RerunFailedButton.IsEnabled = CancelButton.IsEnabled = false;
        try
        {
            // Demo mode changes nothing anywhere.
            var result = services.DemoMode ? PullRequestActionResult.Ok() : await act(services.Config, run);
            if (result is null) return;
            ActionStatus.Text = PipelineRunDetailText.ActionResult(action, result);
            ActionStatus.Foreground = DevelopmentUi.Theme(result.Success ? "TextFillColorSecondaryBrush" : "SystemFillColorCautionBrush");
            ActionStatus.Visibility = Visibility.Visible;
            if (result.Success) RunChanged?.Invoke(this, EventArgs.Empty);
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "[pipelines] {Action} failed for {Run}", action, run.Id);
            ActionStatus.Text = $"{action} failed: {ex.Message}";
            ActionStatus.Foreground = DevelopmentUi.Theme("SystemFillColorCautionBrush");
            ActionStatus.Visibility = Visibility.Visible;
        }
        finally
        {
            RerunButton.IsEnabled = RerunFailedButton.IsEnabled = CancelButton.IsEnabled = true;
        }
    }

    private Task<bool> ConfirmAsync(string title, string message, string action) =>
        PipelineRunActions.ConfirmAsync(XamlRoot, title, message, action);

    // MARK: - Approvals

    private IReadOnlyList<PipelineApproval> Approvals =>
        _run is { } run ? App.Services.PipelineApprovals.For(run) : Array.Empty<PipelineApproval>();

    /// <summary>Redraw the badge, status and banner after the tracker changed.</summary>
    public void RefreshApprovals()
    {
        if (_run is not { } run) return;
        RenderHeader(run);
        Timeline.ReapplyApprovals();
    }

    /// <summary>Opening a run re-reads its project's approvals, so the banner is current.</summary>
    private static async Task RefreshApprovalsAsync(PipelineRun run)
    {
        var services = App.Services;
        if (services.DemoMode) return;
        try
        {
            await CommitsAndPipelinesService.RefreshApprovalsAsync(services.Config, services.PipelineApprovals, services.DevelopmentRuns, run);
        }
        catch (Exception ex)
        {
            Log.Debug(ex, "[approvals] refresh for {Run} failed", run.Id);
        }
    }

    private async void Review_Click(object sender, RoutedEventArgs e) => await ReviewApprovalAsync();

    /// <summary>Open the review for this run's pending approvals, if it has any.</summary>
    public async Task ReviewApprovalAsync()
    {
        if (_run is not { } run || Approvals.Count == 0) return;
        var dialog = new ApprovalReviewDialog(run, () => App.Services.PipelineApprovals.For(run)) { XamlRoot = XamlRoot };
        dialog.Responded += (_, _) =>
        {
            RunChanged?.Invoke(this, EventArgs.Empty);
            _ = Timeline.RefreshAsync();
        };
        await dialog.ShowAsync();
    }
}
