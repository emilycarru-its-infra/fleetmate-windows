using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace FleetMate.WinUI.Pages.Knowledge;

/// <summary>
/// The QA capture's views of the Handbook reader. The reader is a window of its
/// own, which is not part of the XAML root a capture renders, so its content is
/// shown over the whole window instead: a page opened from a card, then the page
/// a link inside it led to (with Back enabled). Runs on demo data.
/// </summary>
internal static class HandbookCaptures
{
    public static async Task RunAsync(MainWindow window, TimeSpan settle, Func<string, Task> capture)
    {
        if (window.CaptureRoot is not Grid root || App.Services.HandbookIndex is not { } index) return;
        var first = index.Related(new[] { "widget-api" }).FirstOrDefault(p => p.Path.EndsWith("widget-api.md"));
        var linked = index.Related(new[] { "release checklist" }).FirstOrDefault();
        if (first == null || linked == null) return;

        var panel = new HandbookReaderPanel();
        Grid.SetRowSpan(panel, Math.Max(1, root.RowDefinitions.Count));
        root.Children.Add(panel);
        try
        {
            panel.Show(first, follow: false);
            await Task.Delay(settle);
            await capture("handbook-reader");

            panel.Show(linked, follow: true);
            await Task.Delay(settle);
            await capture("handbook-reader-followed");
        }
        finally
        {
            root.Children.Remove(panel);
        }
    }
}
