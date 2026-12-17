namespace FleetMate.Core.Shared;

/// <summary>Which search the toolbar field runs.</summary>
public enum ToolbarSearchMode
{
    /// <summary>Filter the current tab's list.</summary>
    Tab,

    /// <summary>Search everything.</summary>
    All,
}

/// <summary>The toolbar field's scope rules, kept free of any UI toolkit.</summary>
public static class ToolbarSearchScopes
{
    /// <summary>The scope a tab opens in: its own filter when it has one, otherwise everything.</summary>
    public static ToolbarSearchMode ForTab(bool tabHasFilter) =>
        tabHasFilter ? ToolbarSearchMode.Tab : ToolbarSearchMode.All;

    /// <summary>Ctrl+F filters the tab; a tab with no list filter can only search everything.</summary>
    public static ToolbarSearchMode ForFind(bool tabHasFilter) => ForTab(tabHasFilter);

    /// <summary>The chip's click: the other scope, or everything when the tab has no filter.</summary>
    public static ToolbarSearchMode Toggle(ToolbarSearchMode current, bool tabHasFilter) =>
        tabHasFilter && current == ToolbarSearchMode.All ? ToolbarSearchMode.Tab : ToolbarSearchMode.All;

    /// <summary>The chip's label: the tab's name while filtering it, "All" while searching everything.</summary>
    public static string ChipLabel(ToolbarSearchMode mode, string tabName) =>
        mode == ToolbarSearchMode.Tab ? tabName : "All";

    /// <summary>
    /// Whether the field shows its scope chip. TicketsMate has one module, so
    /// there is no "everything" to choose against and the chip is left out;
    /// Ctrl+F and Ctrl+K still switch scope as they do in FleetMate.
    /// </summary>
    public static bool ShowsScopeChip(bool singleModule) => !singleModule;

    /// <summary>The field's placeholder; in a single-module edition, "everything" is all its tickets.</summary>
    public static string Placeholder(ToolbarSearchMode mode, string? tabPrompt, bool singleModule = false) =>
        mode == ToolbarSearchMode.Tab && !string.IsNullOrWhiteSpace(tabPrompt) ? tabPrompt!
        : singleModule ? "Search all tickets" : "Search everything";

    /// <summary>The field's accessible name.</summary>
    public static string AccessibleName(bool singleModule) => singleModule ? "Search tickets" : "Search";

    /// <summary>
    /// What a tab's list filter is for, as the field's placeholder in tab
    /// scope; null for a tab with no list to filter (Knowledge, Settings),
    /// which only searches everything. The wording is the earlier WPF app's.
    /// </summary>
    public static string? TabPrompt(string? tab) => tab switch
    {
        "Development" => "Filter the open list",
        "Projects" => "Search work items",
        "Devices" => "Search devices",
        "Reporting" => "Search devices by name, serial, asset or hostname",
        "Manage" => "Search machines or rooms",
        "Inventory" => "Search assets",
        "Identity" => "Filter groups, or find users with Enter",
        "Teams" => "Search Teams channels",
        "Tickets" => "Search tickets or requestor",
        _ => null,
    };

    /// <summary>Whether <paramref name="tab"/> has a list the field can filter.</summary>
    public static bool HasTabFilter(string? tab) => TabPrompt(tab) != null;

    /// <summary>The key that puts the cursor in the field in <paramref name="mode"/>.</summary>
    public static string KeyHint(ToolbarSearchMode mode) => mode == ToolbarSearchMode.Tab ? "Ctrl+F" : "Ctrl+K";

    /// <summary>The field's tooltip: both keys where both scopes exist.</summary>
    public static string Help(ToolbarSearchMode mode, bool tabHasFilter, bool singleModule) =>
        singleModule ? "Filter tickets (Ctrl+F) · search tickets (Ctrl+K)"
        : !tabHasFilter ? "Search everything (Ctrl+K)"
        : mode == ToolbarSearchMode.Tab ? "Filter this tab (Ctrl+F) · search everything (Ctrl+K)"
        : "Search everything (Ctrl+K) · filter this tab (Ctrl+F)";

    /// <summary>The chip's tooltip: what it is doing and what a click does.</summary>
    public static string ChipHelp(ToolbarSearchMode mode, string tabName) =>
        mode == ToolbarSearchMode.Tab
            ? $"Filtering {tabName}. Click to search everything."
            : $"Searching everything. Click to filter {tabName}.";
}
