using FleetMate.Core.Config;
using FleetMate.Core.Services.Activity;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace FleetMate.WinUI.Activity;

/// <summary>
/// The Recent Activity feed for the tab showing: tickets, work items and
/// device syncs from the last day, assets and the inventory log from the last
/// week, pull request comments in Development. Each row opens its item through
/// its <c>fleetmate:</c> link, the route an outside link takes. What is listed
/// is decided in Core (<see cref="RecentActivityFeed"/>), so a tab the edition
/// lacks has no feed.
/// </summary>
public sealed partial class RecentActivityPanel : UserControl
{
    private string _tab = "";
    private Action<string>? _openLink;
    private Action? _close;

    public RecentActivityPanel()
    {
        InitializeComponent();
        ToolTipService.SetToolTip(ActivityLogButton, $"Every request {AppEdition.Current.Name} made, by what asked for it");
    }

    /// <summary>Visible when <paramref name="text"/> says something.</summary>
    public static Visibility Shown(string? text) => string.IsNullOrEmpty(text) ? Visibility.Collapsed : Visibility.Visible;

    /// <summary>
    /// Fill the feed for <paramref name="tab"/>. <paramref name="openLink"/>
    /// opens a row's link; <paramref name="close"/> dismisses whatever shows the panel.
    /// </summary>
    public async void Show(string? tab, Action<string> openLink, Action close)
    {
        _tab = tab ?? "";
        _openLink = openLink;
        _close = close;
        Render();

        // The inventory activity log is the one source not already cached.
        if (_tab == "Inventory" && AppEdition.Current.HasTab("Inventory"))
        {
            await App.Services.LoadSnipeActivityAsync();
            if (_tab == "Inventory") Render();
        }
    }

    private void Render()
    {
        var services = App.Services;
        HeaderText.Text = _tab.Length == 0 ? "Recent Activity" : $"Recent Activity · {AppTabs.Describe(AppEdition.Current, _tab).Title}";
        HideMineBox.Visibility = _tab == "Development" ? Visibility.Visible : Visibility.Collapsed;

        var error = services.AppError;
        AppErrorInfo.Message = error ?? "";
        AppErrorInfo.IsOpen = error != null;

        var items = RecentActivityFeed.Build(_tab, services.BuildActivitySources(), DateTime.UtcNow,
            HideMineBox.IsChecked == true, AppEdition.Current).Take(RecentActivityFeed.Limit).ToList();
        FeedList.ItemsSource = items;
        FeedList.Visibility = items.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
        EmptyText.Text = RecentActivityFeed.EmptyText(_tab, AppEdition.Current);
        EmptyText.Visibility = items.Count == 0 && error == null ? Visibility.Visible : Visibility.Collapsed;
    }

    private void FeedList_ItemClick(object sender, ItemClickEventArgs e)
    {
        if (e.ClickedItem is not ActivityItem { Link.Length: > 0 } item) return;
        _close?.Invoke();
        _openLink?.Invoke(item.Link);
    }

    private void HideMineBox_Click(object sender, RoutedEventArgs e) => Render();

    private void AppErrorInfo_CloseButtonClick(InfoBar sender, object args) => App.Services.ReportAppError(null);

    private void ActivityLogButton_Click(object sender, RoutedEventArgs e)
    {
        _close?.Invoke();
        ActivityLogWindow.ShowSingle();
    }
}
