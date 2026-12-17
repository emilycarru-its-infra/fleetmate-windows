using Microsoft.Win32;
using FleetMate.Core.Config;
using FleetMate.Core.Knowledge;
using FleetMate.Core.Models.Projects;
using FleetMate.Core.Shared;
using Serilog;

namespace FleetMate.Core.Config;

/// <summary>
/// The operator's own display choices, kept in HKCU\SOFTWARE\FleetMate beside
/// the theme: which tabs are switched off (<c>HiddenModules</c>), the text size
/// (<c>TextScale</c>), the terminal's offset from it (<c>agentTerminalFontOffset</c>),
/// whether the setup wizard has run (<c>SetupCompleted</c>)
/// whether Tickets shows only the operator's own (<c>tickets.assignedToMe</c>,
/// the macOS app's key), and how Development's Pulls list is sorted and filtered
/// (<c>development.pulls.*</c>, the macOS app's keys), how the Projects
/// queries list orders its queries (<c>queriesList.order*</c>, likewise), and
/// whether pull request and commit changes show side by side or inline (<c>diffLayout</c>).
/// None of these is managed by policy.
/// </summary>
public static class UserPreferences
{
    private static string RegistryPath => FleetMate.Core.Config.AppEdition.Current.UserRegistryPath;

    /// <summary>Raised after any preference here changes.</summary>
    public static event Action? Changed;

    /// <summary>Light, Dark, or null to follow Windows (<c>UiTheme</c>, written by Settings › Appearance).</summary>
    public static string? UiTheme => Read("UiTheme") is "Light" or "Dark" ? Read("UiTheme") : null;

    /// <summary>Save the theme: "Light", "Dark", or "System" (or null) to follow Windows.</summary>
    public static void SetUiTheme(string? theme) =>
        Write("UiTheme", theme is "Light" or "Dark" ? theme : "System");

    public static IReadOnlySet<string> HiddenModules => AppModules.ParseHidden(Read("HiddenModules"));

    public static void SetModuleShown(string tag, bool shown)
    {
        var next = AppModules.WithModule(HiddenModules, tag, shown);
        Write("HiddenModules", next.Count == 0 ? null : AppModules.FormatHidden(next));
    }

    public static void SetHiddenModules(IEnumerable<string> hidden)
    {
        var parsed = AppModules.ParseHidden(AppModules.FormatHidden(hidden));
        Write("HiddenModules", parsed.Count == 0 ? null : AppModules.FormatHidden(parsed));
    }

    /// <summary>The extra folders Development › Skills lists (<c>skillFolders</c>, JSON; the macOS app's list).</summary>
    public static IReadOnlyList<SkillFolder> SkillFolders => SkillFolderEditing.Parse(Read("skillFolders"));

    public static void SetSkillFolders(IEnumerable<SkillFolder> folders)
    {
        var list = folders.ToList();
        Write("skillFolders", list.Count == 0 ? null : SkillFolderEditing.Format(list));
    }

    public static double TextScale => AppTextScale.Parse(Read("TextScale"));

    /// <summary>Whether a text size other than the default has been saved.</summary>
    public static bool HasTextScale => Read("TextScale") != null;

    public static void SetTextScale(double scale) =>
        Write("TextScale", AppTextScale.IsDefault(scale) ? null : AppTextScale.Format(scale));

    /// <summary>Points the terminal's text is above or below the app's text size.</summary>
    public static double TerminalFontOffset =>
        double.TryParse(Read("agentTerminalFontOffset"), System.Globalization.NumberStyles.Float,
            System.Globalization.CultureInfo.InvariantCulture, out var value) && double.IsFinite(value) ? value : 0;

    public static void SetTerminalFontOffset(double offset) =>
        Write("agentTerminalFontOffset", offset == 0 ? null : offset.ToString(System.Globalization.CultureInfo.InvariantCulture));

    /// <summary>The terminal was last open filling the window rather than split (the macOS app's key).</summary>
    /// Full window until the person has used it split.
    public static bool TerminalLastFullWindow => Read("agentTerminalLastFullWindow") != "0";

    public static void SetTerminalLastFullWindow(bool on) => Write("agentTerminalLastFullWindow", on ? "1" : "0");

    /// <summary>The terminal session list's width, dragged at its divider (the macOS app's key).</summary>
    public static double? TerminalListWidth =>
        double.TryParse(Read("agentTerminalListWidth"), System.Globalization.NumberStyles.Float,
            System.Globalization.CultureInfo.InvariantCulture, out var value) && double.IsFinite(value) ? value : null;

    public static void SetTerminalListWidth(double width) =>
        Write("agentTerminalListWidth", width.ToString(System.Globalization.CultureInfo.InvariantCulture));

    /// <summary>The session list's status filters and sort, with the macOS app's keys.</summary>
    /// <summary>Reopen the sessions open at the last quit when FleetMate starts. On unless turned off.</summary>
    public static bool TerminalRestoreSessions => Read("agentTerminalRestoreSessions") != "0";

    public static void SetTerminalRestoreSessions(bool on) => Write("agentTerminalRestoreSessions", on ? null : "0");

    public static bool TerminalFilterActive => Read("agentTerminalFilterActive") == "1";
    public static bool TerminalFilterRunning => Read("agentTerminalFilterRunning") == "1";
    public static bool TerminalFilterPaused => Read("agentTerminalFilterPaused") == "1";

    public static void SetTerminalFilters(bool active, bool running, bool paused)
    {
        Write("agentTerminalFilterActive", active ? "1" : null);
        Write("agentTerminalFilterRunning", running ? "1" : null);
        Write("agentTerminalFilterPaused", paused ? "1" : null);
    }

    public static FleetMate.Core.Services.Terminal.TerminalSessionSort TerminalSort =>
        FleetMate.Core.Services.Terminal.TerminalSessionSortNames.Parse(Read("agentTerminalSortMode"));

    public static void SetTerminalSort(FleetMate.Core.Services.Terminal.TerminalSessionSort sort) =>
        Write("agentTerminalSortMode", sort == FleetMate.Core.Services.Terminal.TerminalSessionSort.Manual
            ? null : FleetMate.Core.Services.Terminal.TerminalSessionSortNames.Key(sort));

    public static bool SetupCompleted => Read("SetupCompleted") == "1";

    public static void MarkSetupCompleted() => Write("SetupCompleted", "1");

    public static bool TicketsBadgesEnabled(bool managedDefault) => Read("tickets.showInboxBadges") switch
    {
        "1" => true,
        "0" => false,
        _ => managedDefault
    };

    public static void SetTicketsBadgesEnabled(bool on) => Write("tickets.showInboxBadges", on ? "1" : "0");

    /// <summary>How ticket bodies are edited, Rich Text or Markdown (<c>tickets.editor.mode</c>, the macOS app's key).</summary>
    public static Models.Tickets.TdxEditMode TicketsEditorMode =>
        Models.Tickets.TdxEditModePreference.FromKey(Read("tickets.editor.mode"));

    public static void SetTicketsEditorMode(Models.Tickets.TdxEditMode mode) =>
        Write("tickets.editor.mode", Models.Tickets.TdxEditModePreference.Key(mode));

    /// <summary>
    /// Load images from sites other than TeamDynamix in ticket comments
    /// (<c>tickets.loadExternalImages</c>, the macOS app's key). Off until
    /// turned on: loading one tells that site the ticket was opened.
    /// </summary>
    public static bool TicketsLoadExternalImages => Read("tickets.loadExternalImages") == "1";

    public static void SetTicketsLoadExternalImages(bool on) => Write("tickets.loadExternalImages", on ? "1" : null);

    public static bool TicketsAssignedToMe => Read("tickets.assignedToMe") == "1";

    public static void SetTicketsAssignedToMe(bool on) => Write("tickets.assignedToMe", on ? "1" : null);

    /// <summary>The Inbox sidebar opens expanded until it is collapsed, then stays as left.</summary>
    public static bool TicketsInboxSidebarVisible => Read("tickets.inboxSidebarVisible") != "0";

    public static void SetTicketsInboxSidebarVisible(bool on) => Write("tickets.inboxSidebarVisible", on ? null : "0");

    /// <summary>The Inbox lists only unread comments (<c>tickets.inboxUnreadOnly</c>, the macOS app's key).</summary>
    public static bool TicketsInboxUnreadOnly => Read("tickets.inboxUnreadOnly") == "1";

    public static void SetTicketsInboxUnreadOnly(bool on) => Write("tickets.inboxUnreadOnly", on ? "1" : null);

    public static double? TicketsInboxSidebarWidth =>
        double.TryParse(Read("tickets.inboxSidebarWidth"), System.Globalization.NumberStyles.Float,
            System.Globalization.CultureInfo.InvariantCulture, out var value) && double.IsFinite(value) ? value : null;

    public static void SetTicketsInboxSidebarWidth(double width) =>
        Write("tickets.inboxSidebarWidth", width.ToString(System.Globalization.CultureInfo.InvariantCulture));

    /// <summary>The Tickets list's column order and widths, as <see cref="FleetMate.Core.Models.Tickets.TicketListColumnLayout"/> JSON.</summary>
    public static string? TicketsListColumns => Read("tickets.listColumns");

    public static void SetTicketsListColumns(string? json) => Write("tickets.listColumns", json);

    /// <summary>Pulls sections per repository instead of one list by last modified.</summary>
    public static bool PullsGroupedByRepository => Read("development.pulls.grouped") == "1";

    public static void SetPullsGroupedByRepository(bool on) => Write("development.pulls.grouped", on ? "1" : null);

    /// <summary>Pulls least recently modified first instead of most.</summary>
    public static bool PullsOldestFirst => Read("development.pulls.oldestFirst") == "1";

    public static void SetPullsOldestFirst(bool on) => Write("development.pulls.oldestFirst", on ? "1" : null);

    /// <summary>The repository Pulls is filtered to, "owner/repo" or "Project/Repo"; null for all.</summary>
    public static string? PullsRepository => Read("development.pulls.repository") is { Length: > 0 } repo ? repo : null;

    public static void SetPullsRepository(string? repository) => Write("development.pulls.repository", repository);

    /// <summary>How the Projects queries list orders its queries.</summary>
    public static QueryListOrder QueriesOrder => QueryListOrders.Parse(Read("queriesList.order"));

    /// <summary>The direction of <see cref="QueriesOrder"/>; unset means that order's natural direction.</summary>
    public static bool QueriesOrderAscending => Read("queriesList.orderAscending") switch
    {
        "1" => true,
        "0" => false,
        _ => QueriesOrder.DefaultAscending()
    };

    public static void SetQueriesOrder(QueryListOrder order, bool ascending)
    {
        Write("queriesList.order", order == QueryListOrders.Default ? null : order.StorageValue());
        Write("queriesList.orderAscending", ascending == order.DefaultAscending() ? null : ascending ? "1" : "0");
    }

    /// <summary>Repository groups Pulls shows collapsed, one key per line; null when none.</summary>
    public static string? PullsCollapsedGroups => Read("development.pulls.collapsedGroups");

    public static void SetPullsCollapsedGroups(string? keys) => Write("development.pulls.collapsedGroups", keys);

    /// <summary>Pull request and commit changes side by side (the default) or inline.</summary>
    public static DiffLayout DiffLayout => DiffLayouts.Parse(Read("diffLayout"));

    public static void SetDiffLayout(DiffLayout layout) =>
        Write("diffLayout", layout == DiffLayouts.Default ? null : DiffLayouts.Format(layout));

    private static string? Read(string name)
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RegistryPath);
            return key?.GetValue(name)?.ToString();
        }
        catch (Exception ex)
        {
            Log.Debug(ex, "[prefs] Could not read {Name}", name);
            return null;
        }
    }

    /// <summary>Write a value, or remove it when <paramref name="value"/> is null so the default applies.</summary>
    private static void Write(string name, string? value)
    {
        try
        {
            using var key = Registry.CurrentUser.CreateSubKey(RegistryPath);
            if (value == null) key.DeleteValue(name, throwOnMissingValue: false);
            else key.SetValue(name, value);
        }
        catch (Exception ex)
        {
            Log.Debug(ex, "[prefs] Could not save {Name}", name);
        }
        Changed?.Invoke();
    }
}
