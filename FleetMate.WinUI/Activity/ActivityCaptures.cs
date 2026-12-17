using FleetMate.Core.Services.Activity;
using FleetMate.WinUI.Shell;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace FleetMate.WinUI.Activity;

/// <summary>
/// The QA capture's views of Recent Activity and the Activity Log. A flyout
/// and a second window are not part of the window's XAML root, which is what
/// a capture renders, so each is shown in the root for the capture: the feed
/// over the tab it belongs to, the log over the whole window.
/// </summary>
internal static class ActivityCaptures
{
    /// <summary>
    /// Capture the feed of every tab that has one, then the Activity Log, by
    /// calling <paramref name="capture"/> with each view's name once it is
    /// showing. Runs on demo data.
    /// </summary>
    public static async Task RunAsync(MainWindow window, TimeSpan settle, Func<string, Task> capture)
    {
        if (window.CaptureRoot is not Grid root) return;

        foreach (var tab in window.Tabs.Where(t => RecentActivityFeed.HasFeed(t, Core.Config.AppEdition.Current)))
        {
            window.ShowPanel(tab);
            await Task.Delay(settle);
            var feed = new RecentActivityPanel();
            feed.Show(tab, _ => { }, () => { });
            var host = new Border
            {
                HorizontalAlignment = HorizontalAlignment.Right,
                VerticalAlignment = VerticalAlignment.Top,
                Margin = new Thickness(0, 48, 16, 0),
                Padding = new Thickness(16),
                Background = Themed("SolidBackgroundFillColorBaseBrush"),
                BorderBrush = Themed("SurfaceStrokeColorFlyoutBrush"),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(8),
                Child = feed,
            };
            await ShowAsync(root, host, settle, () => capture($"activity-feed-{tab.ToLowerInvariant()}"));
        }

        var log = new ActivityLogPanel();
        await ShowAsync(root, log, settle, async () =>
        {
            log.SelectFirstWithRequests();
            await Task.Delay(settle / 2);
            await capture("activity-log");
        });
    }

    private static async Task ShowAsync(Grid root, UIElement element, TimeSpan settle, Func<Task> capture)
    {
        Grid.SetRowSpan((FrameworkElement)element, Math.Max(1, root.RowDefinitions.Count));
        root.Children.Add(element);
        try
        {
            await Task.Delay(settle);
            await capture();
        }
        finally
        {
            root.Children.Remove(element);
        }
    }

    private static Brush Themed(string key) =>
        Application.Current.Resources.TryGetValue(key, out var value) && value is Brush brush
            ? brush
            : (Brush)Application.Current.Resources["ApplicationPageBackgroundThemeBrush"];
}
