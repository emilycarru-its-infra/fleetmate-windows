using FleetMate.Core.Knowledge;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;

namespace FleetMate.WinUI.Pages.Knowledge;

/// <summary>
/// The "Handbook" card: the pages about the thing on screen, found from the
/// words that describe it (macOS parity). Each opens in FleetMate's reader.
/// Null when the Handbook isn't configured or nothing relevant turns up, so the
/// card simply isn't there. Collapses from its header like an accordion: open by
/// default, and the choice is remembered between runs, as on FleetMate for Mac.
///
/// <code>
/// HandbookHost.Content = HandbookRelatedCard.Build(new[] { pr.Repository });
/// </code>
/// </summary>
internal static class HandbookRelatedCard
{
    /// <summary>Demo mode and the QA capture keep the choice in memory, so a capture never writes the person's own.</summary>
    private static readonly HandbookCardState DemoState = HandbookCardState.InMemory();

    private static HandbookCardState State => App.Services.DemoMode ? DemoState : HandbookCardState.Persistent;

    public static FrameworkElement? Build(IEnumerable<string> terms, int limit = 5)
    {
        if (App.Services.HandbookIndex is not { } index) return null;
        var pages = index.Related(terms, limit);
        if (pages.Count == 0) return null;

        var list = new StackPanel { Spacing = 2 };
        foreach (var page in pages)
        {
            var link = new HyperlinkButton
            {
                Content = new TextBlock { Text = page.Title, TextWrapping = TextWrapping.Wrap },
                Padding = new Thickness(0, 2, 0, 2),
                HorizontalAlignment = HorizontalAlignment.Left,
            };
            AutomationProperties.SetName(link, $"Open {page.Title} in the Handbook");
            ToolTipService.SetToolTip(link, page.Path);
            link.Click += (_, _) => HandbookReaderWindow.Open(page);
            var row = new StackPanel { Children = { link } };
            if (page.Breadcrumb.Length > 0)
                row.Children.Add(new TextBlock
                {
                    Text = page.Breadcrumb,
                    Style = (Style)Application.Current.Resources["CaptionTextBlockStyle"],
                    Foreground = (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources["TextFillColorSecondaryBrush"],
                    TextWrapping = TextWrapping.Wrap,
                });
            list.Children.Add(row);
        }

        var expander = new Expander
        {
            Header = "Handbook",
            Content = list,
            IsExpanded = State.IsExpanded(HandbookCardState.RelatedCard),
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
        };
        AutomationProperties.SetAutomationId(expander, "HandbookRelatedCard");
        ToolTipService.SetToolTip(expander, "Show or hide the Handbook pages");
        expander.Expanding += (_, _) => State.SetExpanded(HandbookCardState.RelatedCard, true);
        expander.Collapsed += (_, _) => State.SetExpanded(HandbookCardState.RelatedCard, false);
        return expander;
    }
}
