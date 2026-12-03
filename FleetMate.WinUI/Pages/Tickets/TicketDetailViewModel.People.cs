using FleetMate.Core.Models.Tickets;

namespace FleetMate.WinUI.Pages.Tickets;

/// <summary>The open ticket's people and its requestor change.</summary>
public sealed partial class TicketDetailViewModel
{
    public TicketDetailViewModel()
    {
        People.Changed += () => { if (Ticket is { } ticket) BuildRecipients(ticket); };
        CommentFiles.CollectionChanged += (_, _) =>
        {
            OnPropertyChanged(nameof(HasCommentFiles));
            OnPropertyChanged(nameof(CanPost));
            OnPropertyChanged(nameof(AddCommentLabel));
        };
    }

    public TicketPeopleViewModel People { get; } = new();

    private bool IsShowing(int ticketId) => Ticket?.Id == ticketId;

    public Task AddContactAsync(TdxPerson person) =>
        Ticket is { } ticket ? People.AddAsync(ticket.Id, person, IsShowing) : Task.CompletedTask;

    public Task RemoveContactAsync(TdxPerson person)
    {
        if (Ticket is not { } ticket) return Task.CompletedTask;
        if (!People.CanEdit)
        {
            Report("Demo data can't be changed.");
            return Task.CompletedTask;
        }
        return People.RemoveAsync(ticket.Id, person, IsShowing);
    }

    // MARK: - Requestor

    /// <summary>A requestor pick is held for Save with the other fields, as on the Mac.</summary>
    public bool RequestorIsPending => _edits?.TicketId == Ticket?.Id && _edits?.IsEdited(TicketDetailFields.Requestor) == true;

    public string RequestorToolTip => RequestorIsPending ? "Not saved yet. Save sends it with the other changes." : "";

    public void PickRequestor(TdxPerson person)
    {
        if (Ticket is not { } ticket || person.Uid is not { } uid || uid == Guid.Empty) return;
        if (_edits?.TicketId != ticket.Id) _edits = new TicketPendingEdits(ticket);
        _edits.Set(TicketDetailFields.Requestor, uid, person.DisplayName);
        RaiseEdits();
    }
}
