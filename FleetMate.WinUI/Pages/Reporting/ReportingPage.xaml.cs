using FleetMate.Core.Development;
using FleetMate.Core.Models.Reporting;
using FleetMate.Core.Reporting;
using FleetMate.WinUI.Shell;
using FleetMate.WinUI.Shell.Widgets;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Navigation;
using Serilog;

namespace FleetMate.WinUI.Pages.Reporting;

/// <summary>One device row: what the list shows, already worded.</summary>
public sealed class ReportingRow(Device device, DateTime nowUtc, bool wide)
{
    public Device Device { get; } = device;
    public string Name => Device.DisplayName;
    public string Serial => Device.SerialNumber;
    public string Os => string.IsNullOrWhiteSpace(Device.OsVersion) ? "—" : Device.OsVersion;
    public string Owner => string.IsNullOrWhiteSpace(Device.Owner) ? "—" : Device.Owner;
    public string LastSeen => ReportingDevices.LastSeenText(Device.LastSeen, nowUtc);
    public Brush SeenBrush => (Brush)Application.Current.Resources[ReportingDevices.IsStale(Device, nowUtc)
        ? "SystemFillColorCautionBrush" : "SystemFillColorSuccessBrush"];
    public Visibility WideColumns => wide ? Visibility.Visible : Visibility.Collapsed;
    public GridLength OsWidth => wide ? new GridLength(1.5, GridUnitType.Star) : new GridLength(0);
    public double OsMinWidth => wide ? 160 : 0;
    public GridLength OwnerWidth => wide ? new GridLength(1.5, GridUnitType.Star) : new GridLength(0);
    public double OwnerMinWidth => wide ? 150 : 0;
    public string AccessibleName => $"{Name}, {Serial}, last seen {LastSeen}";
}

/// <summary>
/// The Reporting tab, partial by design. FleetMate.GUI hosts the ReportMate
/// dashboard itself, a WPF library that WinUI cannot host; this page lists
/// ReportMate's devices natively (search, last seen, a summary of the one
/// selected) and the widget strip's figures, and hands every full report to
/// the ReportMate app through a <c>reportmate://</c> link. A full WinUI port
/// of the dashboard belongs to the ReportMate project.
/// </summary>
public sealed partial class ReportingPage : Page, ICaptureViews
{
    private const string Tab = "Reporting";
    private ShellServices? _bound;
    private bool _wide = true;
    private string _search = "";
    private List<Device> _visible = new();
    private Device? _selected;

    public ReportingPage()
    {
        InitializeComponent();
        MainWindow.SearchChanged += (_, text) =>
        {
            _search = text;
            if (IsLoaded) Render();
        };
        MainWindow.SearchSubmitted += (_, text) =>
        {
            if (!IsLoaded) return;
            _search = text;
            Render();
            if (ReportingDevices.BestMatch(_visible, text) is { } best) Select(best);
        };
    }

    protected override async void OnNavigatedTo(NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);
        Bind(App.Services);
        Render();
        await App.Services.LoadReportingDevicesAsync();
        await TakePendingLinkAsync();
    }

    /// <summary>Follow <paramref name="services"/>; a configuration reload replaces them while this page is cached.</summary>
    private void Bind(ShellServices services)
    {
        if (ReferenceEquals(_bound, services)) return;
        if (_bound == null) WidgetStrip.Changed += tab => { if (tab == Tab) RenderGraphs(); };
        else
        {
            _bound.CacheChanged -= OnCacheChanged;
            _bound.ReportingLinkRequested -= OnLinkRequested;
        }
        _bound = services;
        services.CacheChanged += OnCacheChanged;
        services.ReportingLinkRequested += OnLinkRequested;
    }

    private void OnCacheChanged(string key)
    {
        if (key == Tab) Render();
    }

    /// <summary>A link while the page shows; otherwise it waits for the page to load.</summary>
    private async void OnLinkRequested()
    {
        if (IsLoaded) await TakePendingLinkAsync();
    }

    private async void Refresh_Click(object sender, RoutedEventArgs e) => await App.Services.LoadReportingDevicesAsync(force: true);

    private async void RefreshAccelerator_Invoked(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
    {
        args.Handled = true;
        await App.Services.LoadReportingDevicesAsync(force: true);
    }

    // MARK: - List

    private void Render()
    {
        var services = App.Services;
        var all = services.ReportingDevices;
        var now = DateTime.UtcNow;
        _visible = ReportingDevices.Filter(all, _search);
        var keep = _selected?.SerialNumber;
        DeviceList.ItemsSource = _visible.Select(d => new ReportingRow(d, now, _wide)).ToList();
        LoadingRing.IsActive = services.IsCacheLoading("Reporting");
        CountText.Text = all.Count == 0 ? "" : _visible.Count == all.Count ? $"{all.Count} devices" : $"{_visible.Count} of {all.Count} devices";

        if (!services.ReportingConfigured)
            ShowEmpty(ReportingSetupHint.Text(hasUrl: false, audience: null));
        else if (services.ReportingError is { } error && all.Count == 0)
            ShowEmpty(error);
        else if (all.Count > 0 && _visible.Count == 0)
            ShowEmpty("No devices match the search.");
        else
            EmptyText.Visibility = Visibility.Collapsed;

        if (keep != null && _visible.FirstOrDefault(d => d.SerialNumber == keep) is { } again) Select(again);
        else if (keep != null) CloseDetail();
        RenderGraphs();
    }

    private void ShowEmpty(string text)
    {
        EmptyText.Text = text;
        EmptyText.Visibility = Visibility.Visible;
    }

    private void DeviceList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (DeviceList.SelectedItem is ReportingRow row) ShowDetail(row.Device);
    }

    private void Select(Device device)
    {
        var row = (DeviceList.ItemsSource as IEnumerable<ReportingRow>)?.FirstOrDefault(r => r.Device.SerialNumber == device.SerialNumber);
        if (row == null) return;
        DeviceList.SelectedItem = row;
        DeviceList.ScrollIntoView(row);
        ShowDetail(device);
    }

    // MARK: - Detail

    private void ShowDetail(Device device)
    {
        _selected = device;
        DetailTitle.Text = device.DisplayName;
        DetailSubtitle.Text = string.Join(" · ", new[] { device.Model, device.OsVersion }.Where(s => !string.IsNullOrWhiteSpace(s)));
        DetailRows.Children.Clear();
        foreach (var (label, value) in ReportingDevices.Details(device, DateTime.UtcNow))
        {
            var row = new Grid
            {
                ColumnSpacing = 12,
                ColumnDefinitions = { new() { Width = new GridLength(120) }, new() { Width = new GridLength(1, GridUnitType.Star) } },
            };
            row.Children.Add(new TextBlock
            {
                Text = label, Style = Res("CaptionTextBlockStyle"), Foreground = Theme("TextFillColorSecondaryBrush"),
                TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 2, 0, 0),
            });
            var text = new TextBlock { Text = value, Style = Res("BodyTextBlockStyle"), TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true };
            Grid.SetColumn(text, 1);
            row.Children.Add(text);
            DetailRows.Children.Add(row);
        }
        DetailCard.Visibility = Visibility.Visible;
        LayoutDetail();
    }

    private void CloseDetail()
    {
        _selected = null;
        DetailCard.Visibility = Visibility.Collapsed;
        DeviceList.SelectedItem = null;
        LayoutDetail();
    }

    private void CloseDetail_Click(object sender, RoutedEventArgs e) => CloseDetail();

    private async void OpenReport_Click(object sender, RoutedEventArgs e)
    {
        if (_selected != null) await OpenAsync(ReportingDevices.ReportLink(_selected.SerialNumber));
    }

    private async void OpenInstalls_Click(object sender, RoutedEventArgs e)
    {
        if (_selected != null) await OpenAsync(ReportingDevices.ReportLink(_selected.SerialNumber, "installs"));
    }

    private async void OpenEvents_Click(object sender, RoutedEventArgs e)
    {
        if (_selected != null) await OpenAsync(ReportingDevices.ReportLink(_selected.SerialNumber, "events"));
    }

    private void CopyLink_Click(object sender, RoutedEventArgs e)
    {
        if (_selected == null) return;
        Development.DevelopmentUi.Copy(ReportingDevices.ReportLink(_selected.SerialNumber));
        ShowNotice("Link copied to the clipboard.", InfoBarSeverity.Success);
    }

    private async void OpenDashboard_Click(object sender, RoutedEventArgs e) => await OpenAsync("reportmate://dashboard");

    /// <summary>
    /// Hand <paramref name="link"/> to the ReportMate app. In a demo nothing
    /// leaves the app; without the app installed, say so.
    /// </summary>
    private async Task OpenAsync(string link)
    {
        if (App.Services.DemoMode)
        {
            ShowNotice($"Demo mode: {link} was not opened.", InfoBarSeverity.Informational);
            return;
        }
        try
        {
            if (await Windows.System.Launcher.LaunchUriAsync(new Uri(link))) return;
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "[reporting] Could not open {Link}", link);
        }
        ShowNotice("The ReportMate app isn't installed here, so its full report can't open. Install ReportMate for Windows to read it.",
            InfoBarSeverity.Warning);
    }

    private void ShowNotice(string message, InfoBarSeverity severity)
    {
        Notice.Message = message;
        Notice.Severity = severity;
        Notice.IsOpen = true;
    }

    /// <summary>A <c>fleetmate://reporting/…</c> link: select the device it names, and open the page in ReportMate.</summary>
    private async Task TakePendingLinkAsync()
    {
        if (App.Services.PendingReportingPage is not { } page) return;
        App.Services.PendingReportingPage = null;
        var serial = page.StartsWith("reportmate://device/", StringComparison.OrdinalIgnoreCase)
            ? Uri.UnescapeDataString(page["reportmate://device/".Length..].Split('?', '/')[0])
            : null;
        if (serial != null && App.Services.ReportingDevices.FirstOrDefault(d => d.SerialNumber.Equals(serial, StringComparison.OrdinalIgnoreCase)) is { } device)
        {
            _search = "";
            Render();
            Select(device);
        }
        await OpenAsync(page);
    }

    // MARK: - Layout

    private void Root_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        var wide = e.NewSize.Width >= 1100;
        GraphsScroller.MaxHeight = Math.Max(180, e.NewSize.Height * 0.4);
        if (wide != _wide)
        {
            _wide = wide;
            OsHeader.Visibility = OwnerHeader.Visibility = wide ? Visibility.Visible : Visibility.Collapsed;
            OsHeaderColumn.Width = wide ? new GridLength(1.5, GridUnitType.Star) : new GridLength(0);
            OsHeaderColumn.MinWidth = wide ? 160 : 0;
            OwnerHeaderColumn.Width = wide ? new GridLength(1.5, GridUnitType.Star) : new GridLength(0);
            OwnerHeaderColumn.MinWidth = wide ? 150 : 0;
            Render();
        }
        LayoutDetail();
    }

    /// <summary>The detail beside the list when there is room, over it when there is not.</summary>
    private void LayoutDetail()
    {
        var open = DetailCard.Visibility == Visibility.Visible;
        var beside = open && ActualWidth >= 900;
        DetailColumn.Width = open ? beside ? new GridLength(400) : new GridLength(1, GridUnitType.Star) : new GridLength(0);
        ListColumn.Width = open && !beside ? new GridLength(0) : new GridLength(1, GridUnitType.Star);
        ListCard.Visibility = open && !beside ? Visibility.Collapsed : Visibility.Visible;
    }

    // MARK: - Graphs

    private void RenderGraphs()
    {
        FrameworkElement? content = null;
        if (WidgetStrip.IsShown(Tab))
        {
            var cards = ReportingGraphCards.Build(App.Services.ReportingDevices, App.Services.IsCacheLoading("Reporting"), DateTime.UtcNow);
            content = WidgetStrip.Build(Tab, cards, OpenFilter);
        }
        GraphsHost.Content = content;
        GraphsScroller.Visibility = content != null ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <summary>An operating system or manufacturer searches the list for it; Not Seen shows the stale devices first.</summary>
    private void OpenFilter(GraphFilter filter)
    {
        if (filter.Category == ReportingGraphCategory.Search) SetSearch(filter.Value);
        else if (filter.Category == ReportingGraphCategory.Stale)
        {
            SetSearch("");
            var stale = _visible.Where(d => ReportingDevices.IsStale(d, DateTime.UtcNow)).ToList();
            if (stale.FirstOrDefault() is { } first) Select(first);
        }
    }

    /// <summary>Type into the toolbar search, which filters the list through <see cref="MainWindow.SearchChanged"/>.</summary>
    private void SetSearch(string value)
    {
        if (App.Current.Window?.Content is FrameworkElement root && root.FindName("SearchBox") is AutoSuggestBox box) box.Text = value;
        else
        {
            _search = value;
            Render();
        }
    }

    // MARK: - QA capture

    public IReadOnlyList<string> CaptureViews { get; } = new[] { "graphs", "detail" };

    public Task ShowCaptureViewAsync(string view)
    {
        WidgetStrip.SetShown(Tab, view == "graphs");
        RenderGraphs();
        if (view == "detail" && _visible.FirstOrDefault() is { } first) Select(first);
        else CloseDetail();
        return Task.CompletedTask;
    }

    private static Brush Theme(string key) => (Brush)Application.Current.Resources[key];

    private static Style Res(string key) => (Style)Application.Current.Resources[key];
}
