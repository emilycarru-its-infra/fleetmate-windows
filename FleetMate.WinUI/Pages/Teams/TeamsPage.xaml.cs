using FleetMate.Core.Links;
using FleetMate.Core.Teams;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Navigation;
using Windows.ApplicationModel.DataTransfer;

namespace FleetMate.WinUI.Pages.Teams;

/// <summary>
/// The Teams tab, after FleetMate.GUI's TeamsPage and FleetMate for Mac's
/// Teams view: the channel list, a search (the toolbar field, Enter to run it)
/// narrowed by period and person, the matching threads, and the selected
/// thread read beside them or, in a narrow window, in their place. The flow
/// and wording are <see cref="TeamsViewModel"/>'s and
/// <see cref="TeamsPresentation"/>'s.
/// </summary>
/// <remarks>
/// Every name, subject and message is another person's post, so it is shown
/// as plain text, never as HTML or a link. The only link the tab opens is the
/// hit's own, and only when <see cref="TeamsPresentation.SafeLink"/> allows
/// it, through <see cref="ExternalBrowser"/>.
/// </remarks>
public sealed partial class TeamsPage : Page, Shell.ICaptureViews
{
    /// <summary>Below this width the channel list starts hidden, until the person shows it.</summary>
    private const double SidebarMinPageWidth = 900;

    private bool _loaded;
    private bool _ready;
    private bool _active;
    private bool _syncing;
    private bool _sidebarChosen;
    private string _toolbarText = "";

    public TeamsPage()
    {
        ViewModel = App.Services.CreateTeamsViewModel();
        InitializeComponent();
        _ready = true;
        ViewModel.PropertyChanged += OnViewModelChanged;
        MainWindow.SearchChanged += (_, text) =>
        {
            _toolbarText = text;
            if (_active) ViewModel.Query = text;
        };
        MainWindow.SearchSubmitted += async (_, text) =>
        {
            if (!_active) return;
            ViewModel.Query = text;
            await ViewModel.SearchAsync();
        };
    }

    public TeamsViewModel ViewModel { get; }

    private Visibility ConfiguredVisibility => ViewModel.IsConfigured ? Visibility.Visible : Visibility.Collapsed;
    private Visibility NotConfiguredVisibility => ViewModel.IsConfigured ? Visibility.Collapsed : Visibility.Visible;

    protected override async void OnNavigatedTo(NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);
        _active = true;
        // A capture walks every view on each pass; each pass starts on the opening view.
        if (App.Services.DemoMode) ViewModel.ResetSearch();
        else if (!string.IsNullOrWhiteSpace(_toolbarText)) ViewModel.Query = _toolbarText;
        if (_loaded || !ViewModel.IsConfigured) return;
        _loaded = true;
        await ViewModel.LoadChannelsAsync();
    }

    protected override void OnNavigatedFrom(NavigationEventArgs e)
    {
        base.OnNavigatedFrom(e);
        _active = false;
    }

    // MARK: - View model

    private void OnViewModelChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(TeamsViewModel.Tree):
                RebuildTree();
                break;
            case nameof(TeamsViewModel.Scope):
                SelectScopeNode();
                break;
            case nameof(TeamsViewModel.Period):
                _syncing = true;
                PeriodBox.SelectedIndex = (int)ViewModel.Period;
                _syncing = false;
                break;
            case nameof(TeamsViewModel.SelectedResult):
                _syncing = true;
                ResultsList.SelectedItem = ViewModel.SelectedResult;
                _syncing = false;
                UpdatePanes();
                break;
        }
    }

    // MARK: - Channels

    private void RebuildTree()
    {
        // Like the selection, the nodes wait until the page has been laid out.
        DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
        {
            try
            {
                ChannelTree.RootNodes.Clear();
                foreach (var node in ViewModel.Tree.Nodes) ChannelTree.RootNodes.Add(ToNode(node));
                SelectScopeNode();
            }
            catch (Exception ex)
            {
                Serilog.Log.Warning(ex, "[teams] Could not build the channel list");
            }
        });
    }

    private static TreeViewNode ToNode(TeamsChannelNode node)
    {
        var item = new TreeViewNode { Content = node, IsExpanded = node.IsExpanded };
        foreach (var child in node.Children) item.Children.Add(ToNode(child));
        return item;
    }

    /// <summary>Select the node for the current scope; the pinned shortcuts are never the selected copy.</summary>
    private void SelectScopeNode()
    {
        // The tree can only select once it is part of the page, so wait for the layout pass.
        DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
        {
            try
            {
                var node = Find(ChannelTree.RootNodes, ViewModel.Scope);
                if (node != null && !ReferenceEquals(ChannelTree.SelectedNode, node)) ChannelTree.SelectedNode = node;
            }
            catch (Exception ex)
            {
                Serilog.Log.Warning(ex, "[teams] Could not select the channel node");
            }
        });
    }

    private static TreeViewNode? Find(IEnumerable<TreeViewNode> nodes, TeamsScope scope)
    {
        foreach (var node in nodes)
        {
            if (node.Content is not TeamsChannelNode content) continue;
            if (content.Scope == null)
            {
                if (content.Header != "Pinned channels" && Find(node.Children, scope) is { } inGroup) return inGroup;
                continue;
            }
            if (content.Scope == scope) return node;
            if (Find(node.Children, scope) is { } child) return child;
        }
        return null;
    }

    private async void ChannelTree_ItemInvoked(TreeView sender, TreeViewItemInvokedEventArgs args)
    {
        var node = args.InvokedItem as TreeViewNode;
        var content = (node?.Content ?? args.InvokedItem) as TeamsChannelNode;
        if (content == null) return;
        if (content.Scope == null)
        {
            if (node != null) node.IsExpanded = !node.IsExpanded;
            return;
        }
        await ViewModel.ChooseScopeAsync(content.Scope);
    }

    private async void RefreshChannels_Click(object sender, RoutedEventArgs e) => await ViewModel.LoadChannelsAsync();

    private void SidebarToggle_Changed(object sender, RoutedEventArgs e)
    {
        if (!_ready) return;
        if (!_syncing) _sidebarChosen = true;
        ShowSidebar(SidebarToggle.IsChecked == true);
    }

    private void ShowSidebar(bool shown)
    {
        SidebarColumn.Width = new GridLength(shown ? 272 : 0);
        Sidebar.Visibility = shown ? Visibility.Visible : Visibility.Collapsed;
    }

    private void ConfiguredRoot_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (!_ready || _sidebarChosen) return;
        var shown = e.NewSize.Width >= SidebarMinPageWidth;
        if (SidebarToggle.IsChecked == shown) return;
        _syncing = true;
        SidebarToggle.IsChecked = shown;
        _syncing = false;
    }

    // MARK: - Search

    private async void Search_Click(object sender, RoutedEventArgs e) => await ViewModel.SearchAsync();

    private async void Retry_Click(object sender, RoutedEventArgs e) => await ViewModel.RetryAsync();

    private async void PersonBox_KeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key != Windows.System.VirtualKey.Enter) return;
        e.Handled = true;
        await ViewModel.SearchAsync();
    }

    private async void PeriodBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_syncing || !_ready) return;
        ViewModel.Period = TeamsPresentation.PeriodFromIndex(PeriodBox.SelectedIndex);
        if (ViewModel.HasSearched && ViewModel.CanSearch) await ViewModel.SearchAsync();
    }

    // MARK: - Thread

    private async void ResultsList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_syncing || !_ready) return;
        var row = ResultsList.SelectedItem as TeamsResultRow;
        if (ReferenceEquals(row, ViewModel.SelectedResult)) return;
        await ViewModel.OpenThreadAsync(row);
    }

    private void CloseThread_Click(object sender, RoutedEventArgs e) => ViewModel.CloseThread();

    private void OpenInTeams_Click(object sender, RoutedEventArgs e) => ExternalBrowser.Open(ViewModel.SafeLink);

    private void CopyLink_Click(object sender, RoutedEventArgs e)
    {
        if (ViewModel.SafeLink is not { } uri) return;
        var package = new DataPackage();
        package.SetText(uri.AbsoluteUri);
        Clipboard.SetContent(package);
    }

    private void Body_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (_ready) UpdatePanes();
    }

    /// <summary>Thread beside the results when there is room, in their place when there is not.</summary>
    private void UpdatePanes()
    {
        switch (TeamsPresentation.PaneMode(Body.ActualWidth, ViewModel.HasThread))
        {
            case TeamsPaneMode.ResultsOnly:
                ResultsPane.Visibility = Visibility.Visible;
                ResultsColumn.MinWidth = 240;
                ResultsColumn.Width = new GridLength(1, GridUnitType.Star);
                ThreadColumn.Width = new GridLength(0);
                ThreadPanel.Margin = new Thickness(12, 0, 0, 0);
                break;
            case TeamsPaneMode.Split:
                ResultsPane.Visibility = Visibility.Visible;
                ResultsColumn.MinWidth = 300;
                ResultsColumn.Width = new GridLength(2, GridUnitType.Star);
                ThreadColumn.Width = new GridLength(3, GridUnitType.Star);
                ThreadPanel.Margin = new Thickness(12, 0, 0, 0);
                break;
            default:
                ResultsPane.Visibility = Visibility.Collapsed;
                ResultsColumn.MinWidth = 0;
                ResultsColumn.Width = new GridLength(0);
                ThreadColumn.Width = new GridLength(1, GridUnitType.Star);
                ThreadPanel.Margin = new Thickness(0);
                break;
        }
    }

    // MARK: - Binding helpers

    public static Visibility Show(bool on) => on ? Visibility.Visible : Visibility.Collapsed;

    public static Visibility Hide(bool on) => on ? Visibility.Collapsed : Visibility.Visible;

    public static Visibility HasText(string? text) => string.IsNullOrWhiteSpace(text) ? Visibility.Collapsed : Visibility.Visible;

    public static bool HasLink(Uri? link) => link != null;

    // MARK: - QA capture

    public IReadOnlyList<string> CaptureViews { get; } = new[] { "results", "channel", "thread" };

    public async Task ShowCaptureViewAsync(string view)
    {
        if (!ViewModel.ChannelsLoaded) await ViewModel.LoadChannelsAsync();
        ViewModel.ResetSearch();
        var helpDesk = ViewModel.Tree.Nodes.SelectMany(n => n.Children).FirstOrDefault(n => n.Header == "Help Desk")?.Scope;
        await ViewModel.ChooseScopeAsync(view == "channel" && helpDesk != null ? helpDesk : TeamsScope.All);
        ViewModel.Query = "the";
        if (view == "channel")
        {
            ViewModel.Person = "Riley";
            ViewModel.Period = TeamsPeriod.Last7Days;
        }
        await ViewModel.SearchAsync();
        if (view == "thread" && ViewModel.Results.Count > 0) await ViewModel.OpenThreadAsync(ViewModel.Results[0]);
        UpdatePanes();
    }
}
