using FleetMate.Core.Inventory;
using FleetMate.Core.Knowledge;
using FleetMate.Core.Links;
using FleetMate.WinUI.Pages.Development.Shared;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.Storage.Streams;
using Windows.System;

namespace FleetMate.WinUI.Pages.Knowledge;

/// <summary>
/// A Handbook page read inside FleetMate: the same text staff read on the site,
/// from FleetMate's own copy of main (macOS parity). One non-modal window is
/// reused, so following several cards does not pile up windows. A link to another
/// Handbook page opens in the same window, with Back; an http(s) link opens in the
/// browser through <see cref="ExternalBrowser"/>, and anything else is dropped
/// (see <see cref="HandbookLinks"/>).
///
/// <code>
/// HandbookReaderWindow.Open(page);
/// </code>
/// </summary>
internal sealed class HandbookReaderWindow : Window
{
    private static HandbookReaderWindow? _open;
    private readonly HandbookReaderPanel _panel = new();

    /// <summary>Show <paramref name="page"/> in the one reader window, bringing it forward; the trail starts over.</summary>
    public static void Open(HandbookPage page)
    {
        if (_open == null)
        {
            _open = new HandbookReaderWindow();
            _open.Closed += (_, _) => _open = null;
        }
        else if (_open.AppWindow.Presenter is OverlappedPresenter { State: OverlappedPresenterState.Minimized } presenter)
        {
            presenter.Restore();
        }
        _open._panel.Show(page, follow: false);
        _open.Activate();
    }

    private HandbookReaderWindow()
    {
        Title = "Handbook";
        AppWindow.Resize(new Windows.Graphics.SizeInt32(860, 760));
        var icon = Path.Combine(AppContext.BaseDirectory, "Assets", Core.Config.AppEdition.Current.IconFile);
        if (File.Exists(icon)) AppWindow.SetIcon(icon);
        _panel.TitleChanged += title => Title = title;
        _panel.CloseRequested += Close;
        if (App.Current.Window?.CurrentTheme is { } theme) _panel.RequestedTheme = theme;
        Content = _panel;
    }
}

/// <summary>
/// The reader's content: header with Back, the page's title, breadcrumb and
/// last edit, and its Markdown. The window hosts it, and so does the QA capture,
/// which can only render what is in the main window's XAML root.
/// </summary>
internal sealed class HandbookReaderPanel : UserControl
{
    private readonly HandbookReaderHistory _history = new();
    private readonly Grid _root = new();
    private readonly Button _back = new() { IsEnabled = false, Content = new FontIcon { Glyph = "\uE72B", FontSize = 14 } };
    private readonly Button _openOnSite = new() { Content = "Open on Site", VerticalAlignment = VerticalAlignment.Top };
    private readonly TextBlock _title = new() { TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true };
    private readonly TextBlock _breadcrumb = new() { TextWrapping = TextWrapping.Wrap };
    private readonly TextBlock _modified = new() { TextWrapping = TextWrapping.Wrap };
    private readonly MarkdownView _view = new();
    private readonly ScrollViewer _scroller = new() { VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
    private Uri? _siteUrl;

    /// <summary>The window title the shown page asks for.</summary>
    public event Action<string>? TitleChanged;

    /// <summary>Escape was pressed.</summary>
    public event Action? CloseRequested;

    public HandbookReaderPanel()
    {
        _title.Style = ResStyle("SubtitleTextBlockStyle");
        _breadcrumb.Style = ResStyle("CaptionTextBlockStyle");
        _breadcrumb.Foreground = Theme("TextFillColorSecondaryBrush");
        _modified.Style = ResStyle("CaptionTextBlockStyle");
        _modified.Foreground = Theme("TextFillColorSecondaryBrush");
        AutomationProperties.SetHeadingLevel(_title, Microsoft.UI.Xaml.Automation.Peers.AutomationHeadingLevel.Level1);

        AutomationProperties.SetAutomationId(_back, "HandbookReaderBack");
        AutomationProperties.SetName(_back, "Back");
        ToolTipService.SetToolTip(_back, "Back (Alt+Left)");
        _back.Click += (_, _) => GoBack();
        _back.KeyboardAccelerators.Add(new KeyboardAccelerator { Key = VirtualKey.Left, Modifiers = VirtualKeyModifiers.Menu });

        AutomationProperties.SetAutomationId(_openOnSite, "HandbookReaderOpenOnSite");
        ToolTipService.SetToolTip(_openOnSite, "Open this page on the Handbook site");
        _openOnSite.Click += (_, _) => { if (_siteUrl != null) ExternalBrowser.Open(_siteUrl.AbsoluteUri); };

        _view.LinkHandler = OnLink;
        _view.ImageFactory = Picture;

        var heading = new StackPanel { Spacing = 2, Children = { _title, _breadcrumb } };
        var header = new Grid
        {
            Padding = new Thickness(18, 14, 18, 10),
            ColumnSpacing = 8,
            ColumnDefinitions =
            {
                new ColumnDefinition { Width = GridLength.Auto },
                new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) },
                new ColumnDefinition { Width = GridLength.Auto },
            },
            Children = { _back, heading, _openOnSite },
        };
        _back.VerticalAlignment = VerticalAlignment.Top;
        Grid.SetColumn(heading, 1);
        Grid.SetColumn(_openOnSite, 2);

        _scroller.Content = new StackPanel { Spacing = 8, Padding = new Thickness(18, 10, 18, 16), Children = { _modified, _view } };
        var rule = new Border
        {
            Height = 1,
            Background = Theme("DividerStrokeColorDefaultBrush"),
        };
        _root.Background = Theme("ApplicationPageBackgroundThemeBrush");
        _root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        _root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        _root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        _root.Children.Add(header);
        _root.Children.Add(rule);
        _root.Children.Add(_scroller);
        Grid.SetRow(rule, 1);
        Grid.SetRow(_scroller, 2);
        var escape = new KeyboardAccelerator { Key = VirtualKey.Escape };
        escape.Invoked += (_, e) => { e.Handled = true; CloseRequested?.Invoke(); };
        _root.KeyboardAccelerators.Add(escape);
        Content = _root;
    }

    private static Style ResStyle(string key) => (Style)Application.Current.Resources[key];
    private static Microsoft.UI.Xaml.Media.Brush Theme(string key) => (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources[key];

    /// <summary>A link in the page: another Handbook page opens here, an http(s) link in the browser, anything else is dropped.</summary>
    private void OnLink(string href)
    {
        var services = App.Services;
        var action = HandbookLinks.Classify(href, _history.Current, services.HandbookIndex, services.Config.HandbookSiteUrl);
        switch (action.Kind)
        {
            case HandbookLinkKind.OpenPage when action.Page != null:
                Show(action.Page, follow: true);
                break;
            case HandbookLinkKind.OpenInBrowser when action.Url != null:
                ExternalBrowser.Open(action.Url.AbsoluteUri);
                break;
        }
    }

    /// <summary>
    /// A picture in the page, from FleetMate's own copy of the Handbook only: the
    /// address is resolved by <see cref="HandbookImages"/>, which refuses anything
    /// outside the copy and every remote address. Null (the alt text shows) for those.
    /// </summary>
    private UIElement? Picture(string source, string alt)
    {
        if (_history.Current is not { } page) return null;
        var services = App.Services;
        var path = services.DemoMode
            ? HandbookImages.Resolve(InventoryDemoData.HandbookImageRoot(), page.Path, source)
            : services.Handbook?.ImagePath(page, source);
        if (path == null) return null;
        var image = new Image { MaxWidth = 640, Stretch = Microsoft.UI.Xaml.Media.Stretch.Uniform, HorizontalAlignment = HorizontalAlignment.Left };
        var name = alt.Length > 0 ? alt : "Image";
        AutomationProperties.SetName(image, name);
        ToolTipService.SetToolTip(image, name);
        _ = LoadPictureAsync(image, path);
        return image;
    }

    private static async Task LoadPictureAsync(Image image, string path)
    {
        try
        {
            var bytes = await File.ReadAllBytesAsync(path);
            using var stream = new InMemoryRandomAccessStream();
            using (var writer = new DataWriter(stream))
            {
                writer.WriteBytes(bytes);
                await writer.StoreAsync();
                writer.DetachStream();
            }
            stream.Seek(0);
            var bitmap = new BitmapImage();
            await bitmap.SetSourceAsync(stream);
            image.Source = bitmap;
        }
        catch (Exception ex)
        {
            Serilog.Log.Debug(ex, "[handbook] Could not show an image");
        }
    }

    private void GoBack()
    {
        if (_history.Back() is { } page) Render(page);
    }

    public void Show(HandbookPage page, bool follow)
    {
        var store = App.Services.Handbook;
        var full = store is { IsConfigured: true } ? store.FullPage(page) : page;
        _siteUrl = store?.SiteUrl(full);
        if (follow) _history.Follow(full);
        else _history.Start(full);
        Render(full);
    }

    private void Render(HandbookPage page)
    {
        var store = App.Services.Handbook;
        _siteUrl = store?.SiteUrl(page);
        TitleChanged?.Invoke($"{page.Title} · Handbook");
        _title.Text = page.Title;
        _breadcrumb.Text = string.IsNullOrEmpty(page.Breadcrumb) ? "Handbook" : $"Handbook › {page.Breadcrumb}";
        _modified.Text = page.LastModified is { } date
            ? $"Updated {date}{(page.LastModifiedBy is { } by ? $" by {by}" : "")}"
            : "";
        _modified.Visibility = _modified.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        _openOnSite.Visibility = _siteUrl != null ? Visibility.Visible : Visibility.Collapsed;
        _back.IsEnabled = _history.CanGoBack;
        _view.Show(page.Body);
        _scroller.ChangeView(null, 0, null, disableAnimation: true);
    }
}
