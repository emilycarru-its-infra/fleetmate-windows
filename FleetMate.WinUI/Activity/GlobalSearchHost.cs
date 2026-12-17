using FleetMate.Core.Services.Search;
using FleetMate.WinUI.Pages.Knowledge;

namespace FleetMate.WinUI.Activity;

/// <summary>
/// The toolbar search's results: <see cref="GlobalSearch"/> over everything
/// the app has loaded, then Handbook pages, as <see cref="SearchRows"/> in Core
/// lays them out for both apps. A hit opens through its <c>fleetmate:</c> link,
/// a Handbook page in the reader window.
/// </summary>
internal static class GlobalSearchHost
{
    /// <summary>One row in the search field's list.</summary>
    public sealed record Suggestion(SearchResultRow Row)
    {
        public override string ToString() =>
            string.Join(" · ", new[] { Row.Title, Row.Heading, Row.Detail }.Where(t => !string.IsNullOrWhiteSpace(t)));
    }

    /// <summary>A line of status under the hits (no matches, still loading); choosing it does nothing.</summary>
    public sealed record StatusRow(string Text)
    {
        public override string ToString() => Text;
    }

    /// <summary>Rows for <paramref name="text"/>; empty when it is too short to search. Call on the UI thread.</summary>
    public static async Task<List<Suggestion>> QueryAsync(string text, CancellationToken ct)
    {
        if (!GlobalSearch.ShouldSearch(text)) return new List<Suggestion>();
        var services = App.Services;
        var sources = services.BuildSearchSources();
        var groups = await Task.Run(() => GlobalSearch.Search(text, sources), ct);
        ct.ThrowIfCancellationRequested();
        return SearchRows.From(groups, services.HandbookIndex, text, Core.Config.AppEdition.Current)
            .Select(row => new Suggestion(row)).ToList();
    }

    /// <summary>Open a chosen row: its link in the tab that shows it, or its Handbook page in the reader.</summary>
    public static void Open(Suggestion suggestion, Action<string> openLink)
    {
        if (suggestion.Row.Page is { } page) HandbookReaderWindow.Open(page);
        else if (suggestion.Row.Link.Length > 0) openLink(suggestion.Row.Link);
    }
}
