using System.ComponentModel;
using FleetMate.Core.Links;
using FleetMate.Core.Models.Tickets;
using FleetMate.Core.Services.Tickets;
using FleetMate.Core.Shared;
using FleetMate.WinUI.Shell;
using FleetMate.WinUI.Pages.Tickets;
using FleetMate.WinUI.Shell.Widgets;
using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Navigation;
using Microsoft.UI.Xaml.Shapes;
using Serilog;
using Windows.ApplicationModel.DataTransfer;
using Windows.Foundation;
using Windows.System;
using Windows.UI.Core;
using Path = Microsoft.UI.Xaml.Shapes.Path;

namespace FleetMate.WinUI.Pages;

/// <summary>
/// The Tickets tab, and the whole of TicketsMate: the widgets, the list and
/// the board over the shared ticket cache, and the open ticket beside them.
/// The state and rules live in <see cref="TicketsViewModel"/> and Core; this
/// draws the charts, builds the Filters flyout and handles input.
/// </summary>
public sealed partial class TicketsPage : Page
{
    private static readonly TicketListColumn[] HeaderColumns =
    [
        TicketListColumn.Id, TicketListColumn.Title, TicketListColumn.Status, TicketListColumn.Priority,
        TicketListColumn.Requestor, TicketListColumn.Responsible, TicketListColumn.Age, TicketListColumn.Modified,
    ];

    private readonly Dictionary<TicketListColumn, (Button Button, FontIcon Arrow)> _headers = new();
    private readonly Dictionary<TicketFilterSection, ListViewItem> _sectionItems = new();
    private TicketFilterSection _filterSection = TicketFiltersPopoverRules.Sections[0];
    private bool _detailOpen;
    private bool _syncingSelection;
    private bool _syncingDateRange;
    private int? _linkAwaitingSignIn;

    public TicketsPage()
    {
        EnsureResources();
        ViewModel = new TicketsViewModel(App.Services);
        Inbox = InboxHost.Model;
        InitializeComponent();

        BuildListHeader();
        BuildFilterSections();
        var now = DateTime.Now;
        DateRangeBox.ItemsSource = Enum.GetValues<TicketDateRangePreset>()
            .Select(p => new DateRangeOption(p, TicketBoardQuery.Label(p, now)))
            .ToList();

        ViewModel.PropertyChanged += ViewModel_PropertyChanged;
        ViewModel.Redrawn += OnRedrawn;
        ViewModel.SignedIn += OnSignedIn;
        Detail.LoadFailed += message => ShowAction(message, InfoBarSeverity.Warning);
        AttachEditing();
        AttachActivityHeader();
        AttachWorkflowTasks();

        MainWindow.SearchChanged += (_, text) => ViewModel.Search = text;
        MainWindow.ViewModeChanged += (_, mode) => ViewModel.IsBoard = mode == "board";
        ViewModel.IsBoard = MainWindow.ViewMode == "board";
        ApplyViewMode();
        WidgetStrip.Changed += tab => { if (tab == "Tickets") DrawWidgets(); };

        AttachInbox();
        AttachAgentHandOff();
        Loaded += (_, _) => AttachFreshness();
        Unloaded += (_, _) => DetachFreshness();
    }

    public TicketsViewModel ViewModel { get; }

    public TicketDetailViewModel Detail { get; } = new();

    public TicketListLayout Layout => TicketListLayout.Current;

    /// <summary>The Tickets tones live in their own dictionary; merged into the app once so code and templates find them.</summary>
    private static void EnsureResources()
    {
        var resources = Application.Current.Resources;
        if (resources.ContainsKey("TicketToneBlueBrush")) return;
        resources.MergedDictionaries.Add(new ResourceDictionary { Source = new Uri("ms-appx:///Pages/Tickets/TicketResources.xaml") });
    }

    protected override async void OnNavigatedTo(NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);
        ResetCaptureState();
        await ViewModel.EnsureLoadedAsync();
        // A link checks on every visit: the page is cached.
        if (App.Services.PendingTicketId is { } linked)
        {
            App.Services.PendingTicketId = null;
            await OpenLinkedTicketAsync(linked);
        }
    }

    // MARK: - View model changes

    private void ViewModel_PropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(TicketsViewModel.Charts):
                DrawWidgets();
                break;
            case nameof(TicketsViewModel.EmptyState):
            case nameof(TicketsViewModel.ShowsLoading):
                ShowEmptyState();
                break;
            case nameof(TicketsViewModel.LaunchProgress):
                LaunchProgressBar.Visibility = ViewModel.LaunchProgress is null ? Visibility.Collapsed : Visibility.Visible;
                LoadingRing.Visibility = ViewModel.LaunchProgress is null ? Visibility.Visible : Visibility.Collapsed;
                LaunchProgressBar.Value = ViewModel.LaunchProgress ?? 0;
                break;
            case nameof(TicketsViewModel.IsBoard):
                ApplyViewMode();
                FitToolbar(Math.Max(0, ActualWidth - PageRoot.Padding.Left - PageRoot.Padding.Right));
                if (!ViewModel.IsBoard) MainWindow.RequestViewMode("list");
                break;
            case nameof(TicketsViewModel.SortField):
            case nameof(TicketsViewModel.SortAscending):
                UpdateHeaderArrows();
                break;
            case nameof(TicketsViewModel.ActiveFilterCount):
                UpdateFilterSectionBadges();
                if (FiltersFlyout.IsOpen) RefreshFilterValues();
                break;
            case nameof(TicketsViewModel.Preset):
                SyncDateRange();
                break;
            case nameof(TicketsViewModel.Me):
                InboxHost.OfferPerson(ViewModel.Me);
                break;
        }
    }

    /// <summary>
    /// The rows were rebuilt, which drops the list's selection: select the
    /// open ticket again without reopening it, so the pane is left as it is.
    /// </summary>
    private void OnRedrawn()
    {
        if (Detail.Ticket is not { } open) return;
        var row = ViewModel.Rows.FirstOrDefault(r => r.Id == open.Id);
        if (row == null || ReferenceEquals(TicketList.SelectedItem, row)) return;
        _syncingSelection = true;
        TicketList.SelectedItem = row;
        _syncingSelection = false;
    }

    private void ApplyViewMode()
    {
        var board = ViewModel.IsBoard;
        ListCard.Visibility = board ? Visibility.Collapsed : Visibility.Visible;
        BoardScroller.Visibility = board ? Visibility.Visible : Visibility.Collapsed;
        ShowEmptyState();
    }

    private void ShowEmptyState()
    {
        var state = ViewModel.ShowsLoading ? null : ViewModel.EmptyState;
        EmptyPanel.Visibility = state == null ? Visibility.Collapsed : Visibility.Visible;
        var listed = state == null ? Visibility.Visible : Visibility.Collapsed;
        if (ViewModel.IsBoard) BoardScroller.Visibility = listed; else ListCard.Visibility = listed;
        if (state == null) return;
        EmptyIcon.Glyph = state.Glyph;
        EmptyTitle.Text = state.Title;
        EmptyDescription.Text = state.Description;
        AutomationProperties.SetName(EmptyPanel, $"{state.Title}. {state.Description}");
        EmptySignIn.Visibility = Show(state.ShowsSignIn);
        EmptyRetry.Visibility = Show(state.ShowsRetry);
        EmptyShowAll.Visibility = Show(state.ShowsShowAll);
        EmptyClearFilters.Visibility = Show(state.ShowsClearFilters);
        EmptyShowClosed.Visibility = Show(state.ShowsShowClosed);
    }

    private static Visibility Show(bool visible) => visible ? Visibility.Visible : Visibility.Collapsed;

    private async void EmptySignIn_Click(object sender, RoutedEventArgs e) => await App.Services.TdxSession.RetryAsync();

    private async void EmptyRetry_Click(object sender, RoutedEventArgs e) => await ViewModel.RefreshAsync();

    private void EmptyShowAll_Click(object sender, RoutedEventArgs e) => ViewModel.AssignedToMe = false;

    private void EmptyShowClosed_Click(object sender, RoutedEventArgs e) => ViewModel.ShowClosed = true;

    private async void RefreshAccelerator_Invoked(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
    {
        args.Handled = true;
        if (ViewModel.RefreshEnabled) await ViewModel.RefreshAsync();
    }

    // MARK: - List header

    /// <summary>One button per column; clicking sorts by it, a second click flips the direction.</summary>
    private void BuildListHeader()
    {
        for (var i = 0; i < HeaderColumns.Length; i++)
        {
            var column = HeaderColumns[i];
            var arrow = new FontIcon { FontSize = 10, Glyph = "", Visibility = Visibility.Collapsed };
            var label = new TextBlock
            {
                Text = TicketListColumns.Header(column),
                Style = (Style)Application.Current.Resources["CaptionTextBlockStyle"],
                FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                Foreground = TicketBrushes.Text("TextFillColorSecondaryBrush"),
                TextTrimming = TextTrimming.CharacterEllipsis,
                VerticalAlignment = VerticalAlignment.Center,
            };
            var content = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4, Children = { label, arrow } };
            var button = new Button
            {
                Content = content,
                Style = (Style)Resources["ColumnHeaderButtonStyle"],
                Margin = new Thickness(-6, 0, 0, 0),
            };
            if (column == TicketListColumn.Age) button.HorizontalContentAlignment = HorizontalAlignment.Right;
            button.Click += (_, _) => ViewModel.SortByColumn(column);
            Grid.SetColumn(button, i);
            ListHeader.Children.Add(button);
            _headers[column] = (button, arrow);
        }
        UpdateHeaderArrows();
    }

    private void UpdateHeaderArrows()
    {
        var sorted = TicketListSort.ColumnFor(ViewModel.SortField);
        foreach (var (column, (button, arrow)) in _headers)
        {
            arrow.Visibility = Show(sorted == column);
            arrow.Glyph = ViewModel.SortAscending ? "" : "";
            AutomationProperties.SetName(button, TicketListSort.SpokenHeader(column, ViewModel.SortField, ViewModel.SortAscending));
            ToolTipService.SetToolTip(button, $"Sort by {TicketListColumns.Header(column)}");
        }
    }

    // MARK: - Widgets

    /// <summary>Draw the shared widget strip from the current figures, or nothing when Graphs hides it.</summary>
    private void DrawWidgets()
    {
        WidgetHost.Content = WidgetStrip.IsShown("Tickets")
            ? WidgetStrip.Build("Tickets", TicketGraphCards.For(ViewModel.Tiles, ViewModel.Charts, ViewModel.IsLoading),
                filter => TicketGraphCards.Apply(filter, ViewModel.Tiles, ViewModel.Filters))
            : null;
    }

    // MARK: - Filters flyout

    /// <summary>The categories on the left, each with a count of what is picked in it.</summary>
    private void BuildFilterSections()
    {
        foreach (var section in TicketFiltersPopoverRules.Sections)
        {
            var badge = new InfoBadge { Visibility = Visibility.Collapsed, VerticalAlignment = VerticalAlignment.Center };
            var title = new TextBlock { Text = section.Title, VerticalAlignment = VerticalAlignment.Center };
            var row = new Grid { ColumnSpacing = 8 };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.Children.Add(title);
            Grid.SetColumn(badge, 1);
            row.Children.Add(badge);
            var item = new ListViewItem { Content = row, Tag = section, HorizontalContentAlignment = HorizontalAlignment.Stretch };
            AutomationProperties.SetName(item, section.Title);
            _sectionItems[section] = item;
            FilterSectionsList.Items.Add(item);
        }
        FilterSectionsList.SelectedItem = _sectionItems[_filterSection];
    }

    private void UpdateFilterSectionBadges()
    {
        foreach (var (section, item) in _sectionItems)
        {
            var count = TicketFiltersPopoverRules.SectionCount(section, ViewModel.Filters, ViewModel.ShowClosed, ViewModel.IsDefaultDateRange);
            var row = (Grid)item.Content;
            var badge = (InfoBadge)row.Children[1];
            badge.Value = count;
            badge.Visibility = Show(count > 0);
            ((TextBlock)row.Children[0]).FontWeight = count > 0 ? Microsoft.UI.Text.FontWeights.SemiBold : Microsoft.UI.Text.FontWeights.Normal;
            AutomationProperties.SetName(item, TicketFiltersPopoverRules.SectionName(section.Title, count));
        }
    }

    private void FiltersFlyout_Opening(object sender, object e)
    {
        FilterValueSearchBox.Text = "";
        UpdateFilterSectionBadges();
        SyncDateRange();
        ShowFilterSection(_filterSection);
    }

    private void FilterSections_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (FilterSectionsList.SelectedItem is not ListViewItem { Tag: TicketFilterSection section } || section == _filterSection) return;
        _filterSection = section;
        FilterValueSearchBox.Text = "";
        ShowFilterSection(section);
    }

    private void FilterValueSearch_TextChanged(object sender, TextChangedEventArgs e) => RefreshFilterValues(rebuild: true);

    private void ShowFilterSection(TicketFilterSection section)
    {
        FilterSectionsList.SelectedItem = _sectionItems[section];
        FilterTimePeriodPanel.Visibility = Show(section.IsTimePeriod);
        FilterValuesPanel.Visibility = Show(!section.IsTimePeriod);
        RefreshFilterValues(rebuild: true);
    }

    /// <summary>
    /// The chosen category's values as checkboxes. Rebuilt when the category,
    /// the search or the values change; otherwise only the ticks follow, so
    /// focus stays on the box just toggled.
    /// </summary>
    private void RefreshFilterValues(bool rebuild = false)
    {
        if (_filterSection.Category is not { } category)
        {
            FilterValuesList.Children.Clear();
            return;
        }
        var selected = ViewModel.Filters.Selected(category);
        var available = TicketFilters.AvailableValues(ViewModel.Loaded.ToList(), category, DateTime.UtcNow);
        var values = TicketFiltersPopoverRules.Search(TicketFiltersPopoverRules.Values(available, selected), FilterValueSearchBox.Text);
        var boxes = FilterValuesList.Children.OfType<CheckBox>().ToList();
        if (!rebuild && values.SequenceEqual(boxes.Select(b => (string)b.Tag)))
        {
            foreach (var box in boxes) box.IsChecked = selected.Contains((string)box.Tag);
            return;
        }
        FilterValuesList.Children.Clear();
        foreach (var value in values)
        {
            var box = new CheckBox { Content = value, Tag = value, IsChecked = selected.Contains(value), MinWidth = 0 };
            AutomationProperties.SetName(box, value);
            box.Click += (_, _) => ViewModel.Filters.Toggle(category, value);
            FilterValuesList.Children.Add(box);
        }
        FilterNoValuesText.Visibility = Show(values.Count == 0);
    }

    private void SyncDateRange()
    {
        if (DateRangeBox.ItemsSource is not IEnumerable<DateRangeOption> options) return;
        _syncingDateRange = true;
        DateRangeBox.SelectedItem = options.FirstOrDefault(o => o.Preset == ViewModel.Preset);
        _syncingDateRange = false;
    }

    private async void DateRange_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_syncingDateRange || DateRangeBox.SelectedItem is not DateRangeOption option) return;
        await ViewModel.SetPresetAsync(option.Preset);
    }

    // MARK: - Opening tickets

    private void TicketList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_syncingSelection || TicketList.SelectedItem is not TicketListItem row) return;
        // A rebuilt list selecting the open ticket again is not a new pick.
        if (TicketsPageSync.IsSameOpenTicket(row.Id, Detail.Ticket?.Id, _detailOpen)) return;
        _ = OpenTicketAsync(row.Ticket);
    }

    private void BoardCard_ItemClick(object sender, ItemClickEventArgs e)
    {
        if (e.ClickedItem is TicketListItem card) _ = OpenTicketAsync(card.Ticket);
    }

    /// <summary>Show a ticket in the detail pane: at once from the list, then fresh from TeamDynamix.</summary>
    private async Task OpenTicketAsync(TdxTicket ticket)
    {
        if (Reader is not { } reader) return;
        ActionInfo.IsOpen = false;
        SetDetailOpen(true);
        // Every ticket opens on its comments, whatever the last one showed.
        if (Detail.Ticket?.Id != ticket.Id) ShowFeedFilter(TicketFeedFilter.Comments);
        NoteManualDetailRefresh();
        Inbox.RecordTicketOpened(ticket.Id);
        await Detail.OpenAsync(reader, ticket, fresh => App.Services.TicketCache.Replace(fresh));
    }

    /// <summary>TeamDynamix, or the fictional fixtures in demo mode; null when neither is there.</summary>
    private TicketReader? Reader => ViewModel.IsDemo ? TicketReader.Demo : ViewModel.Tdx is { } service ? TicketReader.For(service) : null;

    /// <summary>A <c>fleetmate:</c> link: open the ticket even when the filters hide it, fetching one not loaded.</summary>
    private async Task OpenLinkedTicketAsync(int ticketId)
    {
        if (Reader is not { } reader) return;
        _linkAwaitingSignIn = null;
        try
        {
            var ticket = ViewModel.Loaded.FirstOrDefault(t => t.Id == ticketId) ?? await reader.Ticket(ticketId);
            if (ticket != null)
            {
                ViewModel.Reveal(ticketId);
                await OpenTicketAsync(ticket);
                if (ViewModel.Rows.FirstOrDefault(r => r.Id == ticketId) is { } row) TicketList.ScrollIntoView(row);
            }
            else if (!HoldLinkForSignIn(ticketId)) ShowAction($"Ticket #{ticketId} could not be opened.", InfoBarSeverity.Warning, open: true);
        }
        catch (Exception ex)
        {
            if (!HoldLinkForSignIn(ticketId)) ShowAction($"Error opening ticket #{ticketId}: {ex.Message}", InfoBarSeverity.Warning, open: true);
        }
    }

    /// <summary>Hold a linked ticket until sign-in, when that is why it could not be fetched.</summary>
    private bool HoldLinkForSignIn(int ticketId)
    {
        var session = App.Services.TdxSession;
        if (!TicketsPageSync.HoldLinkForSignIn(session.IsEnabled, session.IsSignedIn)) return false;
        _linkAwaitingSignIn = ticketId;
        Log.Information("[tickets] Ticket #{Id} opens once TeamDynamix sign-in finishes", ticketId);
        ShowAction($"Ticket #{ticketId} opens once TeamDynamix sign-in finishes.", InfoBarSeverity.Informational, open: true);
        return true;
    }

    private async void OnSignedIn()
    {
        if (_linkAwaitingSignIn is { } linked)
        {
            await OpenLinkedTicketAsync(linked);
            return;
        }
        if (Detail.Ticket is { } open && _detailOpen) await OpenTicketAsync(open);
    }

    // MARK: - Detail pane

    private void SetDetailOpen(bool open)
    {
        _detailOpen = open;
        DetailsToggle.IsChecked = open;
        DetailCard.Visibility = Show(open);
        FitColumns(ActualWidth);
    }

    private void DetailsToggle_Click(object sender, RoutedEventArgs e)
    {
        if (_detailOpen) CloseTicket();
        else if (TicketList.SelectedItem is TicketListItem row) _ = OpenTicketAsync(row.Ticket);
        else if (Detail.Ticket is { } last) _ = OpenTicketAsync(last);
        else DetailsToggle.IsChecked = false;
    }

    private void CloseDetail_Click(object sender, RoutedEventArgs e) => CloseTicket();

    /// <summary>Esc closes the open ticket, unless a flyout or text box has it.</summary>
    private void EscapeAccelerator_Invoked(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
    {
        if (!_detailOpen || FocusManager.GetFocusedElement(XamlRoot) is TextBox or RichEditBox) return;
        args.Handled = true;
        CloseTicket();
    }

    /// <summary>Close the ticket; the selection clears too, so picking it again opens it again.</summary>
    private void CloseTicket()
    {
        Detail.Close();
        _syncingSelection = true;
        TicketList.SelectedItem = null;
        _syncingSelection = false;
        SetDetailOpen(false);
    }

    private async void RefreshDetail_Click(object sender, RoutedEventArgs e)
    {
        if (Detail.Ticket is { } open) await OpenTicketAsync(open);
    }

    private void FeedFilter_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.Tag is string tag && Enum.TryParse<TicketFeedFilter>(tag, out var filter)) ShowFeedFilter(filter);
    }

    /// <summary>Filter the feed, and keep exactly one of the three buttons pressed, even when the pressed one is clicked again.</summary>
    private void ShowFeedFilter(TicketFeedFilter filter)
    {
        Detail.FeedFilter = filter;
        FeedComments.IsChecked = filter == TicketFeedFilter.Comments;
        FeedActivity.IsChecked = filter == TicketFeedFilter.Activity;
        FeedAll.IsChecked = filter == TicketFeedFilter.All;
    }

    private void CopyNumber_Click(object sender, RoutedEventArgs e)
    {
        if (Detail.Ticket is { } open) Copy(open.Id.ToString(), "Ticket number copied");
    }

    private void CopyLink_Click(object sender, RoutedEventArgs e)
    {
        if (Detail.Ticket is { } open) CopyLink(open.Id);
    }

    private async void OpenInBrowser_Click(object sender, RoutedEventArgs e)
    {
        if (Detail.Ticket is { } open) await OpenInBrowserAsync(open.Id);
    }

    private void CopyDescription_Click(object sender, RoutedEventArgs e)
    {
        if (Detail.Description.Length > 0) Copy(Detail.Description, "Description copied");
    }

    /// <summary>The ticket's TDNext page, built from the configured base URL, never from a hardcoded host.</summary>
    private void CopyLink(int ticketId)
    {
        if (App.Services.Config.Tdx?.GetTicketWebUrl(ticketId) is { } url) Copy(url, "Ticket link copied");
        else ShowAction("No TeamDynamix URL is configured.", InfoBarSeverity.Warning, open: true);
    }

    private Task OpenInBrowserAsync(int ticketId)
    {
        if (App.Services.Config.Tdx?.GetTicketBrowserUrl(ticketId) is not { } url)
            ShowAction("No TeamDynamix URL is configured.", InfoBarSeverity.Warning, open: true);
        else if (!ExternalBrowser.Open(url))
            ShowAction("The browser could not be opened.", InfoBarSeverity.Warning, open: true);
        return Task.CompletedTask;
    }

    private void Copy(string text, string done)
    {
        var package = new DataPackage();
        package.SetText(text);
        Clipboard.SetContent(package);
        ShowAction(done, InfoBarSeverity.Success);
    }

    /// <summary>Report on the open ticket; with <paramref name="open"/>, open the pane to say it even with no ticket.</summary>
    private void ShowAction(string message, InfoBarSeverity severity, bool open = false)
    {
        if (open && !_detailOpen) SetDetailOpen(true);
        ActionInfo.Severity = severity;
        ActionInfo.Message = message;
        ActionInfo.IsOpen = true;
    }

    // MARK: - Folding and the row menu

    /// <summary>Fold or unfold a parent; Alt-click folds or unfolds every parent, as Option-click does on the Mac.</summary>
    private void Fold_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { Tag: TicketListItem row }) return;
        var alt = InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Menu).HasFlag(CoreVirtualKeyStates.Down);
        ViewModel.ToggleFold(row.Id, alt);
    }

    // MARK: - Board drag and drop

    private const string TicketDragFormat = "FleetMateTicketId";

    private void BoardCards_DragItemsStarting(object sender, DragItemsStartingEventArgs e)
    {
        if (e.Items.FirstOrDefault() is not TicketListItem card) return;
        e.Data.SetData(TicketDragFormat, card.Id.ToString());
        e.Data.SetText($"#{card.Id} {card.Title}");
        // With an agent terminal the card also carries its block, so it can be dropped there.
        AgentHandOff.BeginDrag(e.Data, [AgentContexts.Ticket(card.Ticket, TicketUrl(card.Id))]);
        e.Data.RequestedOperation = DataPackageOperation.Move;
    }

    private void BoardCards_DragItemsCompleted(ListViewBase sender, DragItemsCompletedEventArgs args) => AgentHandOff.EndDrag();

    private void BoardColumn_DragOver(object sender, DragEventArgs e)
    {
        if (!e.DataView.Contains(TicketDragFormat) || sender is not Panel column) return;
        e.AcceptedOperation = DataPackageOperation.Move;
        e.DragUIOverride.Caption = $"Move to {column.Tag}";
        column.Background = TicketBrushes.Text("SubtleFillColorTertiaryBrush");
    }

    private void BoardColumn_DragLeave(object sender, DragEventArgs e)
    {
        if (sender is Panel column) column.Background = TicketBrushes.Text("SubtleFillColorSecondaryBrush");
    }

    /// <summary>
    /// Dropping a card on a column changes the grouped field, as the macOS
    /// board does. It writes to a shared service desk, so it asks first.
    /// </summary>
    private async void BoardColumn_Drop(object sender, DragEventArgs e)
    {
        if (sender is not Panel { Tag: string columnKey } column) return;
        column.Background = TicketBrushes.Text("SubtleFillColorSecondaryBrush");
        if (!e.DataView.Contains(TicketDragFormat)) return;
        var deferral = e.GetDeferral();
        string? raw;
        try { raw = await e.DataView.GetDataAsync(TicketDragFormat) as string; }
        finally { deferral.Complete(); }
        if (!int.TryParse(raw, out var ticketId)) return;

        var groupBy = ViewModel.BoardGroupBy;
        var ticket = ViewModel.Loaded.FirstOrDefault(t => t.Id == ticketId);
        if (ticket == null || TicketBoardLayout.DropUpdates(ViewModel.Loaded, ticket, groupBy, columnKey) is not { } updates) return;

        var dialog = new ContentDialog
        {
            XamlRoot = XamlRoot,
            Title = "Move Ticket",
            Content = new TextBlock { Text = TicketBoardLayout.DropConfirmation(ticket, groupBy, columnKey), TextWrapping = TextWrapping.Wrap },
            PrimaryButtonText = "Move",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Close,
        };
        if (await dialog.ShowAsync() != ContentDialogResult.Primary) return;
        if (ViewModel.IsDemo || ViewModel.Tdx is not { } service)
        {
            ShowAction("Demo data can't be changed.", InfoBarSeverity.Informational, open: true);
            return;
        }

        var updated = await service.UpdateTicketAsync(ticketId, updates);
        if (updated == null)
        {
            Log.Warning("Board drop: failed to update ticket {Id} ({Field})", ticketId, groupBy);
            ShowAction($"TeamDynamix did not accept the {TicketBoardLayout.FieldLabel(groupBy)} for #{ticketId}. See the log for the response.",
                InfoBarSeverity.Warning, open: true);
            return;
        }
        ViewModel.Replace(updated);
        if (Detail.Ticket?.Id == ticketId) await Detail.OpenAsync(TicketReader.For(service), updated);
    }

    // MARK: - Layout

    private void Page_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        FitColumns(e.NewSize.Width);
        // The strip stacks its cards when narrow; capped, it scrolls inside
        // itself rather than pushing the list and board off the window.
        WidgetScroller.MaxHeight = Math.Max(160, e.NewSize.Height * 0.4);
    }

    /// <summary>
    /// The open ticket takes two fifths, at least 400 wide. Below 900 there is
    /// no room for both, so the ticket covers the list until it is closed.
    /// </summary>
    private void FitColumns(double pageWidth)
    {
        var total = Math.Max(0, pageWidth - PageRoot.Padding.Left - PageRoot.Padding.Right);
        // The Inbox sidebar takes its share first; the list and the open ticket divide the rest.
        var available = Math.Max(0, total - FitInbox(total));
        var overlay = _detailOpen && available < 900;
        if (!_detailOpen)
        {
            ListColumn.Width = new GridLength(1, GridUnitType.Star);
            DetailColumn.Width = new GridLength(0);
            ContentGrid.ColumnSpacing = 0;
        }
        else if (overlay)
        {
            ListColumn.Width = new GridLength(0);
            DetailColumn.Width = new GridLength(1, GridUnitType.Star);
            ContentGrid.ColumnSpacing = 0;
        }
        else
        {
            ListColumn.Width = new GridLength(3, GridUnitType.Star);
            DetailColumn.Width = new GridLength(Math.Max(400, available * 0.4));
            ContentGrid.ColumnSpacing = 12;
        }
        var listWidth = !_detailOpen ? available : overlay ? 0 : available - DetailColumn.Width.Value - 12;
        Layout.Fit(listWidth);
        FitToolbar(total);
    }

    /// <summary>
    /// Below this width the toolbar's labels drop to icons; the tooltips and
    /// accessible names keep the words. The board adds the column and sort
    /// pickers, so it needs more room, as on the Mac.
    /// </summary>
    private void FitToolbar(double width)
    {
        var compact = TicketsToolbarRules.UsesCompactLabels(width, ViewModel.ViewMode);
        var labels = Show(!compact);
        InboxLabel.Visibility = labels;
        FiltersLabel.Visibility = labels;
        AssignedToMeLabel.Visibility = labels;
        DetailsLabel.Visibility = labels;
        NewTicketLabel.Visibility = labels;
        RefreshLabel.Visibility = labels;
    }

}

/// <summary>A date-range choice for the Filters flyout's Time Period.</summary>
public sealed record DateRangeOption(TicketDateRangePreset Preset, string Label);
