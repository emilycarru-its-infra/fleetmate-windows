using FleetMate.Core.Services.Tickets;

namespace FleetMate.WinUI.Pages.Tickets;

/// <summary>
/// The Workflow and Tasks sections of the open ticket. The sections' models
/// hold the state; this loads them with the ticket, clears them with it and,
/// after anything was sent, reads the ticket again, as the WPF page does. The
/// models are null where there is no service to ask.
/// </summary>
public sealed partial class TicketDetailViewModel
{
    /// <summary>The Workflow section's model, or null with no service.</summary>
    public TicketWorkflowPanelModel? Workflow { get; private set; }

    /// <summary>The Tasks section's model, or null with no service.</summary>
    public TicketTasksPanelModel? Tasks { get; private set; }

    /// <summary>Use these models for the open ticket's sections; null removes them.</summary>
    public void AttachWorkflowTasks(TicketWorkflowPanelModel? workflow, TicketTasksPanelModel? tasks)
    {
        if (Workflow != null)
        {
            Workflow.ActionFinished -= OnWorkflowActionFinished;
            Workflow.ChangeFinished -= OnWorkflowChangeFinished;
        }
        if (Tasks != null) Tasks.TasksChanged -= OnTasksChanged;
        Workflow = workflow;
        Tasks = tasks;
        if (workflow != null)
        {
            workflow.ActionFinished += OnWorkflowActionFinished;
            workflow.ChangeFinished += OnWorkflowChangeFinished;
        }
        if (tasks != null) tasks.TasksChanged += OnTasksChanged;
        OnPropertyChanged(nameof(Workflow));
        OnPropertyChanged(nameof(Tasks));
    }

    private void LoadWorkflowAndTasks(int ticketId)
    {
        _ = Workflow?.LoadAsync(ticketId);
        _ = Tasks?.LoadAsync(ticketId);
    }

    private void ClearWorkflowAndTasks()
    {
        Workflow?.Clear();
        Tasks?.Clear();
    }

    private async void OnWorkflowActionFinished(TicketWorkflowSubmitOutcome outcome) =>
        await ReloadAfterAsync(outcome.TicketId, outcome.Message, outcome.Succeeded);

    private async void OnWorkflowChangeFinished(TicketWorkflowChangeOutcome outcome)
    {
        if (outcome.RequiresReload) await ReloadAfterAsync(outcome.TicketId, outcome.Message, outcome.Succeeded);
    }

    private async void OnTasksChanged(TicketTaskSubmitOutcome outcome) =>
        await ReloadAfterAsync(outcome.TicketId, outcome.Message, outcome.Succeeded);

    /// <summary>
    /// After anything was sent, whatever came of it: the ticket, its activity
    /// (comments land there) and the sections are read again, since a failure
    /// is no proof nothing changed. An outcome for a ticket no longer open is
    /// reported here, because its section is gone. Nothing is sent again.
    /// </summary>
    private async Task ReloadAfterAsync(int ticketId, string message, bool succeeded)
    {
        if (Ticket?.Id != ticketId || _reader is not { } reader)
        {
            Report($"Ticket #{ticketId}: {message}", !succeeded);
            return;
        }
        try
        {
            await OpenAsync(reader, Ticket, fresh => Edited?.Invoke(fresh));
        }
        catch (Exception ex)
        {
            Report($"Ticket #{ticketId}: could not refresh after the change: {ex.Message}", true);
        }
    }
}
