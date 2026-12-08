using FleetMate.Core.Config;
using FleetMate.Core.Navigation;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Automation.Provider;
using Microsoft.UI.Xaml.Controls;

namespace FleetMate.WinUI.Shell;

/// <summary>
/// A tab with sub-tabs (Development's Pulls and Commits, Identity's groups and
/// users). The window records the one showing as part of where Back returns to.
/// </summary>
internal interface IShellSections
{
    /// <summary>The sub-tab showing, or null when the tab has none.</summary>
    string? CurrentSection { get; }

    /// <summary>Show the sub-tab named <paramref name="section"/>; false when it is not there.</summary>
    bool ShowSection(string section);

    /// <summary>Raised after the sub-tab changes, however it was chosen.</summary>
    event EventHandler? SectionChanged;
}

/// <summary>A page that handles a shortcut itself; the others are reached by their control names.</summary>
internal interface IPageCommands
{
    /// <summary>True when the page acted on the shortcut.</summary>
    bool Execute(AppShortcut shortcut);
}

internal static class PageCommands
{
    /// <summary>
    /// Run a page-level shortcut on <paramref name="page"/>. Pages share control
    /// names (RefreshButton, FiltersButton, ClearFiltersButton), so most need
    /// no code of their own. False when the page has nothing for it.
    /// </summary>
    internal static bool Execute(Page? page, AppShortcut shortcut)
    {
        if (page == null) return false;
        if (page is IPageCommands own && own.Execute(shortcut)) return true;
        return shortcut switch
        {
            AppShortcut.Refresh => Invoke(page, "RefreshButton"),
            AppShortcut.ToggleFilters => Invoke(page, "FiltersButton"),
            AppShortcut.ClearFilters => Invoke(page, "ClearFiltersButton"),
            _ => false,
        };
    }

    /// <summary>Press the named control as a click would, through its automation peer.</summary>
    private static bool Invoke(FrameworkElement page, string name)
    {
        if (page.FindName(name) is not Control { IsEnabled: true, Visibility: Visibility.Visible } control) return false;
        var peer = FrameworkElementAutomationPeer.FromElement(control) ?? FrameworkElementAutomationPeer.CreatePeerForElement(control);
        if (peer?.GetPattern(PatternInterface.Invoke) is IInvokeProvider invoke)
        {
            invoke.Invoke();
            return true;
        }
        if (peer?.GetPattern(PatternInterface.Toggle) is IToggleProvider toggle)
        {
            toggle.Toggle();
            return true;
        }
        if (peer?.GetPattern(PatternInterface.ExpandCollapse) is IExpandCollapseProvider expand)
        {
            expand.Expand();
            return true;
        }
        return false;
    }
}

/// <summary>
/// The text size (Settings, Appearance; Ctrl+Plus, Ctrl+Minus, Ctrl+0). It is
/// the saved <see cref="UserPreferences.TextScale"/>, the same value
/// FleetMate.GUI keeps; demo mode holds it in memory so a capture never
/// touches the operator's settings.
/// </summary>
internal static class TextScaleState
{
    private static double? _demo;

    /// <summary>Raised with the new scale after it changes.</summary>
    public static event Action<double>? Changed;

    public static double Current => App.Services.DemoMode ? _demo ?? AppTextScale.Default : UserPreferences.TextScale;

    public static void Set(double value)
    {
        value = AppTextScale.Clamp(value);
        if (Math.Abs(value - Current) < 0.001) return;
        if (App.Services.DemoMode) _demo = value;
        else UserPreferences.SetTextScale(value);
        Changed?.Invoke(value);
    }
}
