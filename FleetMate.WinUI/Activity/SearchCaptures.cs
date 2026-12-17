using FleetMate.Core.Shared;

namespace FleetMate.WinUI.Activity;

/// <summary>
/// The QA capture of the toolbar search in All scope: the chip reads All and
/// the field holds a demo query. Every other capture shows it in a tab's own
/// scope. Only at widths where the field sits in the title bar; below that it
/// is a button whose flyout a capture cannot draw, and neither is the
/// suggestion list, which is a popup.
/// </summary>
internal static class SearchCaptures
{
    public static async Task RunAsync(MainWindow window, TimeSpan settle, Func<string, Task> capture)
    {
        if (window.SearchIsCompact) return;
        var tab = window.Tabs.FirstOrDefault(ToolbarSearchScopes.HasTabFilter);
        if (tab == null) return;
        window.ShowPanel(tab);
        window.ShowSearchForCapture("DEMO");
        try
        {
            await Task.Delay(settle);
            await capture("search-all");
        }
        finally
        {
            window.ShowSearchForCapture(null);
        }
    }
}
