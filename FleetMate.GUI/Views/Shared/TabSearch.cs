using System.Windows.Controls;


namespace FleetMate.GUI.Views.Shared;

/// <summary>
/// The list filter a tab hands to the toolbar search field, so each tab shows
/// one search field instead of its own filter box beside the global one.
/// </summary>
/// <param name="Box">
/// The tab's own filter box, kept but collapsed. The toolbar field writes its
/// text here, so the tab filters exactly as it did, and reads it back when the
/// tab changes it (a cleared filter, a deep link).
/// </param>
/// <param name="Prompt">The field's placeholder while it filters this tab.</param>
/// <param name="Submit">What Enter does, for a filter that runs on Enter rather than as you type.</param>
public sealed record TabSearchScope(TextBox Box, string Prompt, Action? Submit = null);

/// <summary>A page whose list the toolbar search field can filter.</summary>
public interface ITabSearch
{
    /// <summary>The filter for what the tab shows now, or null when it has none.</summary>
    TabSearchScope? SearchScope { get; }

    /// <summary>Raised when <see cref="SearchScope"/> changes — a segment or view switch.</summary>
    event EventHandler? SearchScopeChanged;
}
