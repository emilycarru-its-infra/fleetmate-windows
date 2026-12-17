using FleetMate.Core.Models.Tickets;

namespace FleetMate.Core.Services.Tickets;

/// <summary>
/// Add a standard task to a ticket, or edit one, with no UI behind it: title,
/// plain description, estimate, operational duration, start and end,
/// responsible person (search, Assign to me, Clear) and group (search,
/// Clear), the notify choice and the predecessor. It sends through
/// <see cref="TicketTaskController"/>, which reads the task again before an
/// edit and refuses to send over a change made since the editor opened.
/// <see cref="SaveAsync"/> says whether the editor should close: it stays open
/// only when nothing was sent and what it shows is still current; any sent or
/// uncertain change closes it so the page reloads before anything can be retried.
/// </summary>
public sealed class TicketTaskEditorModel
{
    private readonly TicketTaskController _controller;
    private readonly int _ticketId;
    private readonly TdxTicketTask? _existing;
    private readonly TicketTaskWrite _original;

    public TicketTaskEditorModel(TicketTaskController controller, int ticketId, TdxTicketTask? existing)
    {
        _controller = controller;
        _ticketId = ticketId;
        _existing = existing;
        _original = existing == null ? new TicketTaskWrite() : TicketTaskWrite.From(existing);

        WindowTitle = existing == null ? $"New Task · Ticket #{ticketId}" : $"Edit Task · Ticket #{ticketId}";
        Heading = existing == null ? "New Task" : $"Edit “{existing.DisplayTitle}”";
        SaveLabel = existing == null ? "Add Task" : "Save";

        Title = _original.Title;
        Description = TicketTaskFormat.PlainText(_original.Description);
        EstimateText = _original.EstimatedMinutes.ToString(System.Globalization.CultureInfo.InvariantCulture);
        WithinText = _original.CompleteWithinMinutes?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "";
        (StartDay, StartTime) = TicketTaskInput.SplitDate(_original.StartDate);
        (EndDay, EndTime) = TicketTaskInput.SplitDate(_original.EndDate);
        Notify = _original.NotifyResponsible;
        PersonUid = _original.ResponsibleUid;
        PersonLabel = PersonUid == null ? "Nobody" : existing?.ResponsibleFullName ?? "Assigned";
        GroupId = _original.ResponsibleGroupId;
        GroupLabel = GroupId > 0 ? existing?.ResponsibleGroupName ?? $"Group {GroupId}" : "No group";
        // Until the eligible list is read, the task's own predecessor is the one
        // choice besides None, so saving early never drops it.
        PredecessorChoices = _original.PredecessorId > 0
            ? [new TaskPredecessorChoice(0, "None"), TicketTaskInput.KeptPredecessor(_original, existing)]
            : [new TaskPredecessorChoice(0, "None")];
        SelectedPredecessorId = _original.PredecessorId;
    }

    /// <summary>Anything shown changed; redraw.</summary>
    public event Action? Changed;

    /// <summary>What happened, when something was attempted; null when the editor was cancelled or nothing was sent.</summary>
    public TicketTaskSubmitOutcome? Outcome { get; private set; }

    public string WindowTitle { get; }
    public string Heading { get; }
    public string SaveLabel { get; }
    public bool IsNew => _existing == null;

    public string Title { get; set; }
    public string Description { get; set; }

    /// <summary>The description as the rich editor first shows it.</summary>
    public string DescriptionOriginalHtml => TdxRichBody.HtmlForDescription(_original.Description);

    /// <summary>The description the rich editor produced, or null while it is untouched.</summary>
    public string? DescriptionEditedHtml { get; set; }
    public string EstimateText { get; set; }
    public string WithinText { get; set; }
    public DateTime? StartDay { get; set; }
    public string StartTime { get; set; }
    public DateTime? EndDay { get; set; }
    public string EndTime { get; set; }
    public bool Notify { get; set; }

    public Guid? PersonUid { get; private set; }
    public string PersonLabel { get; private set; }
    public int GroupId { get; private set; }
    public string GroupLabel { get; private set; }

    public IReadOnlyList<TaskPredecessorChoice> PredecessorChoices { get; private set; }
    public int SelectedPredecessorId { get; set; }
    public bool CanPickPredecessor { get; private set; }
    public string? PredecessorHint { get; private set; }

    /// <summary>What is wrong with the form, or what the save is doing.</summary>
    public string Status { get; private set; } = "";

    public bool IsSaving { get; private set; }
    public bool IsAssigningMe { get; private set; }

    public string EstimateHint => TicketTaskInput.EstimateHint(EstimateText, WithinText);

    /// <summary>Nothing can be sent while one is in flight; cancelling is refused too.</summary>
    public bool CanSave => !IsSaving;

    public bool CanCancel => !IsSaving;

    public void ClearStart() { StartDay = null; StartTime = ""; Raise(); }

    public void ClearEnd() { EndDay = null; EndTime = ""; Raise(); }

    /// <summary>Read the tasks another task may follow; without the list the predecessor it has is kept.</summary>
    public async Task LoadPredecessorsAsync()
    {
        CanPickPredecessor = false;
        Raise();
        try
        {
            var tasks = await _controller.LoadPredecessorChoicesAsync(_ticketId, _existing?.Id);
            var choices = TicketTaskInput.PredecessorChoices(tasks, _original, _existing);
            PredecessorChoices = choices;
            SelectedPredecessorId = choices.First(c => c.Id == _original.PredecessorId).Id;
            CanPickPredecessor = true;
        }
        catch (Exception ex)
        {
            // Without the list the predecessor cannot be changed, but the one
            // the task has is kept as it is.
            if (_original.PredecessorId > 0)
            {
                PredecessorChoices = [TicketTaskInput.KeptPredecessor(_original, _existing)];
                SelectedPredecessorId = _original.PredecessorId;
            }
            PredecessorHint = ex is TdxTicketTaskException ? $"Predecessors could not be read: {ex.Message}" : "Predecessors could not be read.";
        }
        Raise();
    }

    // MARK: - Responsibility

    /// <summary>People matching <paramref name="text"/> who have an ID; empty for fewer than two characters. Errors go to <see cref="Status"/>.</summary>
    public async Task<IReadOnlyList<TdxPerson>> SearchPeopleAsync(string text, CancellationToken ct)
    {
        text = text.Trim();
        if (text.Length < 2) return Array.Empty<TdxPerson>();
        try
        {
            var people = await _controller.Api.SearchPeopleAsync(text, ct);
            return people.Where(p => p.Uid != null).ToList();
        }
        catch (OperationCanceledException) { return Array.Empty<TdxPerson>(); }
        catch (TdxTicketTaskException ex)
        {
            Status = ex.Message;
            Raise();
            return Array.Empty<TdxPerson>();
        }
    }

    public async Task<IReadOnlyList<TdxGroup>> SearchGroupsAsync(string text, CancellationToken ct)
    {
        text = text.Trim();
        if (text.Length < 2) return Array.Empty<TdxGroup>();
        try
        {
            return await _controller.Api.SearchGroupsAsync(text, ct);
        }
        catch (OperationCanceledException) { return Array.Empty<TdxGroup>(); }
        catch (TdxTicketTaskException ex)
        {
            Status = ex.Message;
            Raise();
            return Array.Empty<TdxGroup>();
        }
    }

    public void PickPerson(TdxPerson person)
    {
        if (person.Uid is not { } uid) return;
        SetPerson(uid, person);
    }

    private void SetPerson(Guid? uid, TdxPerson? person)
    {
        PersonUid = uid;
        PersonLabel = person == null ? "Nobody"
            : string.IsNullOrWhiteSpace(person.PrimaryEmail) ? person.DisplayName : $"{person.DisplayName} · {person.PrimaryEmail}";
        Raise();
    }

    public void ClearPerson() => SetPerson(null, null);

    public async Task AssignMeAsync()
    {
        IsAssigningMe = true;
        Raise();
        try
        {
            var me = await _controller.Api.GetMeAsync();
            if (me?.Uid is { } uid) SetPerson(uid, me);
            else Status = "No TeamDynamix person matches your sign-in exactly, so nobody was assigned.";
        }
        catch (TdxTicketTaskException ex)
        {
            Status = ex.Message;
        }
        finally
        {
            IsAssigningMe = false;
            Raise();
        }
    }

    public void PickGroup(TdxGroup group)
    {
        GroupId = group.Id;
        GroupLabel = group.ToString();
        Raise();
    }

    public void ClearGroup()
    {
        GroupId = 0;
        GroupLabel = "No group";
        Raise();
    }

    // MARK: - Save

    private TicketTaskForm Form() => new()
    {
        Title = Title,
        Description = Description,
        DescriptionHtml = DescriptionEditedHtml,
        EstimateText = EstimateText,
        WithinText = WithinText,
        StartDay = StartDay,
        StartTime = StartTime,
        EndDay = EndDay,
        EndTime = EndTime,
        PredecessorId = SelectedPredecessorId,
        ResponsibleUid = PersonUid,
        ResponsibleGroupId = GroupId,
        NotifyResponsible = Notify,
    };

    /// <summary>The form as task values, or null after saying what is wrong.</summary>
    public TicketTaskWrite? ReadForm()
    {
        var (values, error) = TicketTaskInput.ReadForm(Form(), _original, _existing?.Id);
        if (values == null) Status = error ?? "";
        return values;
    }

    /// <summary>
    /// Send the task. True when the editor should close (see
    /// <see cref="Outcome"/>); false when the form needs fixing or nothing was
    /// sent and the loaded tasks are still current, so it can be tried again.
    /// </summary>
    public async Task<bool> SaveAsync()
    {
        if (IsSaving) return false;
        var values = ReadForm();
        if (values == null)
        {
            Raise();
            return false;
        }

        IsSaving = true;
        Status = _existing == null ? "Adding the task…" : "Reading the latest task, then saving…";
        Raise();
        TicketTaskSubmitOutcome outcome;
        try
        {
            outcome = _existing == null
                ? await _controller.CreateAsync(_ticketId, values)
                : await _controller.EditAsync(_ticketId, _existing.Id, _original, values);
        }
        finally
        {
            IsSaving = false;
        }

        // Nothing sent and the loaded tasks still current: the operator can
        // fix the form and try again here.
        if (outcome.Status == TicketTaskSubmitStatus.NotSent
            && _controller.Current is { Phase: TicketTasksPhase.Loaded } current && current.TicketId == _ticketId)
        {
            Status = outcome.Message;
            Raise();
            return false;
        }

        Outcome = outcome;
        Raise();
        return true;
    }

    private void Raise() => Changed?.Invoke();
}
