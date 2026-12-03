using FleetMate.Core.Models.Tickets;
using Serilog;

namespace FleetMate.Core.Services.Tickets;

/// <summary>Where a ticket's people come from: TeamDynamix, or fixtures in demo mode.</summary>
public interface ITicketPeopleSource
{
    Task<List<TdxPerson>> GetContactsAsync(int ticketId, CancellationToken ct = default);
    Task AddContactAsync(int ticketId, Guid uid, CancellationToken ct = default);
    Task RemoveContactAsync(int ticketId, Guid uid, CancellationToken ct = default);
    Task<List<TdxPerson>> GetGroupMembersAsync(int groupId, CancellationToken ct = default);
    Task<TdxPerson> GetPersonAsync(Guid uid, CancellationToken ct = default);
    Task<List<TdxPerson>> SearchAsync(string text, int max, CancellationToken ct = default);
}

/// <summary>The people reads of <see cref="TdxService"/>.</summary>
public sealed class TdxTicketPeopleSource : ITicketPeopleSource
{
    private readonly TdxService _service;

    public TdxTicketPeopleSource(TdxService service) => _service = service;

    public Task<List<TdxPerson>> GetContactsAsync(int ticketId, CancellationToken ct = default) => _service.GetTicketContactsAsync(ticketId, ct);
    public Task AddContactAsync(int ticketId, Guid uid, CancellationToken ct = default) => _service.AddTicketContactAsync(ticketId, uid, ct);
    public Task RemoveContactAsync(int ticketId, Guid uid, CancellationToken ct = default) => _service.RemoveTicketContactAsync(ticketId, uid, ct);
    public Task<List<TdxPerson>> GetGroupMembersAsync(int groupId, CancellationToken ct = default) => _service.GetGroupMembersAsync(groupId, ct);
    public Task<TdxPerson> GetPersonAsync(Guid uid, CancellationToken ct = default) => _service.GetPersonAsync(uid, ct);
    public Task<List<TdxPerson>> SearchAsync(string text, int max, CancellationToken ct = default) => _service.SearchPeopleAsync(text, max);
}

/// <summary>
/// What loading a ticket's people found. <see cref="Contacts"/> is null when
/// they could not be read, so the caller keeps the ones it had.
/// </summary>
public sealed record TicketPeopleSnapshot(
    int TicketId, List<TdxPerson>? Contacts, List<TdxPerson> GroupMembers,
    List<AttributePerson> AttributePeople, string? Error);

/// <summary>The contacts after an add or remove, or why it failed.</summary>
public sealed record ContactChange(List<TdxPerson> Contacts, string? Error)
{
    public bool Succeeded => Error == null;
}

/// <summary>
/// Reads and changes a ticket's contacts, and finds the people a comment can
/// notify: the responsible group's members and people held in custom
/// attributes. Each source fails on its own, so a group this session cannot
/// read still leaves the contacts usable.
/// </summary>
public sealed class TicketPeopleLoader
{
    private readonly ITicketPeopleSource _source;
    private readonly Dictionary<int, List<TdxPerson>> _groupMembers = new();

    public TicketPeopleLoader(ITicketPeopleSource source) => _source = source;

    public Task<List<TdxPerson>> SearchAsync(string query, CancellationToken ct = default) =>
        _source.SearchAsync(query.Trim(), TicketPeopleRules.ResultLimit, ct);

    public async Task<TicketPeopleSnapshot> LoadAsync(TdxTicket ticket, CancellationToken ct = default)
    {
        var contactsTask = ReadContactsAsync(ticket.Id, ct);
        var membersTask = GroupMembersAsync(ticket.ResponsibleGroupId ?? 0, ct);
        var attributesTask = Task.WhenAll(TicketNotifyRecipients.PersonAttributes(ticket).Select(async attribute =>
        {
            try
            {
                var person = await _source.GetPersonAsync(attribute.PersonUid!.Value, ct);
                return new AttributePerson(string.IsNullOrWhiteSpace(attribute.Name) ? "Contact" : attribute.Name!, person);
            }
            catch (TdxRequestException ex)
            {
                Log.Debug(ex, "A person-valued ticket attribute could not be resolved");
                return null;
            }
        }));

        List<TdxPerson>? contacts = null;
        string? error = null;
        try { contacts = await contactsTask; }
        catch (TdxRequestException ex) { error = ex.Message; }
        var members = await membersTask;
        var fromAttributes = (await attributesTask).OfType<AttributePerson>().ToList();
        return new(ticket.Id, contacts, members, fromAttributes, error);
    }

    private async Task<List<TdxPerson>> ReadContactsAsync(int ticketId, CancellationToken ct) =>
        await _source.GetContactsAsync(ticketId, ct);

    private async Task<List<TdxPerson>> GroupMembersAsync(int groupId, CancellationToken ct)
    {
        if (groupId <= 0) return new();
        if (_groupMembers.TryGetValue(groupId, out var cached)) return cached;
        try
        {
            var members = await _source.GetGroupMembersAsync(groupId, ct);
            _groupMembers[groupId] = members;
            return members;
        }
        catch (TdxRequestException ex)
        {
            Log.Debug(ex, "Responsible group members could not be read");
            return new();
        }
    }

    /// <summary>Add <paramref name="person"/>, then read the contacts back; a person already there is left alone.</summary>
    public async Task<ContactChange> AddAsync(int ticketId, TdxPerson person, IReadOnlyList<TdxPerson> current, CancellationToken ct = default)
    {
        if (person.Uid is not { } uid) return new(current.ToList(), null);
        if (current.Any(c => c.Uid == uid)) return new(current.ToList(), null);
        try
        {
            await _source.AddContactAsync(ticketId, uid, ct);
        }
        catch (TdxRequestException ex)
        {
            return new(current.ToList(), $"Couldn't add {person.DisplayName}. {ex.Message}");
        }
        try
        {
            return new(await _source.GetContactsAsync(ticketId, ct), null);
        }
        catch (TdxRequestException)
        {
            return new(current.Append(person).ToList(), null);
        }
    }

    public async Task<ContactChange> RemoveAsync(int ticketId, TdxPerson person, IReadOnlyList<TdxPerson> current, CancellationToken ct = default)
    {
        if (person.Uid is not { } uid) return new(current.ToList(), null);
        try
        {
            await _source.RemoveContactAsync(ticketId, uid, ct);
        }
        catch (TdxRequestException ex)
        {
            return new(current.ToList(), $"Couldn't remove {person.DisplayName}. {ex.Message}");
        }
        return new(current.Where(c => c.Uid != uid).ToList(), null);
    }

    /// <summary>The group's members by name, for the row's tooltip; null when there are none.</summary>
    public static string? GroupMembersLine(IEnumerable<TdxPerson> members)
    {
        var names = members.Select(m => m.DisplayName).ToList();
        return names.Count > 0 ? string.Join(", ", names) : null;
    }
}
