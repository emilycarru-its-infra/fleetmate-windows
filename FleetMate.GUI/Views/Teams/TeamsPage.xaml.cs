using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using FleetMate.Core.Config;
using FleetMate.Core.Services.Teams;
using FleetMate.Core.Teams;
using FleetMate.GUI.Views.Shared;

namespace FleetMate.GUI.Views.Teams;

/// <summary>Search remains the primary action; the indexed channel directory makes the initial scope visible.</summary>
public partial class TeamsPage : Page, ITabSearch
{
    private readonly FleetMateConfig _config;
    private readonly TeamsSearchService _service;
    private IReadOnlyList<TeamsChannel> _channels = Array.Empty<TeamsChannel>();
    private CancellationTokenSource? _channelsRequest;
    private CancellationTokenSource? _searchRequest;
    private CancellationTokenSource? _threadRequest;
    private TeamsScope _scope = TeamsScope.All;
    private TeamsSearchHit? _selectedHit;
    private bool _channelsLoaded;
    private bool _defaultsApplied;
    private bool _buildingTree;
    private bool _sidebarShown = true;
    private double _sidebarWidth = 240;
    private bool _hasSearched;
    private bool _channelError;

    public TeamsPage()
    {
        InitializeComponent();
        _config = (Application.Current as App)?.Config ?? new FleetMateConfig();
        _service = TeamsSearchService.FromConfig(_config);
        Loaded += async (_, _) =>
        {
            if (!_channelsLoaded) await LoadChannelsAsync();
            UpdateLayoutMode();
        };
        SizeChanged += (_, _) => UpdateLayoutMode();
    }

    public TabSearchScope? SearchScope => new(QueryBox, "Search Teams channels", () => _ = SearchAsync());
    public event EventHandler? SearchScopeChanged { add { } remove { } }

    private async Task LoadChannelsAsync()
    {
        if (!_service.IsConfigured)
        {
            StatusText.Text = TeamsPresentation.NotConfigured;
            return;
        }
        _channelsRequest?.Cancel();
        var request = _channelsRequest = new CancellationTokenSource();
        StatusText.Text = TeamsPresentation.LoadingChannels;
        RetryButton.Visibility = Visibility.Collapsed;
        try
        {
            var payload = await _service.GetChannelsAsync(request.Token);
            if (request.IsCancellationRequested) return;
            _channels = payload.Value.Channels;
            _channelsLoaded = true;
            _channelError = false;
            BuildChannelTree();
            if (_channels.Count == 0) ChannelSummary.Text = TeamsPresentation.NoChannels;
            if (!_hasSearched) StatusText.Text = TeamsPresentation.SearchGuidance;
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            if (request.IsCancellationRequested) return;
            _channelError = true;
            StatusText.Text = TeamsPresentation.ChannelsFailed(ex);
            RetryButton.Visibility = Visibility.Visible;
        }
    }

    private void BuildChannelTree()
    {
        _buildingTree = true;
        try
        {
            ChannelTree.Items.Clear();
            var all = new TreeViewItem { Header = "All channels", Tag = TeamsScope.All };
            ChannelTree.Items.Add(all);
            TreeViewItem initial = all;
            var pinned = TeamsChannelScope.Pinned(_channels, _config.TeamsDefaultChannels);
            if (pinned.Count > 0)
            {
                var group = new TreeViewItem { Header = "Pinned channels", IsExpanded = true };
                foreach (var channel in pinned) group.Items.Add(ChannelItem(channel, true));
                ChannelTree.Items.Add(group);
            }
            foreach (var team in _channels.GroupBy(c => c.TeamId)
                         .OrderBy(g => g.Key == _config.TeamsDefaultTeam?.Trim() ? 0 : 1)
                         .ThenBy(g => g.First().TeamName, StringComparer.CurrentCultureIgnoreCase))
            {
                var name = TeamsText.OneLine(team.First().TeamName);
                var item = new TreeViewItem { Header = name, Tag = new TeamsScope(team.Key, null, name), IsExpanded = true };
                foreach (var channel in team.OrderBy(c => c.ChannelName, StringComparer.CurrentCultureIgnoreCase))
                    item.Items.Add(ChannelItem(channel, false));
                ChannelTree.Items.Add(item);
                if (team.Key == _scope.Team && _scope.Channel == null
                    || !_defaultsApplied && team.Key == _config.TeamsDefaultTeam?.Trim()) initial = item;
                if (_scope.Channel != null)
                    foreach (TreeViewItem child in item.Items)
                        if (child.Tag is TeamsScope { Channel: var id } && id == _scope.Channel) initial = child;
            }
            initial.IsSelected = true;
            initial.Dispatcher.BeginInvoke(new Action(initial.BringIntoView), System.Windows.Threading.DispatcherPriority.Loaded);
            if (initial.Tag is TeamsScope scope) _scope = scope;
            ShowScope();
            _defaultsApplied = true;
        }
        finally { _buildingTree = false; }
    }

    private static TreeViewItem ChannelItem(TeamsChannel channel, bool includeTeam) => new()
    {
        Header = TeamsText.OneLine(includeTeam ? $"{channel.TeamName} › {channel.ChannelName}" : channel.ChannelName),
        Tag = new TeamsScope(channel.TeamId, channel.ChannelId, TeamsText.OneLine($"{channel.TeamName} › {channel.ChannelName}")),
        ToolTip = $"{channel.Threads} indexed threads · latest activity {TeamsText.LocalTime(channel.LastActivityAt)}",
    };

    private async void OnChannelChanged(object sender, RoutedPropertyChangedEventArgs<object> e)
    {
        if (_buildingTree || e.NewValue is not TreeViewItem { Tag: TeamsScope scope }) return;
        _scope = scope;
        ShowScope();
        if (_hasSearched && !string.IsNullOrWhiteSpace(QueryBox.Text)) await SearchAsync();
    }

    private void ShowScope()
    {
        ScopeText.Text = _scope.Title;
        if (TeamsPresentation.ScopeSummary(_channels, _scope) is { } summary)
            ChannelSummary.Text = summary;
    }

    private async Task SearchAsync()
    {
        if (!_service.IsConfigured || string.IsNullOrWhiteSpace(QueryBox.Text)) return;
        _searchRequest?.Cancel();
        _threadRequest?.Cancel();
        var request = _searchRequest = new CancellationTokenSource();
        var query = TeamsPresentation.BuildQuery(QueryBox.Text, _scope,
            PersonBox.Text, TeamsPresentation.PeriodFromIndex(PeriodBox.SelectedIndex), DateTime.Today);
        _hasSearched = true;
        _channelError = false;
        _selectedHit = null;
        ResultsList.ItemsSource = null;
        UpdateLayoutMode();
        StatusText.Text = TeamsPresentation.Searching;
        RetryButton.Visibility = Visibility.Collapsed;
        Welcome.Visibility = Visibility.Collapsed;
        ResultsList.Visibility = Visibility.Visible;
        try
        {
            var response = (await _service.SearchAsync(query, request.Token)).Value;
            if (request.IsCancellationRequested) return;
            ResultsList.ItemsSource = response.Results.Select(hit => new TeamsResultRow(hit)).ToList();
            StatusText.Text = TeamsPresentation.SearchStatus(response);
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            if (request.IsCancellationRequested) return;
            _channelError = false;
            StatusText.Text = TeamsPresentation.SearchFailed(ex);
            RetryButton.Visibility = Visibility.Visible;
        }
    }

    private async void OnResultChanged(object sender, SelectionChangedEventArgs e)
    {
        _threadRequest?.Cancel();
        _selectedHit = (ResultsList.SelectedItem as TeamsResultRow)?.Hit;
        UpdateLayoutMode();
        if (_selectedHit is not { } hit) return;
        var request = _threadRequest = new CancellationTokenSource();
        ThreadText.Text = TeamsPresentation.LoadingThread;
        OpenButton.IsEnabled = CopyButton.IsEnabled = SafeLink() != null;
        try
        {
            var thread = (await _service.GetThreadAsync(hit.ThreadId, hit.ChannelId, request.Token)).Value;
            if (request.IsCancellationRequested) return;
            ThreadText.Text = TeamsPresentation.Thread(thread).PlainText();
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            if (!request.IsCancellationRequested) ThreadText.Text = TeamsPresentation.ThreadFailed(ex);
        }
    }

    private void UpdateLayoutMode()
    {
        if (!IsInitialized) return;
        var sidebar = _sidebarShown;
        Sidebar.Visibility = SidebarDivider.Visibility = sidebar ? Visibility.Visible : Visibility.Collapsed;
        if (!sidebar && SidebarColumn.Width.Value > 0)
        {
            _sidebarWidth = Math.Max(SidebarColumn.ActualWidth, 180);
            SidebarColumn.Width = new GridLength(0);
        }
        SidebarColumn.MinWidth = sidebar ? 180 : 0;
        if (sidebar && SidebarColumn.Width.Value <= 0) SidebarColumn.Width = new GridLength(_sidebarWidth);
        SidebarDividerColumn.Width = new GridLength(sidebar ? 5 : 0);
        var detail = _selectedHit != null;
        var beside = detail && ActualWidth >= 1200;
        ThreadPanel.Visibility = detail ? Visibility.Visible : Visibility.Collapsed;
        DetailDivider.Visibility = beside ? Visibility.Visible : Visibility.Collapsed;
        ResultsColumn.MinWidth = detail && !beside ? 0 : 180;
        ResultsColumn.Width = new GridLength(detail && !beside ? 0 : 1, detail && !beside ? GridUnitType.Pixel : GridUnitType.Star);
        DetailDividerColumn.Width = new GridLength(beside ? 5 : 0);
        DetailColumn.Width = new GridLength(detail ? 1 : 0, detail ? GridUnitType.Star : GridUnitType.Pixel);
    }

    private Uri? SafeLink() => TeamsPresentation.SafeLink(_selectedHit?.WebUrl, _config.TeamsLinkHosts);
    private void OnOpen(object sender, RoutedEventArgs e)
    {
        if (SafeLink() is { } uri) Process.Start(new ProcessStartInfo(uri.AbsoluteUri) { UseShellExecute = true });
    }
    private void OnCopy(object sender, RoutedEventArgs e) { if (SafeLink() is { } uri) Clipboard.SetText(uri.AbsoluteUri); }
    private void OnCloseThread(object sender, RoutedEventArgs e) { ResultsList.SelectedItem = null; }
    private void OnToggleChannels(object sender, RoutedEventArgs e) { _sidebarShown = !_sidebarShown; UpdateLayoutMode(); }
    private async void OnRefreshChannels(object sender, RoutedEventArgs e) => await LoadChannelsAsync();
    private async void OnRetry(object sender, RoutedEventArgs e) { if (_channelError) await LoadChannelsAsync(); else await SearchAsync(); }
    private async void OnSearch(object sender, RoutedEventArgs e) => await SearchAsync();
    private async void OnPersonKeyDown(object sender, KeyEventArgs e) { if (e.Key == Key.Enter) { e.Handled = true; await SearchAsync(); } }
    private async void OnFilterChanged(object sender, SelectionChangedEventArgs e) { if (IsLoaded && _hasSearched) await SearchAsync(); }
}
