using FleetMate.Core.Models.Tickets;
using FleetMate.Core.Services.Tickets;

namespace FleetMate.WinUI.Pages.Tickets;

/// <summary>
/// Made-up people for demo mode: who a ticket's contacts, group members and
/// search results are. Every name is fictional and every address is on
/// example.edu; nothing is read from or sent to a service.
/// </summary>
public sealed class DemoTicketPeople : ITicketPeopleSource
{
    public static DemoTicketPeople Instance { get; } = new();

    private static readonly TdxPerson[] Directory =
        new[]
        {
            "Avery Kim", "Priya Shah", "Noah Fischer", "Mia Laurent", "Ethan Moore", "Lena Ortiz",
            "Omar Haddad", "Grace Ito", "Lucas Brandt", "Hannah Weiss", "Jordan Lee", "Sam Patel",
            "Riley Chen", "Casey Nguyen", "Morgan Diaz", "Taylor Brooks",
        }
        .Select((name, i) => new TdxPerson
        {
            Uid = new Guid(i + 1, 0, 0, new byte[8]),
            FullName = name,
            PrimaryEmail = name.ToLowerInvariant().Replace(' ', '.') + "@example.edu",
            DefaultAccountName = i % 2 == 0 ? "Academic Affairs" : "Information Technology",
            IsGroupNotified = true,
        })
        .ToArray();

    /// <summary>Two contacts for each ticket, picked from the directory by its number.</summary>
    public Task<List<TdxPerson>> GetContactsAsync(int ticketId, CancellationToken ct = default) =>
        Task.FromResult(new List<TdxPerson> { Directory[ticketId % 16], Directory[(ticketId + 5) % 16] });

    public Task AddContactAsync(int ticketId, Guid uid, CancellationToken ct = default) => Task.CompletedTask;

    public Task RemoveContactAsync(int ticketId, Guid uid, CancellationToken ct = default) => Task.CompletedTask;

    public Task<List<TdxPerson>> GetGroupMembersAsync(int groupId, CancellationToken ct = default) =>
        Task.FromResult(Directory.Skip(10).Take(4).ToList());

    public Task<TdxPerson> GetPersonAsync(Guid uid, CancellationToken ct = default) =>
        Task.FromResult(Directory.FirstOrDefault(p => p.Uid == uid) ?? Directory[0]);

    public Task<List<TdxPerson>> SearchAsync(string text, int max, CancellationToken ct = default) =>
        Task.FromResult(Directory
            .Where(p => p.DisplayName.Contains(text, StringComparison.OrdinalIgnoreCase)
                || (p.PrimaryEmail?.Contains(text, StringComparison.OrdinalIgnoreCase) ?? false))
            .Take(max).ToList());
}
