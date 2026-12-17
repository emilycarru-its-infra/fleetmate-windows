using FleetMate.Core.Links;
using FleetMate.Core.Services.Teams;
using FleetMate.Core.Teams;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Navigation;
using Windows.ApplicationModel.DataTransfer;

namespace FleetMate.WinUI.Pages.Teams;

/// <summary>
/// The Teams tab, after FleetMate for Mac's Teams view: the channel list (All
/// Channels, Following, Your Library, Preloaded and each team), the threads
/// of the chosen channel or of the followed channels, a search (the toolbar
/// field, Enter to run it) narrowed by period and person, saved threads, and
/// the selected thread read beside them or, in a narrow window, in their
/// place. The flow and wording are <see cref="TeamsViewModel"/>'s and
/// <see cref="TeamsPresentation"/>'s; saving and the Copy commands are in
/// TeamsPage.Library.cs.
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
        ViewModel.SavedRows.CollectionChanged += (_, _) => SelectSavedRow();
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
                SelectScopeRow();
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
                SelectSavedRow();
                UpdatePanes();
                break;
        }
    }

    // MARK: - Channels

    private IReadOnlyList<TeamsChannelRow> _rows = Array.Empty<TeamsChannelRow>();

    private void RebuildTree()
    {
        // The list is rebuilt when a follow or a saved thread changes it; keep the place the person was at.
        var offset = ChannelScroller()?.VerticalOffset ?? 0;
        _rows = TeamsPresentation.Flatten(ViewModel.Tree.Nodes);
        _syncing = true;
        ChannelList.ItemsSource = _rows;
        _syncing = false;
        SelectScopeRow();
        if (offset > 0)
        {
            ChannelList.UpdateLayout();
            ChannelScroller()?.ChangeView(null, offset, null, disableAnimation: true);
        }
    }

    private ScrollViewer? ChannelScroller() => FindDescendant<ScrollViewer>(ChannelList);

    private static T? FindDescendant<T>(DependencyObject parent) where T : DependencyObject
    {
        for (var i = 0; i < Microsoft.UI.Xaml.Media.VisualTreeHelper.GetChildrenCount(parent); i++)
        {
            var child = Microsoft.UI.Xaml.Media.VisualTreeHelper.GetChild(parent, i);
            if (child is T match) return match;
            if (FindDescendant<T>(child) is { } deeper) return deeper;
        }
        return null;
    }

    /// <summary>Show the current scope's line selected. A channel is listed under Following and under its team: the line already selected stays.</summary>
    private void SelectScopeRow()
    {
        if (ChannelList.SelectedItem is TeamsChannelRow selected && selected.Scope == ViewModel.Scope && _rows.Contains(selected)) return;
        _syncing = true;
        ChannelList.SelectedItem = TeamsPresentation.RowFor(_rows, ViewModel.Scope);
        _syncing = false;
    }

    private async void ChannelList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_syncing || !_ready || ChannelList.SelectedItem is not TeamsChannelRow row) return;
        if (row.Scope == null)
        {
            SelectScopeRow();
            return;
        }
        await ViewModel.ChooseScopeAsync(row.Scope);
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

    public static Thickness Indent(int level) => new(level * 16, 0, 0, 0);

    public static bool Not(bool value) => !value;

    public static bool HasThreadView(TeamsThreadView? thread) => thread != null;

    public static Visibility ChannelVisibility(TeamsChannel? channel) => channel == null ? Visibility.Collapsed : Visibility.Visible;

    public static string FollowText(bool followed) => followed ? "Following" : "Follow";

    public static string FollowName(bool followed) => followed ? "Following this channel" : "Follow this channel";

    public static string FollowTip(bool followed) => followed ? "Unfollow this channel" : "Add this channel to Following";

    public static string FollowGlyph(bool followed) => followed ? "\uE735" : "\uE734";

    public static string SaveLabel(bool saved) => saved ? "Edit Bookmark" : "Save Thread";

    public static Windows.UI.Text.FontWeight Weight(bool heading) => heading ? Microsoft.UI.Text.FontWeights.SemiBold : Microsoft.UI.Text.FontWeights.Normal;

    // MARK: - QA capture

    public IReadOnlyList<string> CaptureViews { get; } = new[] { "results", "channel", "thread", "following", "saved", "collection" };

    public async Task ShowCaptureViewAsync(string view)
    {
        if (!ViewModel.ChannelsLoaded) await ViewModel.LoadChannelsAsync();
        ViewModel.ResetSearch();
        var helpDesk = TeamsPresentation.Flatten(ViewModel.Tree.Nodes)
            .FirstOrDefault(r => r.Header == "Help Desk" && !r.InPinned)?.Scope;
        switch (view)
        {
            case "following":
                await ViewModel.ChooseScopeAsync(TeamsScope.Following);
                return;
            case "saved":
                await ViewModel.ChooseScopeAsync(TeamsScope.Saved);
                return;
            case "collection":
                await ViewModel.ChooseScopeAsync(ViewModel.Tree.Nodes.SelectMany(n => n.Children)
                    .Select(n => n.Scope).FirstOrDefault(s => s?.Kind == TeamsScopeKind.Collection) ?? TeamsScope.Saved);
                if (ViewModel.SavedRows.Count > 0) await ViewModel.OpenSavedAsync(ViewModel.SavedRows[0]);
                UpdatePanes();
                return;
        }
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
