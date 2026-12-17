using FleetMate.Core.Models.Tickets;

namespace FleetMate.Core.Services.Tickets;

/// <summary>How a section's last result reads: done, refused or failed, or just information.</summary>
public enum TicketResultKind
{
    Success,
    Failure,
    Neutral,
}

/// <summary>What a Workflow or Tasks section last did, to say once under its buttons.</summary>
public sealed record TicketPanelResult(string Text, TicketResultKind Kind)
{
    public bool IsError => Kind == TicketResultKind.Failure;
}

/// <summary>
/// The Workflow section of the ticket detail, with no UI behind it: what it
/// shows, what can be pressed and in what order things may happen. A view
/// reads the properties, redraws on <see cref="Changed"/> and calls the
/// methods; confirmation is asked through <see cref="ConfirmChange"/>, so a
/// view puts up its own dialog.
///
/// Reassigning a step is not offered: TeamDynamix reserves it for admin
/// service accounts, and this acts only as the signed-in user. Restart and
/// Change capture the ticket and the workflow on screen when chosen, ask for
/// confirmation (the view's dialog must default to Cancel), and hand the rest
/// to <see cref="TicketWorkflowAssignmentController"/>, which checks the live
/// workflow again before it sends anything. Whatever the outcome of anything
/// sent, <see cref="ActionFinished"/> or <see cref="ChangeFinished"/> asks the
/// page to read the ticket and the workflow again; nothing is ever resent.
/// </summary>
public sealed class TicketWorkflowPanelModel
{
    private readonly TicketWorkflowController _controller;
    private readonly TicketWorkflowAssignmentController? _assignment;
    private WorkflowActionItem? _pending;
    private TicketWorkflowSnapshot? _changeBasis;
    private (int TicketId, TicketWorkflowChangeKind Kind)? _queued;
    private long _changeGeneration;

    public TicketWorkflowPanelModel(ITicketWorkflowApi api, ITicketWorkflowAssignmentApi? assignment = null, ITicketWorkflowCatalog? catalog = null)
    {
        _controller = new TicketWorkflowController(api);
        _assignment = assignment == null ? null : new TicketWorkflowAssignmentController(assignment, catalog);
    }

    /// <summary>Anything shown changed; redraw.</summary>
    public event Action? Changed;

    /// <summary>A queued Restart or Change (from the ticket list) is about to start; open the section.</summary>
    public event Action? ExpandRequested;

    /// <summary>An action was attempted; the page reloads the ticket, its feed and this section.</summary>
    public event Action<TicketWorkflowSubmitOutcome>? ActionFinished;

    /// <summary>A restart or change was attempted or found the workflow had moved.</summary>
    public event Action<TicketWorkflowChangeOutcome>? ChangeFinished;

    /// <summary>
    /// Asks the person to confirm a restart or change; true to go on. The view
    /// shows it in a native dialog whose default button is Cancel.
    /// </summary>
    public Func<TicketWorkflowChangeRequest, Task<bool>>? ConfirmChange { get; set; }

    // MARK: - State for the view

    public int? TicketId { get; private set; }
    public bool IsLoading { get; private set; }
    public bool IsSubmitting { get; private set; }

    /// <summary>The workflow list is read for Change, or a change is checked and sent.</summary>
    public bool IsManaging { get; private set; }

    public bool IsBusy => IsLoading || IsSubmitting || IsManaging;

    /// <summary>The section shows at all: most tickets have no workflow, and then it stays away.</summary>
    public bool IsVisible { get; private set; }

    /// <summary>Beside "Workflow" in the header: the name and state, or "None" or "Could not load".</summary>
    public string Summary { get; private set; } = "";

    public bool HasWorkflow { get; private set; }
    public string WorkflowName { get; private set; } = "";
    public string WorkflowStatus { get; private set; } = "";
    public string? WorkflowDescription { get; private set; }
    public IReadOnlyList<WorkflowStepItem> Steps { get; private set; } = Array.Empty<WorkflowStepItem>();

    /// <summary>A sentence under the buttons when there is nothing to draw: no workflow, none active, complete, or a failure.</summary>
    public string? Message { get; private set; }

    public TicketPanelResult? Result { get; private set; }

    /// <summary>A one-click action on its way to TeamDynamix.</summary>
    public string? SendingText { get; private set; }

    public bool IsConfirmOpen { get; private set; }
    public string ConfirmPrompt { get; private set; } = "";
    public string? ConfirmDetail { get; private set; }
    public string ConfirmButtonLabel { get; private set; } = "Confirm";

    /// <summary>Comments typed for the action being confirmed; kept across a failed attempt so a retry needs no retyping.</summary>
    public string ConfirmComments { get; set; } = "";

    public bool IsChangeOpen { get; private set; }
    public string ChangePrompt { get; private set; } = "";
    public string? ChangeNote { get; private set; }
    public IReadOnlyList<TdxWorkflowChoice> Choices { get; private set; } = Array.Empty<TdxWorkflowChoice>();
    public TdxWorkflowChoice? SelectedChoice { get; set; }

    // MARK: - What can be pressed

    private TicketWorkflowSnapshot? Current => _controller.Current;

    /// <summary>Whether a workflow list is available at all, so Change can be offered.</summary>
    public bool CanChangeAtAll => _assignment is { CanChange: true };

    /// <summary>The loaded snapshot a restart can be made against, or null.</summary>
    private TicketWorkflowSnapshot? RestartBasis() =>
        CanChangeAtAll && Current is { Phase: TicketWorkflowPhase.Loaded, Workflow.WorkflowConfigurationId: > 0 } snapshot
        && snapshot.TicketId == TicketId && _controller.IsCurrent(snapshot)
            ? snapshot
            : null;

    /// <summary>The snapshot a change or first assignment can be made against, or null.</summary>
    private TicketWorkflowSnapshot? ChangeBasis() =>
        CanChangeAtAll && Current is { Phase: TicketWorkflowPhase.Loaded or TicketWorkflowPhase.None } snapshot
        && snapshot.TicketId == TicketId && _controller.IsCurrent(snapshot)
            ? snapshot
            : null;

    public bool CanRefresh => !IsBusy;
    public bool CanRestart => !IsBusy && RestartBasis() != null;
    public bool CanChange => !IsBusy && ChangeBasis() != null;

    /// <summary>"Assign Workflow…" for a ticket with none, otherwise "Change Workflow…".</summary>
    public string ChangeLabel => ChangeBasis() is { Phase: TicketWorkflowPhase.None } ? "Assign Workflow…" : "Change Workflow…";

    /// <summary>The action buttons and the step list can be used.</summary>
    public bool CanPressActions => !IsBusy;

    /// <summary>Confirm only while a live choice is pending; a spent confirmation stays readable but cannot be sent.</summary>
    public bool CanConfirm => !IsBusy && _pending != null;

    public bool CanEditComments => !IsBusy && _pending != null;
    public bool CanCancelConfirm => !IsSubmitting;
    public bool CanPickWorkflow => !IsBusy && _changeBasis != null;
    public bool CanContinueChange => !IsBusy && _changeBasis != null && SelectedChoice != null;
    public bool CanCancelChange => !IsSubmitting;

    // MARK: - Loading

    /// <summary>Hide the section and drop whatever ticket it showed.</summary>
    public void Clear()
    {
        _controller.Clear();
        TicketId = null;
        IsLoading = false;
        _queued = null;
        HideConfirmCore();
        HideChangeCore();
        Result = null;
        IsVisible = false;
        Raise();
    }

    /// <summary>
    /// Load (or reload) the workflow of <paramref name="ticketId"/>. A load
    /// overtaken by another ticket is dropped rather than drawn.
    /// </summary>
    public async Task LoadAsync(int ticketId)
    {
        if (TicketId != ticketId)
        {
            // A confirmation, its comments and the last result belong to the
            // ticket they were made on.
            HideConfirmCore();
            HideChangeCore();
            if (_queued is { } queued && queued.TicketId != ticketId) _queued = null;
            Summary = "";
            Result = null;
            Steps = Array.Empty<WorkflowStepItem>();
            HasWorkflow = false;
            WorkflowDescription = null;
            IsVisible = false;
        }
        TicketId = ticketId;

        // While actions load, the buttons on screen describe a workflow that
        // may already be gone, so none of them can be pressed.
        IsLoading = true;
        Raise();

        var snapshot = await _controller.LoadAsync(ticketId);
        if (snapshot == null || TicketId != ticketId) return;

        IsLoading = false;
        Render(snapshot);
        Raise();
        RunQueued();
    }

    private void Render(TicketWorkflowSnapshot snapshot)
    {
        switch (snapshot.Phase)
        {
            case TicketWorkflowPhase.None:
                HideConfirmCore();
                // Most tickets have no workflow. The section stays only when one
                // could be assigned, and then collapsed, saying "None".
                if (!CanChangeAtAll)
                {
                    IsVisible = false;
                    return;
                }
                IsVisible = true;
                HasWorkflow = false;
                WorkflowDescription = null;
                Steps = Array.Empty<WorkflowStepItem>();
                Summary = "None";
                Message = "This ticket has no workflow.";
                return;

            case TicketWorkflowPhase.Failed:
                IsVisible = true;
                Summary = "Could not load";
                HasWorkflow = false;
                WorkflowDescription = null;
                Steps = Array.Empty<WorkflowStepItem>();
                HideConfirmCore();
                Message = snapshot.Error ?? "Could not read the workflow.";
                return;
        }

        var workflow = snapshot.Workflow!;
        IsVisible = true;
        HasWorkflow = true;
        WorkflowName = string.IsNullOrWhiteSpace(workflow.Name) ? "Workflow" : workflow.Name;
        WorkflowStatus = workflow.StatusLabel;
        Summary = $"{WorkflowName} · {workflow.StatusLabel}";
        WorkflowDescription = string.IsNullOrWhiteSpace(workflow.Description) ? null : workflow.Description;

        var rows = TicketWorkflowRows.From(snapshot);
        Steps = rows;
        Message = rows.Count == 0
            ? (workflow.IsComplete ? "The workflow is complete." : "No step is active right now.")
            : null;

        // A pending confirmation survives a refresh only if its action is still offered.
        if (_pending is { } pending && !rows.SelectMany(r => r.Actions).Contains(pending))
            HideConfirmCore();
    }

    /// <summary>Read the workflow again.</summary>
    public async Task RefreshAsync()
    {
        if (TicketId is int id) await LoadAsync(id);
    }

    // MARK: - Step actions

    /// <summary>The action, if it may be used right now: not busy, and still one the loaded workflow offers.</summary>
    private bool IsUsable(WorkflowActionItem action) =>
        !IsBusy && action.TicketId == TicketId
        && Current is { Phase: TicketWorkflowPhase.Loaded } current && current.TicketId == action.TicketId;

    /// <summary>One click: the action goes straight to TeamDynamix, with no comments.</summary>
    public async Task PerformAsync(WorkflowActionItem action)
    {
        if (!IsUsable(action)) return;
        HideConfirmCore();
        await SubmitAsync(action, comments: null, fromConfirm: false);
    }

    /// <summary>The right-click path: ask for the action with a comment first.</summary>
    public void BeginWithComment(WorkflowActionItem action)
    {
        if (!IsUsable(action)) return;

        // Comments from an earlier attempt on this ticket are kept, so a retry
        // after a failure does not mean retyping them; anything else starts empty.
        var keepComments = IsConfirmOpen && _pending == null;

        _pending = action;
        Result = null;
        ConfirmPrompt = $"{action.Name} “{action.StepName}” on ticket #{action.TicketId}?";
        ConfirmDetail = action.Tooltip;
        ConfirmButtonLabel = action.Name;
        if (!keepComments) ConfirmComments = "";
        IsConfirmOpen = true;
        Raise();
    }

    public void CancelConfirm()
    {
        HideConfirmCore();
        Raise();
    }

    public async Task ConfirmAsync()
    {
        if (_pending is not { } action || IsBusy) return;
        await SubmitAsync(action, TdxComposerBody.PlainTextFromDraft(ConfirmComments), fromConfirm: true);
    }

    /// <summary>
    /// Send <paramref name="action"/>. Whatever the outcome, the loaded actions
    /// are spent and the page reloads the workflow before any can be offered
    /// again: a failure may still have been applied, so nothing is resent.
    /// </summary>
    private async Task SubmitAsync(WorkflowActionItem action, string? comments, bool fromConfirm)
    {
        if (IsBusy) return;

        // The choice is used up the moment it is sent; it is never sendable twice.
        _pending = null;
        IsSubmitting = true;
        Result = null;
        if (!fromConfirm) SendingText = $"{action.Name} “{action.StepName}”…";
        Raise();
        TicketWorkflowSubmitOutcome outcome;
        try
        {
            outcome = await _controller.SubmitAsync(action.TicketId, action.StepId, action.ActionId, comments);
        }
        finally
        {
            IsSubmitting = false;
            SendingText = null;
        }

        if (TicketId == outcome.TicketId)
        {
            if (outcome.Succeeded || !fromConfirm)
            {
                HideConfirmCore();
                SetResult(outcome.Succeeded || outcome.Status == TicketWorkflowSubmitStatus.NotSent
                    ? outcome.Message
                    : $"{action.Name} “{action.StepName}” may not have gone through: {outcome.Message} "
                      + "The workflow is being refreshed; check it before trying again.",
                    isError: !outcome.Succeeded);
            }
            else
            {
                // The confirmation stays on screen, spent: the message and the
                // comments remain readable, but a retry needs the refreshed
                // workflow and a fresh choice — the failed request may still
                // have been applied.
                ConfirmPrompt = $"{action.Name} “{action.StepName}” was not confirmed.";
                ConfirmDetail = "The workflow is being refreshed. Right-click an action and choose it with a comment to retry; your comments are kept.";
                SetResult(outcome.Message, isError: true);
            }
        }
        Raise();

        ActionFinished?.Invoke(outcome);
    }

    // MARK: - Restart and Change

    /// <summary>
    /// Restart or change the workflow of <paramref name="ticketId"/>, from the
    /// ticket list's menu: at once when its workflow is on screen, otherwise
    /// as soon as it has loaded.
    /// </summary>
    public void RequestChange(int ticketId, TicketWorkflowChangeKind kind)
    {
        _queued = (ticketId, kind);
        if (TicketId == ticketId && !IsLoading) RunQueued();
    }

    private void RunQueued()
    {
        if (_queued is not { } queued || queued.TicketId != TicketId) return;
        _queued = null;
        IsVisible = true;
        ExpandRequested?.Invoke();
        if (queued.Kind == TicketWorkflowChangeKind.Restart) _ = BeginRestartAsync();
        else _ = BeginChangeAsync();
    }

    public async Task BeginRestartAsync()
    {
        if (IsBusy || TicketId is not int ticketId) return;
        ExpandRequested?.Invoke();
        HideChangeCore();

        var basis = RestartBasis();
        var (request, reason) = TicketWorkflowChangeRequest.Restart(ticketId, basis?.Workflow);
        if (basis == null || request == null)
        {
            SetResult(reason ?? "The workflow cannot be restarted until it has loaded.", isError: true);
            Raise();
            return;
        }
        await ConfirmAndSubmitAsync(request, basis);
    }

    /// <summary>Opens the picker for Change (or Assign): reads the workflows TeamDynamix offers, fresh each time.</summary>
    public async Task BeginChangeAsync()
    {
        if (IsBusy || _assignment == null || ChangeBasis() is not { } basis) return;
        ExpandRequested?.Invoke();
        HideConfirmCore();
        HideChangeCore();
        var generation = ++_changeGeneration;

        var current = basis.Workflow;
        Result = null;
        ChangePrompt = current == null
            ? $"Assign a workflow to ticket #{basis.TicketId}"
            : $"Replace “{TicketWorkflowExpectation.DisplayName(current)}” on ticket #{basis.TicketId}";
        ChangeNote = "Reading the workflows TeamDynamix offers for this ticket…";
        IsChangeOpen = true;

        IReadOnlyList<TdxWorkflowChoice>? choices = null;
        string? error = null;
        IsManaging = true;
        Raise();
        try
        {
            choices = await _assignment.GetChoicesAsync(basis.TicketId, current);
        }
        catch (Exception ex)
        {
            error = ex is TdxWorkflowException ? ex.Message : "The workflow list could not be read from TeamDynamix.";
        }
        finally
        {
            IsManaging = false;
        }

        // Closed, another ticket opened, or the workflow reloaded meanwhile:
        // this list belongs to none of them.
        if (generation != _changeGeneration || TicketId != basis.TicketId || !_controller.IsCurrent(basis))
        {
            if (generation == _changeGeneration) HideChangeCore();
            Raise();
            return;
        }

        if (choices == null)
            ChangeNote = error;
        else if (choices.Count == 0)
            ChangeNote = "TeamDynamix offers no other workflow for this ticket.";
        else
        {
            _changeBasis = basis;
            Choices = choices;
            ChangeNote = current == null
                ? "Choose the workflow to assign."
                : "Choose the workflow to put on the ticket in place of the current one.";
        }
        Raise();
    }

    public void CancelChange()
    {
        HideChangeCore();
        Raise();
    }

    /// <summary>The choice in the picker changed; re-evaluates Continue.</summary>
    public void Select(TdxWorkflowChoice? choice)
    {
        SelectedChoice = choice;
        Raise();
    }

    /// <summary>Continue only opens the confirmation; nothing is sent before it is answered.</summary>
    public async Task ContinueChangeAsync()
    {
        if (IsBusy || _changeBasis is not { } basis || SelectedChoice is not { } choice) return;
        var (request, reason) = TicketWorkflowChangeRequest.Change(basis.TicketId, basis.Workflow, choice);
        if (request == null)
        {
            ChangeNote = reason;
            Raise();
            return;
        }
        await ConfirmAndSubmitAsync(request, basis);
    }

    /// <summary>
    /// Confirm <paramref name="request"/> and send it only if the ticket and
    /// the workflow on screen are still the ones it was made from.
    /// </summary>
    private async Task ConfirmAndSubmitAsync(TicketWorkflowChangeRequest request, TicketWorkflowSnapshot basis)
    {
        if (_assignment == null) return;
        HideConfirmCore();
        Raise();

        // No way to ask means no way to agree: nothing is sent.
        if (ConfirmChange == null || !await ConfirmChange(request)) return;

        // The dialog may have stayed open while the workflow reloaded or the
        // operator's selection moved; what they confirmed is no longer on screen.
        if (IsBusy || TicketId != request.TicketId || !_controller.IsCurrent(basis))
        {
            if (TicketId == request.TicketId)
            {
                SetResult("The workflow changed while the confirmation was open, so nothing was sent. Review it and try again.", isError: true);
                Raise();
            }
            return;
        }

        IsManaging = true;
        Raise();
        TicketWorkflowChangeOutcome outcome;
        try
        {
            outcome = await _assignment.SubmitAsync(request);
        }
        finally
        {
            IsManaging = false;
        }

        if (TicketId == outcome.TicketId)
        {
            if (outcome.Status != TicketWorkflowChangeStatus.NotSent || outcome.WorkflowChanged) HideChangeCore();
            SetResult(outcome.Message, isError: !outcome.Succeeded);
        }
        Raise();

        ChangeFinished?.Invoke(outcome);
    }

    // MARK: - Helpers

    private void SetResult(string message, bool isError) =>
        Result = new TicketPanelResult(message, isError ? TicketResultKind.Failure : TicketResultKind.Success);

    private void HideConfirmCore()
    {
        _pending = null;
        IsConfirmOpen = false;
    }

    private void HideChangeCore()
    {
        _changeGeneration++;
        _changeBasis = null;
        IsChangeOpen = false;
        Choices = Array.Empty<TdxWorkflowChoice>();
        SelectedChoice = null;
    }

    private void Raise() => Changed?.Invoke();
}
