using FleetMate.Core.Config;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Navigation;

namespace FleetMate.WinUI.Pages;

/// <summary>
/// A tab with no page: an edition's placeholder says what the tab will show
/// (its summary, then its detail lines, as the Mac apps' TabPlaceholderView
/// does), and a module not yet ported to the WinUI app says that.
/// </summary>
public sealed partial class PlaceholderPage : Page
{
    public PlaceholderPage() => InitializeComponent();

    protected override void OnNavigatedTo(NavigationEventArgs e)
    {
        var tab = AppTabs.Describe(AppEdition.Current, e.Parameter as string ?? string.Empty);
        Heading.Text = tab.Title;
        if (tab.Glyph.Length > 0 && tab.IsPlaceholder) TabGlyph.Glyph = tab.Glyph;
        Summary.Text = tab.Summary ?? "";
        Summary.Visibility = tab.IsPlaceholder ? Visibility.Visible : Visibility.Collapsed;
        Details.ItemsSource = tab.Details;
        NotPorted.Visibility = tab.IsPlaceholder ? Visibility.Collapsed : Visibility.Visible;
    }
}
