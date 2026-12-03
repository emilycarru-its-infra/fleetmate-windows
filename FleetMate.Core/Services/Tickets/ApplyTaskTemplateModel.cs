using FleetMate.Core.Models.Tickets;

namespace FleetMate.Core.Services.Tickets;

/// <summary>
/// Apply a task template to a ticket, with no UI behind it. The list is what
/// TeamDynamix's own Add Task Template page offers for this ticket — never an
/// ID typed in or a list kept in FleetMate — and it is read again just before
/// applying, so a template withdrawn since the dialog opened is not applied.
/// A confirmation names the template and, when removal was chosen, says the
/// existing tasks cannot be restored. Removal defaults to off.
/// </summary>
public sealed class ApplyTaskTemplateModel
{
    /// <summary>Reads the ticket's template list; throws when it cannot be read.</summary>
    public delegate Task<IReadOnlyList<TaskTemplateChoice>> CatalogLoader(CancellationToken ct);

    private readonly TicketTaskController _controller;
    private readonly int _ticketId;
    private readonly CatalogLoader _catalog;
    private CancellationTokenSource? _loadCts;

    public ApplyTaskTemplateModel(TicketTaskController controller, int ticketId, CatalogLoader catalog)
    {
        _controller = controller;
        _ticketId = ticketId;
        _catalog = catalog;
    }

    /// <summary>Anything shown changed; redraw.</summary>
    public event Action? Changed;

    /// <summary>
    /// Asks the person to confirm: a title, the sentence, and whether it is
    /// destructive (the view's default button is the safe one). True to go on.
    /// </summary>
    public Func<string, string, bool, Task<bool>>? Confirm { get; set; }

    public string WindowTitle => $"Apply Task Template · Ticket #{_ticketId}";

    /// <summary>Set once something was attempted; null when the dialog was cancelled or nothing was sent.</summary>
    public TicketTaskSubmitOutcome? Outcome { get; private set; }

    public IReadOnlyList<TaskTemplateChoice> Templates { get; private set; } = Array.Empty<TaskTemplateChoice>();
    public int? SelectedTemplateId { get; set; }
    public bool RemoveExisting { get; set; }
    public TaskTemplateStartOption StartOption { get; set; } = TicketTaskInput.StartOptions[0];

    /// <summary>How many templates are offered, or why the list could not be read.</summary>
    public string CatalogText { get; private set; } = "";

    public string Status { get; private set; } = "";
    public bool IsBusy { get; private set; }

    /// <summary>From the re-read before applying until the apply answers: it cannot be closed, because what happened must be reported.</summary>
    public bool IsApplying { get; private set; }

    public bool CanReload => !IsBusy;
    public bool CanPickTemplate => !IsBusy && Templates.Count > 0;
    public bool CanApply => !IsBusy && SelectedTemplateId != null && Templates.Any(t => t.Id == SelectedTemplateId);
    public bool CanCancel => !IsApplying;

    /// <summary>Removing the ticket's tasks first says it cannot be undone.</summary>
    public bool ShowsRemoveWarning => RemoveExisting;

    /// <summary>The dialog is closing without applying: whatever is being read is dropped.</summary>
    public void Cancel() => _loadCts?.Cancel();

    public async Task LoadCatalogAsync()
    {
        _loadCts?.Cancel();
        var cts = _loadCts = new CancellationTokenSource();
        var previous = SelectedTemplateId;
        SetBusy(true, "Reading TeamDynamix's task templates for this ticket…");
        try
        {
            var choices = await _catalog(cts.Token);
            if (cts.IsCancellationRequested) return;
            Templates = choices;
            SelectedTemplateId = choices.FirstOrDefault(c => c.Id == previous)?.Id;
            CatalogText = TicketTaskInput.TemplateCount(choices.Count);
        }
        catch (OperationCanceledException) when (cts.IsCancellationRequested)
        {
            return;
        }
        catch (Exception ex)
        {
            Templates = Array.Empty<TaskTemplateChoice>();
            SelectedTemplateId = null;
            CatalogText = ex is TdxTicketTaskException ? ex.Message : "The task template list could not be read.";
        }
        finally
        {
            if (!cts.IsCancellationRequested) SetBusy(false, "");
        }
    }

    /// <summary>
    /// Re-read the list, confirm and apply. True when the dialog should close
    /// (see <see cref="Outcome"/>); false when it stays, with <see cref="Status"/>
    /// saying why.
    /// </summary>
    public async Task<bool> ApplyAsync()
    {
        if (IsBusy || Templates.FirstOrDefault(t => t.Id == SelectedTemplateId) is not { } template) return false;
        var remove = RemoveExisting;
        var startDate = StartOption.Value;

        // Read the list again: only a template TeamDynamix still offers is applied.
        IsApplying = true;
        SetBusy(true, "Checking the template is still offered…");
        IReadOnlyList<TaskTemplateChoice> fresh;
        try
        {
            fresh = await _catalog(CancellationToken.None);
        }
        catch (Exception ex)
        {
            IsApplying = false;
            SetBusy(false, ex is TdxTicketTaskException ? ex.Message : "The task template list could not be read.");
            return false;
        }
        IsApplying = false;
        Templates = fresh;
        SelectedTemplateId = fresh.FirstOrDefault(c => c.Id == template.Id)?.Id;
        if (SelectedTemplateId == null)
        {
            SetBusy(false, $"“{template.Name}” is no longer offered for this ticket. Choose a template again.");
            return false;
        }
        SetBusy(false, "");

        // The default of the confirmation is No; nothing asks, nothing is applied.
        if (Confirm == null || !await Confirm(TicketTaskInput.ApplyTemplateTitle(remove),
                TicketTaskInput.ApplyTemplatePrompt(template.Name, _ticketId, remove), remove))
            return false;

        IsApplying = true;
        SetBusy(true, "Applying the template…");
        try
        {
            Outcome = await _controller.ApplyTemplateAsync(_ticketId, template, fresh, remove, startDate);
        }
        finally
        {
            IsApplying = false;
            SetBusy(false, "");
        }

        if (Outcome.Status == TicketTaskSubmitStatus.NotSent
            && _controller.Current is { Phase: TicketTasksPhase.Loaded } current && current.TicketId == _ticketId)
        {
            Status = Outcome.Message;
            Outcome = null;
            Raise();
            return false;
        }
        return true;
    }

    private void SetBusy(bool busy, string status)
    {
        IsBusy = busy;
        Status = status;
        Raise();
    }

    private void Raise() => Changed?.Invoke();

    /// <summary>A field the view owns changed; redraw what depends on it.</summary>
    public void NotifyChanged() => Raise();
}
