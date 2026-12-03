namespace FleetMate.Core.Models.Tickets;

/// <summary>
/// The rules shared by every "search people" box on a ticket: how short a
/// query may be, who can be picked, and what the box says.
/// </summary>
public static class TicketPeopleRules
{
    /// <summary>Fewer letters than this match too many people to be worth a lookup.</summary>
    public const int MinimumQuery = 2;

    /// <summary>The most people one lookup asks for.</summary>
    public const int ResultLimit = 15;

    /// <summary>The lookup waits this long after the last keystroke.</summary>
    public static readonly TimeSpan Debounce = TimeSpan.FromMilliseconds(300);

    /// <summary>"Type at least 2 letters of a name or email."</summary>
    public static string Prompt(string what = "a name or email") => $"Type at least {MinimumQuery} letters of {what}.";

    public static bool IsLongEnough(string? query) => (query?.Trim().Length ?? 0) >= MinimumQuery;

    /// <summary>People who can be picked: those TeamDynamix gave an id to.</summary>
    public static List<TdxPerson> Pickable(IEnumerable<TdxPerson> people) =>
        people.Where(p => p.Uid is { } uid && uid != Guid.Empty).ToList();

    public static string ResultStatus(int count, string pickPrompt) => count == 0 ? "No matching people." : pickPrompt;
}
