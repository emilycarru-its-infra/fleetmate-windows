using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using FleetMate.Core.Models.Tickets;
using FleetMate.Core.Services.Tickets;

namespace FleetMate.WinUI.Pages.Tickets;

/// <summary>
/// The People section of the open ticket: its contacts, with add and remove,
/// and the responsible group. Contacts, group members and people held in
/// custom attributes are also who a comment can notify, so
/// <see cref="Changed"/> tells the detail to redraw its recipients. The reads
/// and writes, and what each failure says, are Core's
/// <see cref="TicketPeopleLoader"/>; this holds the result for the page.
/// </summary>
public sealed partial class TicketPeopleViewModel : ObservableObject
{
    private TicketPeopleLoader? _loader;
    private bool _canEdit;

    public ObservableCollection<TdxPerson> Contacts { get; } = new();

    public IReadOnlyList<TdxPerson> GroupMembers { get; private set; } = Array.Empty<TdxPerson>();

    public IReadOnlyList<AttributePerson> AttributePeople { get; private set; } = Array.Empty<AttributePerson>();

    /// <summary>The ticket the people above were loaded for.</summary>
    public int? LoadedTicketId { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasGroup))]
    public partial string GroupName { get; private set; } = "";

    [ObservableProperty]
    public partial string GroupToolTip { get; private set; } = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasError))]
    public partial string ErrorText { get; private set; } = "";

    [ObservableProperty]
    public partial bool IsBusy { get; private set; }

    public bool HasGroup => GroupName.Length > 0;
    public bool HasError => ErrorText.Length > 0;
    public bool HasNoContacts => Contacts.Count == 0;

    /// <summary>People can be added and removed: a signed-in service is there, not demo data.</summary>
    public bool CanEdit => _canEdit;

    /// <summary>The contacts, group members or attribute people changed.</summary>
    public event Action? Changed;

    public void Attach(ITicketPeopleSource? source, bool canEdit)
    {
        _loader = source == null ? null : new TicketPeopleLoader(source);
        _canEdit = canEdit;
        OnPropertyChanged(nameof(CanEdit));
    }

    /// <summary>Another ticket (or none) takes the pane: the old people go at once.</summary>
    public void Reset(int? ticketId)
    {
        if (LoadedTicketId == ticketId && ticketId != null) return;
        LoadedTicketId = null;
        SetContacts(Array.Empty<TdxPerson>());
        GroupMembers = Array.Empty<TdxPerson>();
        AttributePeople = Array.Empty<AttributePerson>();
        GroupName = "";
        GroupToolTip = "";
        ErrorText = "";
    }

    /// <summary>
    /// Load contacts, responsible group members and attribute people for
    /// <paramref name="ticket"/>. A result for a ticket no longer open is dropped.
    /// </summary>
    public async Task LoadAsync(TdxTicket ticket, Func<int, bool> isShowing)
    {
        if (_loader is not { } loader) return;
        GroupName = ticket.ResponsibleGroupName ?? "";
        var snapshot = await loader.LoadAsync(ticket);
        if (!isShowing(ticket.Id)) return;

        LoadedTicketId = ticket.Id;
        if (snapshot.Contacts != null) SetContacts(snapshot.Contacts);
        GroupMembers = snapshot.GroupMembers;
        AttributePeople = snapshot.AttributePeople;
        GroupToolTip = TicketPeopleLoader.GroupMembersLine(snapshot.GroupMembers) ?? "";
        ErrorText = snapshot.Error ?? "";
        Changed?.Invoke();
    }

    /// <summary>People who match <paramref name="query"/> and can be picked.</summary>
    public async Task<IReadOnlyList<TdxPerson>> SearchAsync(string query, CancellationToken ct)
    {
        if (_loader is not { } loader) return Array.Empty<TdxPerson>();
        return TicketPeopleRules.Pickable(await loader.SearchAsync(query, ct));
    }

    public async Task AddAsync(int ticketId, TdxPerson person, Func<int, bool> isShowing)
    {
        if (_loader is not { } loader || !_canEdit) return;
        IsBusy = true;
        try
        {
            var change = await loader.AddAsync(ticketId, person, Contacts.ToList());
            if (!isShowing(ticketId)) return;
            if (change.Succeeded) ErrorText = "";
            else ErrorText = change.Error!;
            SetContacts(change.Contacts);
            Changed?.Invoke();
        }
        finally
        {
            IsBusy = false;
        }
    }

    public async Task RemoveAsync(int ticketId, TdxPerson person, Func<int, bool> isShowing)
    {
        if (_loader is not { } loader || !_canEdit) return;
        var change = await loader.RemoveAsync(ticketId, person, Contacts.ToList());
        if (!isShowing(ticketId)) return;
        ErrorText = change.Error ?? "";
        SetContacts(change.Contacts);
        Changed?.Invoke();
    }

    private void SetContacts(IReadOnlyList<TdxPerson> contacts)
    {
        Contacts.Clear();
        foreach (var contact in contacts) Contacts.Add(contact);
        OnPropertyChanged(nameof(HasNoContacts));
    }
}
