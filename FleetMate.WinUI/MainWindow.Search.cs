using FleetMate.Core.Services.Search;
using FleetMate.Core.Shared;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Serilog;
using Windows.System;

namespace FleetMate.WinUI;

/// <summary>
/// The toolbar search field, as the earlier WPF app and FleetMate for Mac have it.
/// On a tab with a list it filters that list (Ctrl+F), through
/// <see cref="SearchChanged"/>; in All scope it searches everything loaded
/// (Ctrl+K), with hits dropping down beneath it. The chip on its left shows
/// and switches the scope; TicketsMate has one module and leaves it out.
/// Enter opens the first hit (or, in tab scope, runs a tab's lookup), Esc
/// clears the field and hands focus back to the page. The rules, and each
/// tab's own filter text, are <see cref="ToolbarSearchSession"/>'s.
/// </summary>
public sealed partial class MainWindow
{
    private const string ReportingTab = "Reporting";
    private const string InventoryTab = "Inventory";

    private readonly ToolbarSearchSession _searchSession = new(Core.Config.AppEdition.Current.HasSingleTab);
    private CancellationTokenSource? _search;
    private string _appliedTabFilter = "";
    private string _appliedQuery = "";

    private void InitSearch()
    {
        var everything = new KeyboardAccelerator { Key = VirtualKey.K, Modifiers = VirtualKeyModifiers.Control };
        everything.Invoked += (_, e) =>
        {
            _searchSession.SearchEverything();
            ApplySearchState();
            FocusSearch();
            e.Handled = true;
        };
        RootGrid.KeyboardAccelerators.Add(everything);
        // Esc reaches the field even when the suggestion list handled it first.
        SearchBox.AddHandler(UIElement.KeyDownEvent, new KeyEventHandler(SearchBox_KeyDown), handledEventsToo: true);
        SearchBox.GotFocus += (_, _) => LoadSourcesForSearch();
    }

    /// <summary>A tab was shown: the field opens on its own filter, as that tab left it.</summary>
    private void ShowSearchTab(string? tab)
    {
        _searchSession.ShowTab(tab);
        ApplySearchState();
    }

    /// <summary>Ctrl+F: filter the tab, where it has a list; otherwise search everything.</summary>
    private void SearchAccelerator_Invoked(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
    {
        _searchSession.Find();
        ApplySearchState();
        FocusSearch();
        args.Handled = true;
    }

    private void SearchScopeChip_Click(object sender, RoutedEventArgs e)
    {
        _searchSession.ToggleScope();
        ApplySearchState();
        FocusSearch();
    }

    private void FocusSearch()
    {
        if (_compactSearch) SearchFlyout.ShowAt(SearchButton);
        SearchBox.Focus(FocusState.Keyboard);
    }

    private void SearchBox_TextChanged(AutoSuggestBox sender, AutoSuggestBoxTextChangedEventArgs args)
    {
        // The box reports a change a moment after it happens, so text the shell
        // itself put there arrives here later: it is what the session already holds.
        if (sender.Text == _searchSession.Text) return;
        // A page that types into the field (a chart bar picking an author)
        // means its own filter; the person typing means whichever scope shows.
        if (args.Reason == AutoSuggestionBoxTextChangeReason.UserInput) _searchSession.Type(sender.Text);
        else if (args.Reason == AutoSuggestionBoxTextChangeReason.ProgrammaticChange) _searchSession.SetTabFilter(sender.Text);
        else return;
        ApplySearchState();
    }

    /// <summary>Show the session: the field's text and words, the chip, the tab's filter and the search of everything.</summary>
    private void ApplySearchState()
    {
        var session = _searchSession;
        if (SearchBox.Text != session.Text) SearchBox.Text = session.Text;

        SearchBox.PlaceholderText = session.Placeholder;
        AutomationProperties.SetName(SearchBox, session.AccessibleName);
        ToolTipService.SetToolTip(SearchBox, session.Help);
        ToolTipService.SetToolTip(SearchButton, session.Help);
        SearchScopeChip.Visibility = session.ShowsChip ? Visibility.Visible : Visibility.Collapsed;
        SearchScopeChip.Content = session.ChipLabel;
        AutomationProperties.SetName(SearchScopeChip, $"Search scope: {session.ChipLabel}");
        ToolTipService.SetToolTip(SearchScopeChip, session.ChipHelp);

        if (session.TabFilter != _appliedTabFilter)
        {
            _appliedTabFilter = session.TabFilter;
            SearchChanged?.Invoke(this, _appliedTabFilter);
        }
        if (session.Query != _appliedQuery)
        {
            _appliedQuery = session.Query;
            _ = RunSearchAsync(_appliedQuery);
        }
    }

    /// <summary>
    /// Search everything for <paramref name="text"/>. ReportMate's devices and
    /// the whole inventory load with the first search rather than with a tab;
    /// until each arrives the list says so, then the search runs again with it.
    /// </summary>
    private async Task RunSearchAsync(string text)
    {
        _search?.Cancel();
        var cts = _search = new CancellationTokenSource();
        if (!GlobalSearch.ShouldSearch(text))
        {
            SearchBox.ItemsSource = null;
            return;
        }
        try
        {
            // A short pause so a fast typist does not run a search per key.
            await Task.Delay(120, cts.Token);
            var services = App.Services;
            var reporting = _tabs.Contains(ReportingTab) && services.ReportingNeedsLoad;
            var inventory = _tabs.Contains(InventoryTab) && services.WholeInventoryNeedsLoad;
            ShowHits(await Activity.GlobalSearchHost.QueryAsync(text, cts.Token),
                reporting ? "Reporting devices" : inventory ? "Inventory" : null, cts);
            if (reporting)
            {
                await services.LoadReportingDevicesAsync();
                if (cts.IsCancellationRequested) return;
                ShowHits(await Activity.GlobalSearchHost.QueryAsync(text, cts.Token), inventory ? "Inventory" : null, cts);
            }
            if (inventory)
            {
                await services.LoadWholeInventoryAsync();
                if (cts.IsCancellationRequested) return;
                ShowHits(await Activity.GlobalSearchHost.QueryAsync(text, cts.Token), loading: null, cts);
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            Log.Warning(ex, "[search] query failed");
        }
    }

    private void ShowHits(List<Activity.GlobalSearchHost.Suggestion> hits, string? loading, CancellationTokenSource cts)
    {
        if (cts.IsCancellationRequested) return;
        var rows = new List<object>(hits);
        if (hits.Count == 0) rows.Add(new Activity.GlobalSearchHost.StatusRow(ToolbarSearch.EmptyMessage(provider: true, searching: loading != null)));
        else if (loading != null) rows.Add(new Activity.GlobalSearchHost.StatusRow($"Still loading {loading}…"));
        SearchBox.ItemsSource = rows;
    }

    /// <summary>Start loading ReportMate's devices and the whole inventory as soon as a search begins, so they are findable before a tab is opened.</summary>
    private void LoadSourcesForSearch()
    {
        if (_tabs.Contains(ReportingTab)) _ = App.Services.LoadReportingDevicesAsync();
        if (_tabs.Contains(InventoryTab)) _ = App.Services.LoadWholeInventoryAsync();
    }

    /// <summary>
    /// Enter, or a click on a hit. SuggestionChosen is not used: it is also
    /// raised as the arrow keys move through the list, before anything is chosen.
    /// </summary>
    private void SearchBox_QuerySubmitted(AutoSuggestBox sender, AutoSuggestBoxQuerySubmittedEventArgs args)
    {
        if (args.ChosenSuggestion is Activity.GlobalSearchHost.Suggestion chosen) OpenSearchHit(chosen);
        else if (args.ChosenSuggestion != null) return; // "Still loading…" and "No matches" open nothing.
        else if (_searchSession.Mode == ToolbarSearchMode.Tab) SearchSubmitted?.Invoke(this, args.QueryText);
        // Enter in All scope opens the first hit.
        else if ((sender.ItemsSource as IEnumerable<object>)?.OfType<Activity.GlobalSearchHost.Suggestion>().FirstOrDefault() is { } first)
            OpenSearchHit(first);
    }

    private void OpenSearchHit(Activity.GlobalSearchHost.Suggestion hit)
    {
        ClearSearch(returnFocus: false);
        try { Activity.GlobalSearchHost.Open(hit, OpenLink); }
        catch (Exception ex) { Log.Warning(ex, "[search] could not open {Title}", hit.Row.Title); }
    }

    private void SearchBox_KeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key != VirtualKey.Escape) return;
        ClearSearch(returnFocus: true);
        e.Handled = true;
    }

    /// <summary>Empty the scope showing and close the list; Esc also hands focus back to the page.</summary>
    private void ClearSearch(bool returnFocus)
    {
        _search?.Cancel();
        _searchSession.Clear();
        ApplySearchState();
        SearchBox.ItemsSource = null;
        SearchBox.IsSuggestionListOpen = false;
        if (_compactSearch) SearchFlyout.Hide();
        if (returnFocus && FocusManager.FindFirstFocusableElement(NavFrame) is UIElement target)
            target.Focus(FocusState.Programmatic);
    }

    // MARK: - QA capture

    /// <summary>Whether the field is folded into the Search button's flyout.</summary>
    internal bool SearchIsCompact => _compactSearch;

    /// <summary>Put the field in All scope showing <paramref name="text"/>, or (null) back on the tab's own filter, for the capture.</summary>
    internal void ShowSearchForCapture(string? text)
    {
        if (text == null) _searchSession.ShowTab(_searchSession.Tab);
        else
        {
            _searchSession.SearchEverything();
            _searchSession.Type(text);
        }
        ApplySearchState();
    }
}
