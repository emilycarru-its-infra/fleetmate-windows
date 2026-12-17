using System.ComponentModel;
using FleetMate.Core.Services.Repos;
using FleetMate.Core.Shared;
using FleetMate.WinUI.Shell;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.ApplicationModel.DataTransfer;
using Windows.System;

namespace FleetMate.WinUI.Pages.Development.Repos;

/// <summary>
/// The Repos sidebar: the workspace's mode (Changes, History, Files) on top,
/// then tracked repositories grouped the way checkouts sit on disk — host,
/// then project or owner — with a filter and sort above them. Sort, grouping,
/// filter and collapsed groups persist, shared with FleetMate.GUI. Status
/// refreshes are driven by <see cref="ReposSegmentView"/>; fetch is on demand.
///
/// As on the Mac, dragging a repository or a project/owner heading onto
/// another of its run, or Move Up and Move Down (Alt+Shift+Up/Down), sets a
/// custom order and switches to it; each repository can have its own icon and
/// colour. Both are kept per computer. The selected repository's worktrees
/// sit below the list.
/// </summary>
public sealed partial class RepoSidebar : UserControl
{
    private RepoWorkspaceModel? _model;
    private RepoSidebarSort _sort = RepoWorkspacePreferences.ReadEnum("sidebar.sort", RepoSidebarSort.Custom);
    private bool _grouped = RepoWorkspacePreferences.Read("sidebar.grouped") != "0";
    private readonly HashSet<string> _collapsed = (RepoWorkspacePreferences.Read("sidebar.collapsed") ?? "")
        .Split('\n', StringSplitOptions.RemoveEmptyEntries).ToHashSet();
    private bool _rendering;
    private string? _rowsKey;
    /// <summary>The repository or heading being dragged within the list, to reorder.</summary>
    private object? _dragging;

    public RepoSidebar()
    {
        InitializeComponent();
        FilterBox.Text = RepoWorkspacePreferences.Read("sidebar.filter") ?? "";
        AgentHandOff.AttachDrag(RepoList, item => item is SidebarRepoRow row ? AgentContexts.Repository(row.Record) : null);
        RowMenus.Attach(RepoList, (item, container) => item switch
        {
            SidebarRepoRow row => RowMenu(row, container),
            SidebarGroupRow group => GroupMenu(group),
            _ => null,
        });
        // After the agent hand-off's own handler: a heading carries no agent
        // block, which cancels its drag there, but it still drags to reorder.
        RepoList.CanDragItems = true;
        RepoList.DragItemsStarting += RepoList_DragItemsStarting;
        RepoList.DragItemsCompleted += (_, _) => _dragging = null;
        // The list handles arrow keys itself, so Alt+Shift+Up/Down is heard even when it did.
        RepoList.AddHandler(KeyDownEvent, new KeyEventHandler(RepoList_KeyDown), handledEventsToo: true);
        UpdateSortTooltip();
    }

    /// <summary>Opens Settings › Repositories; the segment shows it in place of the workspace.</summary>
    public event EventHandler? SettingsRequested;

    public static Visibility Show(bool on) => DevelopmentUi.Show(on);

    public void Attach(RepoWorkspaceModel model)
    {
        _model = model;
        model.PropertyChanged += OnModelChanged;
        model.Git.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(GitPaneModel.Panel)) SyncPanel(); };
        SyncPanel();
        Worktrees.Attach(model.Worktrees);
        Render();
    }

    private void OnModelChanged(object? sender, PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(RepoWorkspaceModel.Tracked):
            case nameof(RepoWorkspaceModel.AllTracked):
            case nameof(RepoWorkspaceModel.IsEditing):
            case nameof(RepoWorkspaceModel.IsScanning):
            case nameof(RepoWorkspaceModel.NewClones):
            case nameof(RepoWorkspaceModel.SuggestedRoots):
            case nameof(RepoWorkspaceModel.Statuses):
            case nameof(RepoWorkspaceModel.Fetching):
            case nameof(RepoWorkspaceModel.SelectedId):
            case nameof(RepoWorkspaceModel.Order):
            case nameof(RepoWorkspaceModel.Icons):
                Render();
                break;
            case nameof(RepoWorkspaceModel.IsRefreshing):
                UpdateBusy();
                break;
        }
    }

    // MARK: - Mode

    private void SyncPanel()
    {
        if (_model == null) return;
        var target = _model.Git.Panel switch
        {
            RepoPanel.History => PanelHistory,
            RepoPanel.Files => PanelFiles,
            _ => PanelChanges,
        };
        if (PanelBar.SelectedItem != target) PanelBar.SelectedItem = target;
    }

    private void PanelBar_SelectionChanged(SelectorBar sender, SelectorBarSelectionChangedEventArgs args)
    {
        if (_model != null && sender.SelectedItem?.Tag is string tag && Enum.TryParse<RepoPanel>(tag, out var panel))
            _model.Git.Panel = panel;
    }

    // MARK: - List

    private string Filter => FilterBox.Text.Trim();

    private void Render()
    {
        if (_model == null) return;
        _rendering = true;
        try
        {
            var filtering = Filter.Length > 0;
            var listed = _model.IsEditing ? _model.AllTracked : _model.Tracked;
            var rows = new List<object>();
            if (_grouped)
            {
                foreach (var section in RepoSidebarOrganizer.Sections(listed, _model.Statuses, _sort, Filter, _model.Order))
                {
                    var sectionOpen = filtering || !_collapsed.Contains(section.Id);
                    rows.Add(new SidebarSectionRow(section.Id, section.Title, section.RepositoryCount, sectionOpen));
                    if (!sectionOpen) continue;
                    foreach (var group in section.Groups)
                    {
                        // While a filter is typed every group is open, so a match is
                        // never hidden inside a collapsed folder.
                        var groupOpen = filtering || !_collapsed.Contains(group.Id);
                        rows.Add(new SidebarGroupRow(group.Id, group.Scope, group.Title, groupOpen));
                        if (!groupOpen) continue;
                        rows.AddRange(group.Records.Select(r => Row(r, showScope: false, depth: 1)));
                    }
                }
            }
            else
            {
                rows.AddRange(RepoSidebarOrganizer.Flat(listed, _model.Statuses, _sort, Filter, _model.Order)
                    .Select(r => Row(r, showScope: true, depth: 0)));
            }
            // Only a real change replaces the list, so the 30-second status refresh
            // keeps the keyboard focus and scroll position where they were.
            var key = string.Join("\n", rows.Select(r => r is SidebarRepoRow repo ? $"{repo.Id}|{repo}|{repo.IsFetching}|{repo.IsEditing}|{repo.Depth}|{repo.Icon}" : r.ToString()));
            if (key != _rowsKey)
            {
                _rowsKey = key;
                RepoList.ItemsSource = rows;
            }
            var shown = (RepoList.ItemsSource as List<object>) ?? rows;
            var selected = shown.OfType<SidebarRepoRow>().FirstOrDefault(r => r.Id == _model.SelectedId);
            if (!ReferenceEquals(RepoList.SelectedItem, selected)) RepoList.SelectedItem = selected;

            var empty = _model.AllTracked.Count == 0;
            if (empty && EmptyState.Visibility != Visibility.Visible) _ = _model.LoadSuggestedRootsAsync();
            EmptyState.Visibility = Show(empty);
            ChooseFolderButton.IsEnabled = !_model.IsScanning;
            var names = string.Join(", ", _model.SuggestedRoots);
            UseSuggestedText.Text = $"Use {names}";
            ToolTipService.SetToolTip(UseSuggestedButton, $"Track every clone in {names}, where FleetMate found some");
            UseSuggestedButton.Visibility = Show(_model.SuggestedRoots.Count > 0 && !_model.IsScanning);
            ScanningState.Visibility = Show(_model.IsScanning);
            EditButton.Content = _model.IsEditing ? "Done" : "Edit";
            EditButton.IsEnabled = _model.AllTracked.Count > 0 || _model.IsEditing;
            RenderNewClones();
            NoMatches.Visibility = Show(listed.Count > 0 && !rows.OfType<SidebarRepoRow>().Any() && filtering);
            FetchAllButton.IsEnabled = _model.Tracked.Count > 0 && _model.Fetching.Count == 0;
            UpdateBusy();
        }
        finally
        {
            _rendering = false;
        }
    }

    private SidebarRepoRow Row(RepoRecord record, bool showScope, int depth) =>
        new(record, _model!.Statuses.GetValueOrDefault(record.Id), _model.Fetching.Contains(record.Id), showScope, depth, _model.IsEditing,
            _model.Icons.GetValueOrDefault(record.Id));

    private void UpdateBusy() => BusyRing.IsActive = _model is { } m && (m.IsRefreshing || m.Fetching.Count > 0);

    private void RepoList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_rendering || _model == null) return;
        if (RepoList.SelectedItem is SidebarRepoRow row) _model.SelectedId = row.Id;
    }

    /// <summary>A click, Enter or Space on a section or group heading opens or closes it.</summary>
    private void RepoList_ItemClick(object sender, ItemClickEventArgs e)
    {
        var id = e.ClickedItem switch
        {
            SidebarSectionRow s => s.Id,
            SidebarGroupRow g => g.Id,
            _ => null,
        };
        if (id == null || Filter.Length > 0) return;
        if (!_collapsed.Remove(id)) _collapsed.Add(id);
        SaveCollapsed();
        Render();
        // Keep the keyboard on the heading just toggled.
        if ((RepoList.ItemsSource as List<object>)?.FirstOrDefault(r => r is SidebarSectionRow s && s.Id == id || r is SidebarGroupRow g && g.Id == id) is { } heading
            && RepoList.ContainerFromItem(heading) is Control container)
            container.Focus(FocusState.Keyboard);
    }

    private void SaveCollapsed() =>
        RepoWorkspacePreferences.Write("sidebar.collapsed", string.Join("\n", _collapsed.OrderBy(c => c)));

    private void FilterBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        RepoWorkspacePreferences.Write("sidebar.filter", FilterBox.Text.Length > 0 ? FilterBox.Text : null);
        Render();
    }

    // MARK: - Sort menu

    private void SortMenu_Opening(object sender, object e)
    {
        SortMenu.Items.Clear();
        SortMenu.Items.Add(new MenuFlyoutItem { Text = "Sort By", IsEnabled = false });
        foreach (var sort in Enum.GetValues<RepoSidebarSort>())
        {
            var item = new RadioMenuFlyoutItem { Text = sort.Title(), GroupName = "ReposSort", IsChecked = sort == _sort };
            item.Click += (_, _) => SetSort(sort);
            SortMenu.Items.Add(item);
        }
        SortMenu.Items.Add(RowMenus.Item("Reset Custom Order", () =>
        {
            _model?.ResetOrder();
            SetSort(RepoSidebarSort.Custom);
        }, _model?.Order.HasCustomOrder == true, tooltip: "Go back to the list by name"));
        SortMenu.Items.Add(new MenuFlyoutSeparator());
        var group = new ToggleMenuFlyoutItem { Text = "Group by Source", IsChecked = _grouped };
        group.Click += (_, _) =>
        {
            _grouped = !_grouped;
            RepoWorkspacePreferences.Write("sidebar.grouped", _grouped ? null : "0");
            UpdateSortTooltip();
            Render();
        };
        SortMenu.Items.Add(group);
        if (_model is not { } model) return;
        SortMenu.Items.Add(new MenuFlyoutSeparator());
        SortMenu.Items.Add(RowMenus.Item("Add Folder…", ChooseFolders, glyph: "\uE8F4"));
        SortMenu.Items.Add(RowMenus.Item("Find New Clones", model.FindNewClonesAsync, glyph: "\uE721",
            tooltip: "Look for clones that appeared in the watched folders"));
        SortMenu.Items.Add(RowMenus.Item("Repository Settings…", () => SettingsRequested?.Invoke(this, EventArgs.Empty), glyph: "\uE713",
            tooltip: "Every repository you can see, where each lives, and which are tracked"));
        if (!_grouped) return;
        SortMenu.Items.Add(new MenuFlyoutSeparator());
        SortMenu.Items.Add(RowMenus.Item("Expand All", () => { _collapsed.Clear(); SaveCollapsed(); Render(); }));
        SortMenu.Items.Add(RowMenus.Item("Collapse All", () =>
        {
            var listed = model.IsEditing ? model.AllTracked : model.Tracked;
            var sections = RepoSidebarOrganizer.Sections(listed, new Dictionary<string, RepoStatus>(), RepoSidebarSort.Name);
            _collapsed.Clear();
            foreach (var g in sections.SelectMany(s => s.Groups)) _collapsed.Add(g.Id);
            SaveCollapsed();
            Render();
        }));
    }

    private void SetSort(RepoSidebarSort sort)
    {
        _sort = sort;
        RepoWorkspacePreferences.Write("sidebar.sort", sort.ToString());
        UpdateSortTooltip();
        Render();
    }

    private void UpdateSortTooltip() =>
        ToolTipService.SetToolTip(SortButton, $"Sort by {_sort.Title().ToLowerInvariant()}{(_grouped ? ", grouped by source" : "")}");

    // MARK: - Actions

    private async void FetchAllButton_Click(object sender, RoutedEventArgs e)
    {
        if (_model != null) await _model.FetchAsync(_model.Tracked.Select(r => r.Id).ToList());
    }

    private MenuFlyout RowMenu(SidebarRepoRow row, FrameworkElement container)
    {
        var model = _model!;
        var menu = new MenuFlyout();
        menu.Items.Add(RowMenus.Item("Fetch", () => model.FetchAsync(new[] { row.Id }), row.IsLocal, "\uE896"));
        menu.Items.Add(new MenuFlyoutSeparator());
        var run = RepositoryRun(row.Id);
        menu.Items.Add(MoveItem("Move Up", () => MoveRepository(row.Id, -1), run != null && RepoSidebarOrder.CanMove(run.Value.Shown, row.Id, -1), VirtualKey.Up));
        menu.Items.Add(MoveItem("Move Down", () => MoveRepository(row.Id, 1), run != null && RepoSidebarOrder.CanMove(run.Value.Shown, row.Id, 1), VirtualKey.Down));
        menu.Items.Add(RowMenus.Item("Icon and Colour…", () => ShowIconPicker(row, container), glyph: "\uE790",
            tooltip: "Choose an icon and colour for this repository on this computer"));
        menu.Items.Add(new MenuFlyoutSeparator());
        menu.Items.Add(RowMenus.Item("Reveal in Explorer", () => { if (row.Record.Local is { } l) RepoShell.Reveal(l.Path); }, row.IsLocal, "\uE838"));
        menu.Items.Add(RowMenus.Item("Copy Path", () => DevelopmentUi.Copy(row.Record.Local?.Path), row.IsLocal, "\uE8C8"));
        menu.Items.Add(RowMenus.Item("Copy Name", () => DevelopmentUi.Copy(row.Record.Key.DisplayName)));
        if (row.Status?.Error is { } error)
            menu.Items.Add(RowMenus.Item("Copy Error", () => DevelopmentUi.Copy(error.Trim()), tooltip: "Copy git's full message for this repository"));
        menu.Items.Add(new MenuFlyoutSeparator());
        menu.Items.Add(RowMenus.Item(row.HideLabel, () => model.SetHidden(row.Id, !row.IsHidden), glyph: row.EyeGlyph));
        menu.Items.Add(RowMenus.Item("Stop Tracking", () => StopTracking(row), tooltip: "Leave the clone on disk and remove it from the sidebar"));
        menu.Items.Add(RowMenus.Item("Delete Local Clone…", () => DeleteCloneAsync(row), row.IsLocal, "\uE74D"));
        AgentHandOff.Prepend(menu, () => [AgentContexts.Repository(row.Record)], null);
        return menu;
    }

    private MenuFlyout GroupMenu(SidebarGroupRow group)
    {
        var menu = new MenuFlyout();
        var run = GroupRun(group.Id);
        menu.Items.Add(MoveItem("Move Up", () => MoveGroup(group.Id, -1), run != null && RepoSidebarOrder.CanMove(run.Value.Shown, group.Id, -1), VirtualKey.Up));
        menu.Items.Add(MoveItem("Move Down", () => MoveGroup(group.Id, 1), run != null && RepoSidebarOrder.CanMove(run.Value.Shown, group.Id, 1), VirtualKey.Down));
        return menu;
    }

    private static MenuFlyoutItem MoveItem(string text, Action action, bool enabled, VirtualKey key)
    {
        var item = RowMenus.Item(text, action, enabled, key == VirtualKey.Up ? "\uE70E" : "\uE70D");
        item.KeyboardAcceleratorTextOverride = key == VirtualKey.Up ? "Alt+Shift+Up" : "Alt+Shift+Down";
        return item;
    }

    // MARK: - Custom order

    private IReadOnlyList<RepoRecord> Listed => _model is { } m ? (m.IsEditing ? m.AllTracked : m.Tracked) : Array.Empty<RepoRecord>();

    /// <summary>
    /// The run a repository moves within, as the sidebar shows it now: its
    /// project or owner when grouped, else the whole list. <c>All</c> is every
    /// listed repository in the order shown, which becomes the custom order.
    /// </summary>
    private (IReadOnlyList<string> All, IReadOnlyList<string> Shown)? RepositoryRun(string id)
    {
        if (_model is not { } model) return null;
        if (!_grouped)
        {
            var all = RepoSidebarOrganizer.Flat(Listed, model.Statuses, _sort, null, model.Order).Select(r => r.Id).ToList();
            var shown = RepoSidebarOrganizer.Flat(Listed, model.Statuses, _sort, Filter, model.Order).Select(r => r.Id).ToList();
            return shown.Contains(id) ? (all, shown) : null;
        }
        var everything = RepoSidebarOrganizer.Sections(Listed, model.Statuses, _sort, null, model.Order)
            .SelectMany(s => s.Groups).SelectMany(g => g.Records).Select(r => r.Id).ToList();
        var group = RepoSidebarOrganizer.Sections(Listed, model.Statuses, _sort, Filter, model.Order)
            .SelectMany(s => s.Groups).FirstOrDefault(g => g.Records.Any(r => r.Id == id));
        return group == null ? null : (everything, group.Records.Select(r => r.Id).ToList());
    }

    /// <summary>The run a project or owner moves within: the others under the same host.</summary>
    private (IReadOnlyList<string> All, IReadOnlyList<string> Shown)? GroupRun(string id)
    {
        if (_model is not { } model || !_grouped) return null;
        var all = RepoSidebarOrganizer.Sections(Listed, model.Statuses, _sort, null, model.Order).SelectMany(s => s.Groups).Select(g => g.Id).ToList();
        var section = RepoSidebarOrganizer.Sections(Listed, model.Statuses, _sort, Filter, model.Order)
            .FirstOrDefault(s => s.Groups.Any(g => g.Id == id));
        return section == null ? null : (all, section.Groups.Select(g => g.Id).ToList());
    }

    private void MoveRepository(string id, int offset)
    {
        if (RepositoryRun(id) is { } run) PlaceRepository(id, RepoSidebarOrder.Target(run.Shown, id, offset), run);
    }

    private void PlaceRepository(string id, int index, (IReadOnlyList<string> All, IReadOnlyList<string> Shown) run)
    {
        if (_model is not { } model || index < 0 || index >= run.Shown.Count) return;
        model.SetOrder(model.Order.MoveRepository(run.All, run.Shown, id, index));
        if (_sort != RepoSidebarSort.Custom) SetSort(RepoSidebarSort.Custom);
        FocusRow(r => r is SidebarRepoRow repo && repo.Id == id);
    }

    private void MoveGroup(string id, int offset)
    {
        if (GroupRun(id) is { } run) PlaceGroup(id, RepoSidebarOrder.Target(run.Shown, id, offset), run);
    }

    private void PlaceGroup(string id, int index, (IReadOnlyList<string> All, IReadOnlyList<string> Shown) run)
    {
        if (_model is not { } model || index < 0 || index >= run.Shown.Count) return;
        model.SetOrder(model.Order.MoveGroup(run.All, run.Shown, id, index));
        if (_sort != RepoSidebarSort.Custom) SetSort(RepoSidebarSort.Custom);
        FocusRow(r => r is SidebarGroupRow g && g.Id == id);
    }

    /// <summary>Keeps the keyboard on the row just moved.</summary>
    private void FocusRow(Func<object, bool> match)
    {
        Render();
        if ((RepoList.ItemsSource as List<object>)?.FirstOrDefault(match) is { } item)
        {
            RepoList.ScrollIntoView(item);
            DispatcherQueue.TryEnqueue(() => (RepoList.ContainerFromItem(item) as Control)?.Focus(FocusState.Keyboard));
        }
    }

    /// <summary>Alt+Shift+Up and Down move the focused repository or heading.</summary>
    private void RepoList_KeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key is not (VirtualKey.Up or VirtualKey.Down) || !Keys.Alt || !Keys.Shift) return;
        var offset = e.Key == VirtualKey.Up ? -1 : 1;
        var item = e.OriginalSource is SelectorItem container ? RepoList.ItemFromContainer(container) : RepoList.SelectedItem;
        switch (item)
        {
            case SidebarRepoRow row: MoveRepository(row.Id, offset); e.Handled = true; break;
            case SidebarGroupRow group: MoveGroup(group.Id, offset); e.Handled = true; break;
        }
    }

    private void RepoList_DragItemsStarting(object sender, DragItemsStartingEventArgs e)
    {
        _dragging = e.Items.FirstOrDefault() is SidebarRepoRow or SidebarGroupRow ? e.Items[0] : null;
        if (_dragging is SidebarGroupRow group)
        {
            e.Cancel = false;
            e.Data.SetText(group.Title);
        }
        if (_dragging != null) e.Data.RequestedOperation |= DataPackageOperation.Move;
    }

    private object? DropTarget(DragEventArgs e) =>
        VisualTreeHelper.FindElementsInHostCoordinates(e.GetPosition(null), RepoList).OfType<SelectorItem>().FirstOrDefault() is { } container
            ? RepoList.ItemFromContainer(container) : null;

    private void RepoList_DragOver(object sender, DragEventArgs e)
    {
        var allowed = (_dragging, DropTarget(e)) switch
        {
            (SidebarRepoRow from, SidebarRepoRow to) => RepositoryRun(from.Id)?.Shown.Contains(to.Id) == true,
            (SidebarGroupRow from, SidebarGroupRow to) => GroupRun(from.Id)?.Shown.Contains(to.Id) == true,
            _ => false,
        };
        e.AcceptedOperation = allowed ? DataPackageOperation.Move : DataPackageOperation.None;
        if (allowed) e.DragUIOverride.Caption = "Move here";
    }

    /// <summary>A drop on another row of the same run takes that row's place.</summary>
    private void RepoList_Drop(object sender, DragEventArgs e)
    {
        var target = DropTarget(e);
        switch (_dragging)
        {
            case SidebarRepoRow from when target is SidebarRepoRow to && RepositoryRun(from.Id) is { } run:
                PlaceRepository(from.Id, run.Shown.ToList().IndexOf(to.Id), run);
                break;
            case SidebarGroupRow from when target is SidebarGroupRow to && GroupRun(from.Id) is { } groups:
                PlaceGroup(from.Id, groups.Shown.ToList().IndexOf(to.Id), groups);
                break;
        }
        _dragging = null;
    }

    // MARK: - Icon and colour

    /// <summary>
    /// The icon and colour picker for one repository, anchored to its row.
    /// A choice applies at once; No Icon returns it to the plain look. No
    /// colour on offer is red.
    /// </summary>
    private void ShowIconPicker(SidebarRepoRow row, FrameworkElement anchor)
    {
        if (_model is not { } model) return;
        var current = model.Icons.GetValueOrDefault(row.Id);
        var flyout = new Flyout { Placement = FlyoutPlacementMode.RightEdgeAlignedTop };
        var panel = new StackPanel { Spacing = 8, Width = 300 };
        panel.Children.Add(new TextBlock { Text = $"Icon and colour for {row.Name}", Style = (Style)Application.Current.Resources["BodyStrongTextBlockStyle"],
            TextTrimming = TextTrimming.CharacterEllipsis });
        panel.Children.Add(new TextBlock { Text = "Kept on this computer only.", Foreground = RepoBrushes.Secondary,
            Style = (Style)Application.Current.Resources["CaptionTextBlockStyle"] });

        var icons = new GridView { SelectionMode = ListViewSelectionMode.Single, MaxHeight = 180 };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(icons, "Icon");
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetAutomationId(icons, "RepoIconChoices");
        foreach (var option in RepoIconPalette.Icons)
        {
            var item = new GridViewItem { Content = new FontIcon { Glyph = option.Glyph, FontSize = 16 }, Tag = option.Id, Width = 40, Height = 36 };
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(item, option.Name);
            ToolTipService.SetToolTip(item, option.Name);
            icons.Items.Add(item);
            if (option.Id == current?.Icon) icons.SelectedItem = item;
        }
        var colours = new GridView { SelectionMode = ListViewSelectionMode.Single };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(colours, "Colour");
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetAutomationId(colours, "RepoColourChoices");
        var accent = new GridViewItem { Content = Swatch(DevelopmentUi.Theme("AccentFillColorDefaultBrush")), Tag = "", Width = 36, Height = 32 };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(accent, "Accent colour");
        ToolTipService.SetToolTip(accent, "Accent colour");
        colours.Items.Add(accent);
        if (current?.Tint == null) colours.SelectedItem = accent;
        foreach (var option in RepoIconPalette.Colours)
        {
            var c = RepoIconPalette.Colour(option.Hex)!.Value;
            var item = new GridViewItem { Content = Swatch(new SolidColorBrush(Windows.UI.Color.FromArgb(255, c.R, c.G, c.B))), Tag = option.Hex, Width = 36, Height = 32 };
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(item, option.Name);
            ToolTipService.SetToolTip(item, option.Name);
            colours.Items.Add(item);
            if (string.Equals(option.Hex, current?.Tint, StringComparison.OrdinalIgnoreCase)) colours.SelectedItem = item;
        }

        void Apply()
        {
            var icon = (icons.SelectedItem as GridViewItem)?.Tag as string;
            var tint = (colours.SelectedItem as GridViewItem)?.Tag as string;
            // A colour picked before an icon colours a folder.
            if (icon == null && !string.IsNullOrEmpty(tint)) icon = "sf:folder";
            if (icon == null) return;
            model.SetIcon(row.Id, new RepoIconChoice { Icon = icon, Tint = string.IsNullOrEmpty(tint) ? null : tint });
        }
        icons.SelectionChanged += (_, _) => Apply();
        colours.SelectionChanged += (_, _) => Apply();

        panel.Children.Add(new TextBlock { Text = "Icon", Style = (Style)Application.Current.Resources["CaptionTextBlockStyle"] });
        panel.Children.Add(icons);
        panel.Children.Add(new TextBlock { Text = "Colour", Style = (Style)Application.Current.Resources["CaptionTextBlockStyle"] });
        panel.Children.Add(colours);
        var none = new Button { Content = "No Icon", IsEnabled = current != null };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetAutomationId(none, "RepoIconNone");
        ToolTipService.SetToolTip(none, "Show this repository without an icon");
        none.Click += (_, _) => { flyout.Hide(); model.SetIcon(row.Id, null); };
        var done = new Button { Content = "Done", Style = (Style)Application.Current.Resources["AccentButtonStyle"] };
        done.Click += (_, _) => flyout.Hide();
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right };
        buttons.Children.Add(none);
        buttons.Children.Add(done);
        panel.Children.Add(buttons);
        flyout.Content = panel;
        flyout.Opened += (_, _) => (icons.SelectedItem as Control ?? icons.Items.FirstOrDefault() as Control)?.Focus(FocusState.Programmatic);
        flyout.ShowAt(anchor);
    }

    private static UIElement Swatch(Brush fill) => new Microsoft.UI.Xaml.Shapes.Ellipse { Width = 18, Height = 18, Fill = fill };

    /// <summary>For the capture: the icon and colour picker open on the first repository with a choice.</summary>
    public void ShowIconPickerForCapture()
    {
        if (_model == null) return;
        var row = (RepoList.ItemsSource as List<object>)?.OfType<SidebarRepoRow>().FirstOrDefault(r => r.Icon != null);
        if (row != null && RepoList.ContainerFromItem(row) is FrameworkElement container) ShowIconPicker(row, container);
    }

    /// <summary>For the capture: the worktrees pane checked, with its first worktree selected.</summary>
    public Task ShowWorktreesForCaptureAsync() => Worktrees.ShowForCaptureAsync();

    private void HideButton_Click(object sender, RoutedEventArgs e)
    {
        if (_model != null && (sender as FrameworkElement)?.Tag is SidebarRepoRow row) _model.SetHidden(row.Id, !row.IsHidden);
    }

    private void MoreButton_Click(object sender, RoutedEventArgs e)
    {
        if (_model == null || sender is not FrameworkElement { Tag: SidebarRepoRow row } button) return;
        var menu = new MenuFlyout { Placement = FlyoutPlacementMode.BottomEdgeAlignedRight };
        menu.Items.Add(RowMenus.Item("Stop Tracking", () => StopTracking(row), tooltip: "Leave the clone on disk and remove it from the sidebar"));
        menu.Items.Add(RowMenus.Item("Delete Local Clone…", () => DeleteCloneAsync(row), row.IsLocal, "\uE74D"));
        menu.ShowAt(button);
    }

    private void StopTracking(SidebarRepoRow row)
    {
        if (_model == null) return;
        _model.StopTracking(row.Id);
        RepoWorkspaceModel.NotifyRegistryChanged();
    }

    /// <summary>
    /// Deleting is destructive, so it checks first. Nothing to lose: one plain
    /// confirmation. Uncommitted changes, unpushed commits, stashes or other
    /// worktrees: a warning that says exactly what would be lost, and a button
    /// that says so. Either way the folder goes to the Recycle Bin, not away.
    /// </summary>
    private async Task DeleteCloneAsync(SidebarRepoRow row)
    {
        if (_model == null || row.Record.Local is not { } local) return;
        CloneRemovalCheck check;
        BusyRing.IsActive = true;
        try
        {
            check = await _model.RemovalCheckAsync(row.Id);
        }
        catch (RepoException ex)
        {
            await RepoDialogs.NoticeAsync(XamlRoot, "Could not check the clone", ex.Message);
            return;
        }
        finally
        {
            UpdateBusy();
        }
        var name = row.Record.Key.DisplayName;
        var confirmed = check.IsSafe
            ? await RepoDialogs.ConfirmAsync(XamlRoot, "Delete Local Clone", RepoWorkspaceText.SafeDeleteMessage(name, local.Path), "Move to Recycle Bin")
            : await RepoDialogs.CloneLossAsync(XamlRoot, name, local.Path, check.LossDescription);
        if (confirmed) await _model.RemoveCloneAsync(row.Id);
    }

    private void EditButton_Click(object sender, RoutedEventArgs e)
    {
        if (_model == null) return;
        _model.IsEditing = !_model.IsEditing;
        if (!_model.IsEditing) _model.ReloadRecords();
    }

    // MARK: - Choose Folder

    private void ChooseFolderButton_Click(object sender, RoutedEventArgs e) => ChooseFolders();

    private async void UseSuggestedButton_Click(object sender, RoutedEventArgs e)
    {
        if (_model == null || _model.SuggestedRoots.Count == 0) return;
        await _model.TrackFoldersAsync(_model.SuggestedRoots.ToList());
        RepoWorkspaceModel.NotifyRegistryChanged();
    }

    /// <summary>
    /// Picks one or more folders, watches them and tracks every clone found in
    /// them. No further questions: the person said where their code is.
    /// </summary>
    private async void ChooseFolders()
    {
        if (_model == null) return;
        var developer = RepoSettings.Expand(@"~\Developer");
        var folders = RepoFolderPicker.Pick("Choose the folder where you keep your code", multiple: true,
            Directory.Exists(developer) ? developer : Environment.GetFolderPath(Environment.SpecialFolder.UserProfile));
        if (folders.Count == 0) return;
        await _model.TrackFoldersAsync(folders);
        RepoWorkspaceModel.NotifyRegistryChanged();
    }

    // MARK: - New clones

    private void RenderNewClones()
    {
        var clones = _model!.NewClones;
        NewClonesBar.IsOpen = clones.Count > 0;
        if (clones.Count == 0) return;
        NewClonesBar.Message = RepoWorkspaceText.NewClonesSummary(clones, RepoWorkspaceText.ScanRoots(_model.Manager));
        ToolTipService.SetToolTip(NewClonesBar, string.Join("\n", clones.Select(c => c.Key?.DisplayName ?? c.Path)));
    }

    /// <summary>
    /// The review list: a box per offered clone, ticked unless its settings can
    /// run commands, which it then says. Ignore All records every one untracked;
    /// Add tracks the ticked ones and leaves the rest offered.
    /// </summary>
    private void ReviewNewClonesButton_Click(object sender, RoutedEventArgs e)
    {
        if (_model is not { NewClones.Count: > 0 } model) return;
        var flyout = new Flyout { Placement = FlyoutPlacementMode.BottomEdgeAlignedRight };
        var panel = new StackPanel { Spacing = 8, Width = 400 };
        panel.Children.Add(new TextBlock { Text = "New repositories", Style = (Style)Application.Current.Resources["BodyStrongTextBlockStyle"] });
        var list = new StackPanel { Spacing = 4 };
        var add = new Button { Style = (Style)Application.Current.Resources["AccentButtonStyle"] };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetAutomationId(add, "ReposAddNewClones");
        void UpdateAdd()
        {
            var count = model.NewClones.Count(c => model.NewClonesSelected.Contains(c.Path));
            add.Content = count == 0 ? "Add" : $"Add {count}";
            add.IsEnabled = count > 0;
        }
        foreach (var clone in model.NewClones)
        {
            var name = clone.Key?.DisplayName ?? Path.GetFileName(clone.Path);
            var label = new StackPanel();
            label.Children.Add(new TextBlock { Text = name, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis });
            label.Children.Add(new TextBlock { Text = RepoShell.Abbreviate(clone.Path), Foreground = RepoBrushes.Secondary,
                Style = (Style)Application.Current.Resources["CaptionTextBlockStyle"], TextTrimming = TextTrimming.CharacterEllipsis });
            if (clone.RunsCommands)
                label.Children.Add(new TextBlock
                {
                    Text = "This repository's settings can run commands: " + string.Join(", ", clone.CommandConfig),
                    Style = (Style)Application.Current.Resources["CaptionTextBlockStyle"],
                    TextWrapping = TextWrapping.Wrap,
                    Foreground = RepoBrushes.Warning,
                });
            var box = new CheckBox { Content = label, IsChecked = model.NewClonesSelected.Contains(clone.Path) };
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(box, name);
            var clonePath = clone.Path;
            box.Click += (_, _) =>
            {
                if (box.IsChecked == true) model.NewClonesSelected.Add(clonePath);
                else model.NewClonesSelected.Remove(clonePath);
                UpdateAdd();
            };
            list.Children.Add(box);
        }
        panel.Children.Add(new ScrollViewer { Content = list, MaxHeight = 360, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });

        var ignore = new Button { Content = "Ignore All" };
        ToolTipService.SetToolTip(ignore, "Leave them untracked and don't ask about them again");
        var cancel = new Button { Content = "Cancel" };
        var buttons = new Grid { ColumnSpacing = 8 };
        buttons.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        buttons.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        buttons.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Grid.SetColumn(cancel, 1);
        Grid.SetColumn(add, 2);
        buttons.Children.Add(ignore);
        buttons.Children.Add(cancel);
        buttons.Children.Add(add);
        panel.Children.Add(buttons);
        ignore.Click += (_, _) => { flyout.Hide(); model.IgnoreNewClones(); };
        cancel.Click += (_, _) => flyout.Hide();
        add.Click += async (_, _) => { flyout.Hide(); await model.AddSelectedNewClonesAsync(); };
        UpdateAdd();
        flyout.Content = panel;
        flyout.ShowAt(ReviewNewClonesButton);
    }
}
