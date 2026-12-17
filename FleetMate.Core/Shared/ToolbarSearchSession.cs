namespace FleetMate.Core.Shared;

/// <summary>
/// The toolbar search field's state across tabs, so the WinUI shell only
/// mirrors it: which scope the field is in, the text each tab filters on,
/// and the text searched across everything. A tab opens in its own scope
/// showing the filter it last held (<see cref="ShowTab"/>); switching scope
/// carries the typed text across, leaving the tab's list unfiltered while
/// everything is searched, as the earlier WPF app and FleetMate for Mac do.
///
/// <code>
/// var session = new ToolbarSearchSession(singleModule: false);
/// session.ShowTab("Devices");      // Tab scope, the Devices filter
/// session.Type("DEMO-01");         // TabFilter == "DEMO-01"
/// session.SearchEverything();      // Query == "DEMO-01", TabFilter == ""
/// </code>
/// </summary>
public sealed class ToolbarSearchSession(bool singleModule = false)
{
    private readonly Dictionary<string, string> _filters = new(StringComparer.Ordinal);
    private string _query = "";

    /// <summary>TicketsMate: one module, so no chip and ticket wording.</summary>
    public bool SingleModule { get; } = singleModule;

    /// <summary>The tab showing; null before the first.</summary>
    public string? Tab { get; private set; }

    public ToolbarSearchMode Mode { get; private set; } = ToolbarSearchMode.All;

    public bool TabHasFilter => ToolbarSearchScopes.HasTabFilter(Tab);

    /// <summary>What the tab showing filters its list on; empty while everything is searched.</summary>
    public string TabFilter => Tab != null && Mode == ToolbarSearchMode.Tab ? _filters.GetValueOrDefault(Tab, "") : "";

    /// <summary>What everything is searched for; empty in tab scope.</summary>
    public string Query => Mode == ToolbarSearchMode.All ? _query : "";

    /// <summary>The text the field shows.</summary>
    public string Text => Mode == ToolbarSearchMode.Tab ? TabFilter : _query;

    /// <summary>Whether the field shows its chip: only where there are two scopes to choose between.</summary>
    public bool ShowsChip => ToolbarSearchScopes.ShowsScopeChip(SingleModule) && TabHasFilter;

    public string ChipLabel => ToolbarSearchScopes.ChipLabel(Mode, Tab ?? "");

    public string ChipHelp => ToolbarSearchScopes.ChipHelp(Mode, Tab ?? "");

    public string Placeholder => ToolbarSearchScopes.Placeholder(Mode, ToolbarSearchScopes.TabPrompt(Tab), SingleModule);

    public string Help => ToolbarSearchScopes.Help(Mode, TabHasFilter, SingleModule);

    public string AccessibleName => ToolbarSearchScopes.AccessibleName(SingleModule);

    /// <summary>A tab was opened: it starts in its own scope with the filter it held; a search of everything ends.</summary>
    public void ShowTab(string? tab)
    {
        Tab = tab;
        Mode = ToolbarSearchScopes.ForTab(TabHasFilter);
        _query = "";
    }

    /// <summary>The person typed: the text goes to whichever scope the field is in.</summary>
    public void Type(string text)
    {
        if (Mode == ToolbarSearchMode.Tab && Tab != null) _filters[Tab] = text;
        else _query = text;
    }

    /// <summary>Esc, or a hit opened: empty the scope the field is in.</summary>
    public void Clear() => Type("");

    /// <summary>
    /// A page typed into its own filter (a chart bar chose an author): the
    /// field moves to tab scope showing that text.
    /// </summary>
    public void SetTabFilter(string text)
    {
        if (!TabHasFilter)
        {
            Type(text);
            return;
        }
        if (Mode == ToolbarSearchMode.All)
        {
            _query = "";
            Mode = ToolbarSearchMode.Tab;
        }
        _filters[Tab!] = text;
    }

    /// <summary>Ctrl+F: filter the tab, where it has a list.</summary>
    public void Find() => SetMode(ToolbarSearchScopes.ForFind(TabHasFilter));

    /// <summary>Ctrl+K: search everything.</summary>
    public void SearchEverything() => SetMode(ToolbarSearchMode.All);

    /// <summary>The chip: the other scope.</summary>
    public void ToggleScope() => SetMode(ToolbarSearchScopes.Toggle(Mode, TabHasFilter));

    /// <summary>
    /// Switch scope, carrying the typed text across: into the tab's filter when
    /// moving to tab scope, out of it (leaving the list unfiltered) when moving
    /// to everything.
    /// </summary>
    private void SetMode(ToolbarSearchMode mode)
    {
        if (mode == ToolbarSearchMode.Tab && !TabHasFilter) mode = ToolbarSearchMode.All;
        if (mode == Mode) return;
        var text = Text;
        if (Mode == ToolbarSearchMode.Tab && Tab != null) _filters[Tab] = "";
        else _query = "";
        Mode = mode;
        Type(text);
    }
}
