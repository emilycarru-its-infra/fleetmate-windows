using System.Globalization;
using FleetMate.Core.Models.Tickets;

namespace FleetMate.Core.Services.Tickets;

/// <summary>
/// The Tasks section of the ticket detail, with no UI behind it. It never
/// changes anything on its own: every change is the operator's explicit Save,
/// Complete, Add, Edit, Delete or Apply, sent once through
/// <see cref="TicketTaskController"/>. After anything was sent — whatever the
/// outcome — <see cref="TasksChanged"/> asks the page to read the ticket, its
/// feed, its workflow and these tasks again before anything can be sent
/// again, because a completed workflow task can advance the workflow and a
/// failed request can still have been applied.
/// </summary>
public sealed class TicketTasksPanelModel
{
    /// <summary>Reads a ticket's task-template list (TeamDynamix's own page); throws when it cannot.</summary>
    public delegate Task<IReadOnlyList<TaskTemplateChoice>> TemplateLoader(int ticketId, CancellationToken ct);

    private readonly TicketTaskController _controller;
    private readonly TemplateLoader? _templates;
    private int? _selectedTaskId;
    private long _feedVersion;

    public TicketTasksPanelModel(ITicketTaskApi api, TemplateLoader? templates = null)
    {
        _controller = new TicketTaskController(api);
        _templates = templates;
    }

    /// <summary>Anything shown changed; redraw.</summary>
    public event Action? Changed;

    /// <summary>A change was sent (or the loaded tasks were found stale); the page reloads everything.</summary>
    public event Action<TicketTaskSubmitOutcome>? TasksChanged;

    /// <summary>
    /// Asks the person to confirm: a title, the sentence, and whether it is
    /// destructive. True to go on. The view's dialog defaults to the safe button.
    /// </summary>
    public Func<string, string, bool, Task<bool>>? Confirm { get; set; }

    // MARK: - State for the view

    public int? TicketId { get; private set; }
    public bool IsLoading { get; private set; }
    public bool IsSubmitting { get; private set; }
    public bool IsBusy => IsLoading || IsSubmitting || _controller.IsSubmitting;

    /// <summary>The section is shown: it is for a ticket as soon as one is opened.</summary>
    public bool IsVisible => TicketId != null;

    public string Header { get; private set; } = "Tasks";
    public IReadOnlyList<TicketTaskItem> Items { get; private set; } = Array.Empty<TicketTaskItem>();
    public string? Message { get; private set; }
    public TicketPanelResult? Result { get; private set; }

    public int? SelectedTaskId => _selectedTaskId;
    public TicketTaskDetail? Detail { get; private set; }

    /// <summary>Progress typed for the update, kept as text so a half-typed number is not lost.</summary>
    public string PercentText { get; set; } = "0";

    public string UpdateComment { get; set; } = "";
    public bool UpdatePrivate { get; set; }

    public string FeedHeader { get; private set; } = "Activity";
    public string? FeedMessage { get; private set; }
    public bool IsFeedLoading { get; private set; }
    public IReadOnlyList<TaskFeedItem> Feed { get; private set; } = Array.Empty<TaskFeedItem>();

    /// <summary>The controller, for the editor and the apply dialog, which send through it.</summary>
    public TicketTaskController Controller => _controller;

    // MARK: - What can be pressed

    private bool IsLoadedForTicket => _controller.Current is { Phase: TicketTasksPhase.Loaded } current && current.TicketId == TicketId;

    private TdxTicketTask? SelectedTask() =>
        _controller.Current is { Phase: TicketTasksPhase.Loaded } current && current.TicketId == TicketId && _selectedTaskId is int id
            ? current.Find(id)
            : null;

    public bool CanRefresh => !IsBusy;
    public bool CanAdd => !IsBusy && IsLoadedForTicket;
    public bool CanApplyTemplate => !IsBusy && IsLoadedForTicket && _templates != null;
    public bool CanSelect => !IsSubmitting;
    private bool CanAct => !IsBusy && IsLoadedForTicket && SelectedTask() != null;

    /// <summary>A task waiting on its predecessor takes a comment, not progress.</summary>
    private bool CanProgress => CanAct && TicketTaskController.WaitingOnPredecessor(SelectedTask()!) == null;

    public bool CanSave => CanAct;
    public bool CanComplete => CanProgress;
    public bool CanEditSelected => CanAct;
    public bool CanDeleteSelected => CanAct;
    public bool IsProgressEditable => CanProgress;
    public bool IsCommentEditable => !IsSubmitting;

    // MARK: - Loading

    /// <summary>Hide the section and drop whatever ticket it showed.</summary>
    public void Clear()
    {
        _controller.Clear();
        TicketId = null;
        _selectedTaskId = null;
        IsLoading = false;
        _feedVersion++;
        Items = Array.Empty<TicketTaskItem>();
        Detail = null;
        Result = null;
        Raise();
    }

    /// <summary>Load (or reload) the tasks of <paramref name="ticketId"/>. A load overtaken by another ticket is dropped.</summary>
    public async Task LoadAsync(int ticketId)
    {
        if (TicketId != ticketId)
        {
            // A selection, a half-written update and the last result belong
            // to the ticket they were made on.
            _selectedTaskId = null;
            ResetUpdate();
            Result = null;
            Items = Array.Empty<TicketTaskItem>();
            Detail = null;
            Header = "Tasks";
        }
        TicketId = ticketId;

        // While the tasks load, what is on screen may already be gone, so
        // nothing on it can be sent.
        IsLoading = true;
        Raise();

        var snapshot = await _controller.LoadAsync(ticketId);
        if (snapshot == null || TicketId != ticketId) return;

        IsLoading = false;
        Render(snapshot);
        Raise();
    }

    private void Render(TicketTasksSnapshot snapshot)
    {
        if (snapshot.Phase == TicketTasksPhase.Failed)
        {
            Header = "Tasks · unavailable";
            Items = Array.Empty<TicketTaskItem>();
            Detail = null;
            Message = snapshot.Error ?? "The tasks could not be read.";
            return;
        }

        var tasks = snapshot.Tasks;
        Header = tasks.Count == 0 ? "Tasks · none" : $"Tasks · {TicketTaskFormat.Summary(tasks)}";
        Items = tasks.Select(t => new TicketTaskItem(t)).ToList();
        Message = Items.Count == 0 ? "No tasks on this ticket." : null;

        var keep = Items.FirstOrDefault(r => r.Id == _selectedTaskId);
        if (keep == null) _selectedTaskId = null;
        ShowDetail(keep?.Task, freshForm: true);
    }

    /// <summary>Pick a task (or none). An update typed for one task never follows the selection to another.</summary>
    public void Select(int? taskId)
    {
        if (taskId == _selectedTaskId) return;
        _selectedTaskId = taskId;
        ResetUpdate();
        ShowDetail(Items.FirstOrDefault(r => r.Id == taskId)?.Task, freshForm: true);
        Raise();
    }

    private void ResetUpdate()
    {
        UpdateComment = "";
        UpdatePrivate = false;
    }

    private void ShowDetail(TdxTicketTask? task, bool freshForm)
    {
        _feedVersion++;
        Feed = Array.Empty<TaskFeedItem>();
        FeedMessage = null;
        FeedHeader = "Activity";
        if (task == null)
        {
            Detail = null;
            return;
        }
        Detail = new TicketTaskDetail(task);
        if (freshForm) SetPercent(task.PercentComplete);
        _ = LoadFeedAsync(task.Id);
    }

    private async Task LoadFeedAsync(int taskId)
    {
        if (TicketId is not int ticketId) return;
        var version = _feedVersion;
        IsFeedLoading = true;
        Raise();

        var result = await _controller.LoadFeedAsync(ticketId, taskId);
        if (version != _feedVersion || _selectedTaskId != taskId) return;

        IsFeedLoading = false;
        if (result is not { } loaded)
        {
            Raise();
            return;
        }
        if (loaded.Error != null)
        {
            FeedMessage = loaded.Error;
            Raise();
            return;
        }
        var rows = loaded.Feed.Select(TaskFeedItem.From).ToList();
        Feed = rows;
        FeedHeader = rows.Count == 0 ? "Activity" : $"Activity · {rows.Count}";
        FeedMessage = rows.Count == 0 ? "No activity on this task yet." : null;
        Raise();
    }

    public Task RefreshAsync() => TicketId is int id ? LoadAsync(id) : Task.CompletedTask;

    // MARK: - Progress

    public void SetPercent(int percent) =>
        PercentText = Math.Clamp(percent, 0, 100).ToString(CultureInfo.InvariantCulture);

    /// <summary>
    /// Save the typed progress and comment. False when the progress is not a
    /// whole number from 0 to 100 (the result says so; the view focuses the box).
    /// Setting 100% on an incomplete task asks first, as Complete does.
    /// </summary>
    public async Task<bool> SaveProgressAsync()
    {
        if (IsBusy || SelectedTask() is not { } task || TicketId is not int ticketId) return true;
        if (!TicketTaskInput.TryReadPercent(PercentText, out var percent))
        {
            Result = new TicketPanelResult("Progress must be a whole number from 0 to 100.", TicketResultKind.Neutral);
            Raise();
            return false;
        }
        if (percent == 100 && !task.IsComplete && !await AskAsync("Complete task", TicketTaskInput.CompletePrompt(task, ticketId), destructive: false))
            return true;
        await SubmitAsync(() => _controller.UpdateProgressAsync(ticketId, task.Id, percent, TdxComposerBody.HtmlFromDraft(UpdateComment), UpdatePrivate, isRichHtml: true));
        return true;
    }

    public async Task CompleteAsync()
    {
        if (IsBusy || SelectedTask() is not { } task || TicketId is not int ticketId) return;
        if (!await AskAsync("Complete task", TicketTaskInput.CompletePrompt(task, ticketId), destructive: false)) return;
        SetPercent(100);
        Raise();
        await SubmitAsync(() => _controller.CompleteAsync(ticketId, task.Id, TdxComposerBody.HtmlFromDraft(UpdateComment), UpdatePrivate, isRichHtml: true));
    }

    /// <summary>Delete the selected standard task, after a confirmation that defaults to No.</summary>
    public async Task DeleteSelectedAsync()
    {
        if (IsBusy || SelectedTask() is not { IsStandard: true } task || TicketId is not int ticketId) return;
        if (!await AskAsync("Delete task", TicketTaskInput.DeletePrompt(task, ticketId), destructive: true)) return;
        await SubmitAsync(() => _controller.DeleteAsync(ticketId, task.Id));
    }

    // No way to ask means no way to agree: nothing is sent.
    private async Task<bool> AskAsync(string title, string message, bool destructive) =>
        Confirm != null && await Confirm(title, message, destructive);

    // MARK: - Add, edit, apply

    /// <summary>An editor to add a task, or null when the tasks on screen are not loaded.</summary>
    public TicketTaskEditorModel? BeginAdd() =>
        !IsBusy && IsLoadedForTicket && TicketId is int ticketId ? new TicketTaskEditorModel(_controller, ticketId, null) : null;

    /// <summary>An editor for the selected standard task, or null.</summary>
    public TicketTaskEditorModel? BeginEdit() =>
        !IsBusy && SelectedTask() is { IsStandard: true } task && TicketId is int ticketId
            ? new TicketTaskEditorModel(_controller, ticketId, task)
            : null;

    /// <summary>The apply-template dialog's model, or null when templates cannot be read or the tasks are not loaded.</summary>
    public ApplyTaskTemplateModel? BeginApplyTemplate()
    {
        if (IsBusy || !IsLoadedForTicket || TicketId is not int ticketId || _templates == null) return null;
        var templates = _templates;
        return new ApplyTaskTemplateModel(_controller, ticketId, ct => templates(ticketId, ct));
    }

    // MARK: - Sending

    private async Task SubmitAsync(Func<Task<TicketTaskSubmitOutcome>> send)
    {
        IsSubmitting = true;
        Result = null;
        Raise();
        TicketTaskSubmitOutcome outcome;
        try
        {
            outcome = await send();
        }
        finally
        {
            IsSubmitting = false;
            Raise();
        }
        Report(outcome);
    }

    /// <summary>
    /// Show what happened and, when anything may have changed (or the tasks
    /// on screen were found stale), have the page reload everything. Nothing
    /// is retried automatically. The editor and apply dialogs report here too.
    /// </summary>
    public void Report(TicketTaskSubmitOutcome outcome)
    {
        var mustReload = outcome.WasSent || _controller.Current == null;
        if (TicketId == outcome.TicketId)
        {
            Result = new TicketPanelResult(outcome.Message, outcome.Status switch
            {
                TicketTaskSubmitStatus.Succeeded => TicketResultKind.Success,
                TicketTaskSubmitStatus.NotSent => TicketResultKind.Neutral,
                _ => TicketResultKind.Failure,
            });
            // A sent update is done with; one that failed keeps its comment
            // so it can be resent after the refresh, if it should be.
            if (outcome.Succeeded) UpdateComment = "";
        }
        Raise();
        if (mustReload) TasksChanged?.Invoke(outcome);
    }

    private void Raise() => Changed?.Invoke();
}
