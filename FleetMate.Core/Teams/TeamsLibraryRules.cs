using FleetMate.Core.Services.Teams;

namespace FleetMate.Core.Teams;

/// <summary>Which saved threads the library shows, and how they are grouped.</summary>
public static class TeamsLibraryRules
{
    /// <summary>The named collections in use, in name order. Threads saved with no collection are only under Saved Threads.</summary>
    public static IReadOnlyList<string> Collections(IEnumerable<TeamsBookmark> bookmarks) =>
        bookmarks.Select(b => b.Collection).Where(c => c.Length > 0)
            .Distinct(StringComparer.Ordinal)
            .OrderBy(c => c, StringComparer.CurrentCultureIgnoreCase)
            .ToList();

    /// <summary>
    /// The saved threads to list, newest saved first: those in <paramref name="collection"/> when one is
    /// chosen, and whose name, team, channel or collection contains every word of <paramref name="filter"/>.
    /// </summary>
    public static IReadOnlyList<TeamsBookmark> Visible(IEnumerable<TeamsBookmark> bookmarks, string? collection, string? filter)
    {
        var words = (filter ?? "").Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        return bookmarks
            .Where(b => collection == null || b.Collection == collection)
            .Where(b =>
            {
                var text = string.Join(' ', b.Title, b.TeamName, b.ChannelName, b.Collection);
                return words.All(w => text.Contains(w, StringComparison.CurrentCultureIgnoreCase));
            })
            .OrderByDescending(b => b.SavedAt)
            .ToList();
    }
}
