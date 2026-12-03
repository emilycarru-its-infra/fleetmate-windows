using FleetMate.Core.Models.Tickets;
using FleetMate.Core.Services.Tickets;
using FleetMate.WinUI.Pages.Tickets;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace FleetMate.WinUI.Pages;

/// <summary>
/// The Workflow and Tasks sections of the open ticket: the models over the
/// shared Core services (or the demo fixtures), and the dialogs they open.
/// Confirmation for anything destructive (restart or change a workflow,
/// delete a task, complete a task) is a dialog whose default is Cancel.
/// </summary>
public sealed partial class TicketsPage
{
    /// <summary>Build the sections' models and give them to the detail pane.</summary>
    private void AttachWorkflowTasks()
    {
        TicketWorkflowPanelModel workflow;
        TicketTasksPanelModel tasks;
        if (ViewModel.IsDemo)
        {
            workflow = new TicketWorkflowPanelModel(DemoTicketWorkflow.Instance, DemoTicketWorkflow.Instance, DemoTicketWorkflow.Instance);
            tasks = new TicketTasksPanelModel(DemoTicketTasks.Instance, (_, _) => Task.FromResult(DemoTicketTasks.Templates));
        }
        else if (ViewModel.Tdx is { } tdx)
        {
            var config = App.Services.Config?.Tdx;
            // The workflow list for Change Workflow is TeamDynamix's own picker
            // page, read in the signed-in web session; without a web address
            // there is none, and Change is not offered.
            var catalog = config != null && TdxWorkflowPicker.PageUrl(config, 1) != null
                ? TicketWebCatalogs.WorkflowList(config, DispatcherQueue)
                : null;
            workflow = new TicketWorkflowPanelModel(tdx, tdx, catalog);
            tasks = new TicketTasksPanelModel(tdx.Tasks, (ticketId, ct) => TicketWebCatalogs.TaskTemplates(
                config ?? throw new TdxTicketTaskException("TeamDynamix is not configured."), ticketId, ct));
        }
        else
        {
            return;
        }

        workflow.ConfirmChange = ConfirmWorkflowChangeAsync;
        tasks.Confirm = ConfirmTaskAsync;
        Detail.AttachWorkflowTasks(workflow, tasks);
        WorkflowPanel.Model = workflow;
        TasksPanel.Model = tasks;
        TasksPanel.Add += () => _ = ShowTaskEditorAsync(add: true);
        TasksPanel.Edit += () => _ = ShowTaskEditorAsync(add: false);
        TasksPanel.ApplyTemplate += () => _ = ShowApplyTemplateAsync();
    }

    /// <summary>Restart, replace or assign: the sentence names the workflow and the default is Cancel.</summary>
    private async Task<bool> ConfirmWorkflowChangeAsync(TicketWorkflowChangeRequest request)
    {
        var dialog = new ContentDialog
        {
            XamlRoot = XamlRoot,
            Title = request.Title,
            Content = new TextBlock { Text = request.ConfirmationText(), TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true },
            PrimaryButtonText = request.Title,
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Close,
        };
        return await dialog.ShowAsync() == ContentDialogResult.Primary;
    }

    private async Task<bool> ConfirmTaskAsync(string title, string message, bool destructive)
    {
        var dialog = new ContentDialog
        {
            XamlRoot = XamlRoot,
            Title = title,
            Content = new TextBlock { Text = message, TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true },
            PrimaryButtonText = destructive ? "Delete" : "Complete",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Close,
        };
        return await dialog.ShowAsync() == ContentDialogResult.Primary;
    }

    private async Task ShowTaskEditorAsync(bool add)
    {
        if (Detail.Tasks is not { } tasks) return;
        var model = add ? tasks.BeginAdd() : tasks.BeginEdit();
        if (model == null) return;
        var dialog = new TicketTaskEditorDialog(model) { XamlRoot = XamlRoot };
        await dialog.ShowAsync();
        if (model.Outcome is { } outcome) tasks.Report(outcome);
    }

    private async Task ShowApplyTemplateAsync()
    {
        if (Detail.Tasks is not { } tasks) return;
        var model = tasks.BeginApplyTemplate();
        if (model == null) return;
        var dialog = new ApplyTaskTemplateDialog(model) { XamlRoot = XamlRoot };
        await dialog.ShowAsync();
        if (model.Outcome is { } outcome) tasks.Report(outcome);
    }

    /// <summary>The list menu's Restart and Change: open the ticket and ask for the change once its workflow is on screen.</summary>
    private async Task RequestWorkflowChangeAsync(TdxTicket ticket, TicketWorkflowChangeKind kind)
    {
        if (Detail.Workflow is not { } workflow) return;
        workflow.RequestChange(ticket.Id, kind);
        if (Detail.Ticket?.Id != ticket.Id) await OpenTicketAsync(ticket);
    }
}
