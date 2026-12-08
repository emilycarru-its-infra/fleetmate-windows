using FleetMate.Core.Config;
using FleetMate.Core.Knowledge;

namespace FleetMate.Core.Services.Search;

/// <summary>
/// One result row of the toolbar search, flattened for a list, for every app
/// that shows search: what to write, and where choosing it goes.
/// </summary>
/// <param name="Category">The group heading, e.g. "Pull Requests".</param>
/// <param name="Title">The hit's title.</param>
/// <param name="Detail">Its subtitle and the field that matched.</param>
/// <param name="Link">The <c>fleetmate:</c> link that opens it; empty for a Handbook page.</param>
/// <param name="Key">The id the hit's tab opens it by.</param>
/// <param name="Page">The Handbook page a row opens in the reader, when it is one.</param>
public sealed record SearchResultRow(SearchCategory? Category, string Heading, string Title, string Detail, string Link,
    string Key = "", HandbookPage? Page = null)
{
    public const string HandbookHeading = "Handbook";
}

/// <summary>Turns <see cref="GlobalSearch"/> groups and Handbook matches into <see cref="SearchResultRow"/>s.</summary>
public static class SearchRows
{
    /// <summary>The tab whose data a category searches.</summary>
    public static string TabFor(SearchCategory category) => category switch
    {
        SearchCategory.Devices => "Devices",
        SearchCategory.Reporting => "Reporting",
        SearchCategory.Inventory => "Inventory",
        SearchCategory.Tickets => "Tickets",
        SearchCategory.WorkItems or SearchCategory.Issues => "Projects",
        SearchCategory.Users or SearchCategory.Groups => "Identity",
        _ => "Development",
    };

    /// <summary>The tab the Handbook belongs to: it is read from an asset's card.</summary>
    public const string HandbookTab = "Inventory";

    /// <summary>
    /// Rows in display order: each category's hits, then Handbook pages. A
    /// category whose tab the <paramref name="edition"/> lacks is left out, so
    /// is the Handbook when the edition has no tab for it.
    /// </summary>
    public static List<SearchResultRow> From(IEnumerable<SearchGroup> groups, HandbookIndex? handbook, string text, AppEdition? edition = null)
    {
        var rows = groups
            .Where(g => edition == null || edition.HasTab(TabFor(g.Category)))
            .SelectMany(g => g.Hits.Select(hit => new SearchResultRow(g.Category, g.Title, hit.Title, Detail(hit), hit.Link, hit.Key)))
            .ToList();

        if (handbook != null && (edition == null || edition.HasTab(HandbookTab)))
            rows.AddRange(handbook.Search(text, GlobalSearch.PerCategory).Select(page => new SearchResultRow(
                null, SearchResultRow.HandbookHeading, page.Title,
                string.IsNullOrEmpty(page.Breadcrumb) ? "Handbook" : page.Breadcrumb, "", "", page)));
        return rows;
    }

    /// <summary>A hit's subtitle and the field that matched, as one line.</summary>
    public static string Detail(SearchHit hit) =>
        string.Join(" · ", new[] { hit.Subtitle, hit.MatchLabel }.Where(s => !string.IsNullOrWhiteSpace(s)));
}
