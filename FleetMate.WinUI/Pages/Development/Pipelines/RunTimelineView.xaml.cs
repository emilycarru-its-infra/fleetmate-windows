using FleetMate.Core.Development;
using FleetMate.Core.Models.Projects;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Serilog;
using Windows.System;

namespace FleetMate.WinUI.Pages.Development.Pipelines;

/// <summary>
/// A run's stages, jobs and steps in an outline, with the selected node's log
/// beside it. It opens on the first failed step, else the one waiting for an
/// approval, else the one running, and follows a running node until the person
/// picks another. Logs are drawn a line at a time as the list scrolls, so a
/// log of any size stays responsive.
/// </summary>
public sealed partial class RunTimelineView : UserControl
{
    private sealed record LoadedLog(string Key, RunNodeState State, string Raw, RunLogDocument Doc, List<LogLineItem> Items);

    private static readonly TimeSpan PollEvery = TimeSpan.FromSeconds(5);

    private readonly DispatcherTimer _poll = new() { Interval = PollEvery };
    private readonly Dictionary<string, LoadedLog> _cache = new();
    private readonly List<LogLineItem> _marked = new();

    private PipelineRun? _run;
    private RunTimeline _raw = RunTimeline.Empty;
    private RunTimeline _timeline = RunTimeline.Empty;
    private HashSet<string>? _open;
    private RunSelection? _selection;
    private bool _followsActive = true;
    private bool _rendering;
    private bool _stacked;
    private bool _paused;
    private double _outlineWidth;
    private int _generation;
    private int _logGeneration;
    private CancellationTokenSource? _request;
    private CancellationTokenSource? _logRequest;

    private LoadedLog? _log;
    private HashSet<int> _collapsed = new();
    private int _knownGroups;
    private List<int> _matches = new();
    private int _matchAt = -1;
    private ScrollViewer? _logScroller;
    private bool _userScroll;

    public RunTimelineView()
    {
        InitializeComponent();
        _outlineWidth = RunOutlineStore.Load();
        OutlineColumn.Width = new GridLength(_outlineWidth);
        _poll.Tick += async (_, _) => { if (!_paused) await LoadAsync(initial: false); };
        Unloaded += (_, _) => Pause();
        LogList.Loaded += (_, _) => HookScroller();
        LogList.AddHandler(PointerPressedEvent, new PointerEventHandler((_, _) => _userScroll = true), true);
        LogList.AddHandler(PointerWheelChangedEvent, new PointerEventHandler((_, _) => _userScroll = true), true);
        LogList.AddHandler(KeyDownEvent, new KeyEventHandler((_, _) => _userScroll = true), true);
        AddAccelerator(VirtualKey.F, VirtualKeyModifiers.Control, () => FindToggle.IsChecked = true);
        AddAccelerator(VirtualKey.F3, VirtualKeyModifiers.None, () => Step(forward: true));
        AddAccelerator(VirtualKey.F3, VirtualKeyModifiers.Shift, () => Step(forward: false));
    }

    /// <summary>Raised after the timeline was read, so the run's actions can follow what failed.</summary>
    public event EventHandler? TimelineChanged;

    public RunTimeline Timeline => _timeline;

    private void AddAccelerator(VirtualKey key, VirtualKeyModifiers modifiers, Action invoke)
    {
        var accelerator = new KeyboardAccelerator { Key = key, Modifiers = modifiers };
        accelerator.Invoked += (_, e) =>
        {
            e.Handled = true;
            invoke();
        };
        Root.KeyboardAccelerators.Add(accelerator);
    }

    // MARK: - Showing a run

    public async Task ShowAsync(PipelineRun run)
    {
        Pause();
        _paused = false;
        _run = run;
        _raw = _timeline = RunTimeline.Empty;
        _open = null;
        _selection = null;
        _followsActive = true;
        _cache.Clear();
        _log = null;
        CancelLog();
        FindToggle.IsChecked = false;
        OutlineList.ItemsSource = null;
        LogList.ItemsSource = null;
        Body.Visibility = Visibility.Collapsed;
        MessageText.Visibility = Visibility.Collapsed;
        LoadingPanel.Visibility = Visibility.Visible;
        await LoadAsync(initial: true);
    }

    /// <summary>The run's own summary changed: a run that finished is read once more, so its last steps show.</summary>
    public async Task RefreshAsync()
    {
        if (_run != null && !_paused) await LoadAsync(initial: false);
    }

    /// <summary>The Reload button: forget what was read, then read the run and the selected log again.</summary>
    public async Task ReloadAsync()
    {
        if (_run == null) return;
        _paused = false;
        _cache.Clear();
        _log = null;
        await LoadAsync(initial: _timeline.IsEmpty);
    }

    /// <summary>Stop reading, e.g. when Pipelines is hidden; what was drawn stays.</summary>
    public void Pause()
    {
        _poll.Stop();
        _paused = true;
        var pending = _request != null || LoadingPanel.Visibility == Visibility.Visible;
        _request?.Cancel();
        _request = null;
        _generation++;
        CancelLog();
        if (pending && _timeline.IsEmpty && _run != null) ShowMessage(PipelineRunDetailText.LogPaused);
    }

    /// <summary>Pipelines is shown again: read a run that never finished loading, and keep following one that is active.</summary>
    public void Resume()
    {
        if (_run == null || !_paused) return;
        _paused = false;
        if (_timeline.IsEmpty) _ = LoadAsync(initial: true);
        else StartOrStopPolling();
    }

    /// <summary>The approvals changed: show them again on the timeline already read, with no request.</summary>
    public void ReapplyApprovals()
    {
        if (_run == null || _timeline.IsEmpty) return;
        _timeline = PipelineRunData.Present(_raw, _run);
        RenderOutline();
        UpdateTitle();
        TimelineChanged?.Invoke(this, EventArgs.Empty);
    }

    private void CancelLog()
    {
        _logRequest?.Cancel();
        _logRequest = null;
        _logGeneration++;
        LogProgress.IsActive = false;
        LogProgress.Visibility = Visibility.Collapsed;
    }

    private void ShowMessage(string text)
    {
        LoadingPanel.Visibility = Visibility.Collapsed;
        Body.Visibility = Visibility.Collapsed;
        MessageText.Text = text;
        MessageText.Visibility = Visibility.Visible;
    }

    // MARK: - Reading the timeline

    private async Task LoadAsync(bool initial)
    {
        if (_run is not { } run) return;
        _request?.Cancel();
        var request = _request = new CancellationTokenSource();
        var generation = ++_generation;
        try
        {
            var raw = await PipelineRunData.RawTimelineAsync(run, request.Token);
            if (generation != _generation || request.IsCancellationRequested) return;
            Apply(run, raw);
        }
        catch (OperationCanceledException) when (request.IsCancellationRequested) { }
        catch (Exception ex)
        {
            if (generation != _generation || request.IsCancellationRequested) return;
            Log.Error(ex, "[pipelines] Failed to read the timeline for {Run}", run.Id);
            // A read that fails while following a run leaves what is shown; only a first read has nothing to fall back on.
            if (initial || _timeline.IsEmpty) ShowMessage($"Could not read this run.\n\n{ex.Message}");
        }
        finally
        {
            if (ReferenceEquals(_request, request)) _request = null;
            request.Dispose();
        }
    }

    private void Apply(PipelineRun run, RunTimeline raw)
    {
        _raw = raw;
        _timeline = PipelineRunData.Present(raw, run);
        LoadingPanel.Visibility = Visibility.Collapsed;

        if (_timeline.IsEmpty)
        {
            ShowMessage(run.Status.IsActive() ? "Nothing has started. This run has no jobs yet." : "This run has no stages, jobs or steps to show.");
            StartOrStopPolling();
            TimelineChanged?.Invoke(this, EventArgs.Empty);
            return;
        }

        MessageText.Visibility = Visibility.Collapsed;
        Body.Visibility = Visibility.Visible;

        var changed = false;
        if (_timeline.Resolve(_selection) == null || (_followsActive && _timeline.IsActive))
        {
            var next = _timeline.ActiveSelection();
            if (next != null && next != _selection)
            {
                _selection = next;
                changed = true;
            }
        }
        _open ??= RunOutline.DefaultOpen(_timeline, _selection);
        if (changed && _selection != null) _open.UnionWith(RunOutline.Ancestors(_timeline, _selection));

        RenderOutline(scrollToSelection: changed);
        UpdateTitle();
        EnsureLog(fresh: changed);
        StartOrStopPolling();
        TimelineChanged?.Invoke(this, EventArgs.Empty);
    }

    private void StartOrStopPolling()
    {
        if (_paused) return;
        var live = _timeline.IsActive || _run?.Status.IsActive() == true;
        if (live && !_poll.IsEnabled) _poll.Start();
        else if (!live && _poll.IsEnabled) _poll.Stop();
    }

    // MARK: - Outline

    private void RenderOutline(bool scrollToSelection = false)
    {
        if (_open == null) return;
        var now = DateTime.UtcNow;
        var rows = RunOutline.Flatten(_timeline, _open).Select(entry => new RunOutlineRow(entry, now)).ToList();
        _rendering = true;
        try
        {
            OutlineList.ItemsSource = rows;
            if (_selection != null) OutlineList.SelectedItem = rows.FirstOrDefault(row => row.Selection == _selection);
        }
        finally { _rendering = false; }
        if (scrollToSelection && OutlineList.SelectedItem != null) OutlineList.ScrollIntoView(OutlineList.SelectedItem);
    }

    private void OutlineList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_rendering || OutlineList.SelectedItem is not RunOutlineRow row) return;
        Choose(row.Selection);
    }

    /// <summary>The person picked a row; from then on the outline stays where they put it.</summary>
    private void Choose(RunSelection selection)
    {
        if (selection == _selection) return;
        _followsActive = false;
        _selection = selection;
        UpdateTitle();
        EnsureLog(fresh: true);
    }

    private void Toggle(RunSelection selection)
    {
        if (_open == null) return;
        var key = RunOutline.Key(selection);
        if (!_open.Remove(key)) _open.Add(key);
        RenderOutline();
    }

    private void Chevron_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: RunOutlineRow row }) Toggle(row.Selection);
    }

    private void ExpandAll_Click(object sender, RoutedEventArgs e) => ExpandAll();

    private void CollapseAll_Click(object sender, RoutedEventArgs e) => CollapseAll();

    private void ExpandAll()
    {
        _open = RunOutline.AllKeys(_timeline);
        RenderOutline();
    }

    private void CollapseAll()
    {
        _open = new HashSet<string>();
        RenderOutline();
    }

    private void OutlineList_KeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (OutlineList.SelectedItem is not RunOutlineRow { HasChildren: true } row) return;
        var open = row.Entry.IsExpanded;
        if (e.Key == VirtualKey.Right && !open || e.Key == VirtualKey.Left && open)
        {
            e.Handled = true;
            Toggle(row.Selection);
        }
    }

    /// <summary>Right-click, Shift+F10 or the context key on a row: Show Log, Expand All, Collapse All, Copy Name.</summary>
    private void OutlineList_ContextRequested(UIElement sender, ContextRequestedEventArgs args)
    {
        var container = default(ListViewItem);
        for (var element = args.OriginalSource as DependencyObject; element != null && container == null; element = VisualTreeHelper.GetParent(element))
            container = element as ListViewItem;
        if (container == null || OutlineList.ItemFromContainer(container) is not RunOutlineRow row) return;
        args.Handled = true;

        var menu = new MenuFlyout();
        var show = new MenuFlyoutItem { Text = "Show Log", Icon = new FontIcon { Glyph = "\uE8A5" } };
        show.Click += (_, _) => Choose(row.Selection);
        menu.Items.Add(show);
        if (row.HasChildren)
        {
            var fold = new MenuFlyoutItem { Text = row.Entry.IsExpanded ? "Collapse" : "Expand" };
            fold.Click += (_, _) => Toggle(row.Selection);
            menu.Items.Add(fold);
        }
        menu.Items.Add(new MenuFlyoutSeparator());
        var expand = new MenuFlyoutItem { Text = "Expand All", Icon = new FontIcon { Glyph = "\uE8A9" } };
        expand.Click += (_, _) => ExpandAll();
        var collapse = new MenuFlyoutItem { Text = "Collapse All", Icon = new FontIcon { Glyph = "\uE8A8" } };
        collapse.Click += (_, _) => CollapseAll();
        menu.Items.Add(expand);
        menu.Items.Add(collapse);
        menu.Items.Add(new MenuFlyoutSeparator());
        var copy = new MenuFlyoutItem { Text = "Copy Name", Icon = new FontIcon { Glyph = "\uE8C8" } };
        copy.Click += (_, _) => DevelopmentUi.Copy(row.Name);
        menu.Items.Add(copy);
        if (args.TryGetPosition(container, out var point)) menu.ShowAt(container, new FlyoutShowOptions { Position = point });
        else menu.ShowAt(container);
    }

    // MARK: - The selected node's log

    private void UpdateTitle()
    {
        var node = _timeline.Resolve(_selection);
        NodeTitle.Text = node?.Name ?? "";
        NodeIcon.Visibility = DevelopmentUi.Show(node != null);
        if (node != null)
        {
            NodeIcon.Status = node.State.ToStatus();
            NodeIcon.AwaitingApproval = node.State == RunNodeState.Waiting;
        }
        RawButton.IsEnabled = _log is { Raw.Length: > 0 };
    }

    private void EnsureLog(bool fresh)
    {
        var node = _timeline.Resolve(_selection);
        if (node == null)
        {
            ShowEmpty(PipelineRunDetailText.EmptyNodeLog(null));
            return;
        }
        var key = RunOutline.Key(node.Selection);
        var stale = _log == null || _log.Key != key || _log.State != node.State || node.State.IsActive();
        if (fresh || stale) _ = LoadLogAsync(node, fresh);
    }

    private async Task LoadLogAsync(RunNode node, bool fresh)
    {
        if (_run is not { } run) return;
        CancelLog();
        var key = RunOutline.Key(node.Selection);

        // A stage has no log of its own, and a step that has not run, was skipped or waits has nothing to fetch.
        if (node.Selection.Kind == RunSelection.NodeKind.Stage || node.State is RunNodeState.Pending or RunNodeState.Skipped or RunNodeState.Waiting)
        {
            ShowEmpty(PipelineRunDetailText.EmptyNodeLog(node));
            return;
        }
        if (!node.State.IsActive() && _cache.TryGetValue(key, out var cached) && cached.State == node.State)
        {
            Show(cached, fresh, node);
            return;
        }

        var request = _logRequest = new CancellationTokenSource();
        var generation = ++_logGeneration;
        LogProgress.Visibility = Visibility.Visible;
        LogProgress.IsActive = true;
        if (fresh)
        {
            LogList.ItemsSource = null;
            EmptyLog.Visibility = Visibility.Collapsed;
        }
        try
        {
            var raw = await PipelineRunData.LogAsync(run, node, request.Token);
            if (generation != _logGeneration || request.IsCancellationRequested) return;
            // Reading and shaping a long log happens off the UI thread.
            var loaded = await Task.Run(() =>
            {
                var doc = RunLogDocument.Parse(raw);
                return new LoadedLog(key, node.State, raw, doc, doc.Lines.Select(line => new LogLineItem(line)).ToList());
            });
            if (generation != _logGeneration || request.IsCancellationRequested) return;
            if (!node.State.IsActive()) _cache[key] = loaded;
            Show(loaded, fresh, node);
        }
        catch (OperationCanceledException) when (request.IsCancellationRequested) { }
        catch (Exception ex)
        {
            if (generation != _logGeneration || request.IsCancellationRequested) return;
            Log.Error(ex, "[pipelines] Failed to load the log of {Node} in {Run}", node.Name, run.Id);
            if (fresh || _log == null) ShowEmpty(("Could not load this log", ex.Message));
        }
        finally
        {
            if (generation == _logGeneration)
            {
                LogProgress.IsActive = false;
                LogProgress.Visibility = Visibility.Collapsed;
            }
        }
    }

    private void ShowEmpty((string Title, string Detail) text)
    {
        _log = null;
        LogList.ItemsSource = null;
        ClearMatches();
        EmptyTitle.Text = text.Title;
        EmptyDetail.Text = text.Detail;
        EmptyLog.Visibility = Visibility.Visible;
        RawButton.IsEnabled = false;
        UpdateFindCount();
    }

    private void Show(LoadedLog loaded, bool fresh, RunNode node)
    {
        var same = _log != null && _log.Key == loaded.Key;
        if (same && !fresh && _log!.Raw == loaded.Raw)
        {
            _log = loaded;
            return;
        }
        var offset = same && !fresh ? _logScroller?.VerticalOffset ?? 0 : 0;

        if (!same || fresh)
        {
            _collapsed = loaded.Doc.DefaultCollapsed();
            _knownGroups = loaded.Doc.GroupCount;
        }
        else
        {
            // Groups that appear as a running log grows start closed, unless something in them failed.
            foreach (var group in loaded.Doc.DefaultCollapsed().Where(g => g >= _knownGroups)) _collapsed.Add(group);
            _knownGroups = loaded.Doc.GroupCount;
        }
        _log = loaded;
        foreach (var item in loaded.Items.Where(i => i.IsHeader)) item.IsCollapsed = _collapsed.Contains(item.Line.Opens!.Value);

        if (loaded.Doc.Lines.Count == 0)
        {
            ShowEmpty(PipelineRunDetailText.EmptyNodeLog(node));
            _log = loaded;
            return;
        }

        EmptyLog.Visibility = Visibility.Collapsed;
        RawButton.IsEnabled = true;
        RenderLog();
        RecomputeMatches(keepPosition: same && !fresh);

        if (FollowToggle.IsChecked == true && node.State.IsActive()) ScrollToEnd();
        else if (same && !fresh) RestoreOffset(offset);
        else if (loaded.Items.FirstOrDefault(i => i.Line.Kind == RunLogKind.Error) is { } failure && !node.State.IsActive())
            ScrollTo(failure);
    }

    private void RenderLog()
    {
        if (_log == null) return;
        var items = _log.Items;
        LogList.ItemsSource = _log.Doc.Visible(_collapsed).Select(i => items[i]).ToList();
    }

    private void LogList_ItemClick(object sender, ItemClickEventArgs e)
    {
        if (e.ClickedItem is not LogLineItem { IsHeader: true } header || _log == null) return;
        var group = header.Line.Opens!.Value;
        header.IsCollapsed = !_collapsed.Remove(group);
        if (header.IsCollapsed) _collapsed.Add(group);
        RenderLog();
        ScrollTo(header);
    }

    // MARK: - Scrolling

    private void HookScroller()
    {
        if (_logScroller != null) return;
        _logScroller = FindScroller(LogList);
        if (_logScroller != null) _logScroller.ViewChanged += LogScroller_ViewChanged;
    }

    private static ScrollViewer? FindScroller(DependencyObject root)
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is ScrollViewer viewer) return viewer;
            if (FindScroller(child) is { } found) return found;
        }
        return null;
    }

    /// <summary>
    /// Scrolling by hand up leaves a running log; reaching its end again
    /// follows it once more. Moves the code makes itself never count.
    /// </summary>
    private void LogScroller_ViewChanged(object? sender, ScrollViewerViewChangedEventArgs e)
    {
        if (e.IsIntermediate || !_userScroll || _logScroller is not { } scroller) return;
        _userScroll = false;
        var atEnd = scroller.VerticalOffset >= scroller.ScrollableHeight - 8;
        if (FollowToggle.IsChecked != atEnd) FollowToggle.IsChecked = atEnd;
    }

    private void ScrollToEnd()
    {
        if (LogList.ItemsSource is IList<LogLineItem> { Count: > 0 } items) ScrollTo(items[^1], ScrollIntoViewAlignment.Leading);
    }

    private void ScrollTo(LogLineItem item, ScrollIntoViewAlignment alignment = ScrollIntoViewAlignment.Default)
    {
        _userScroll = false;
        LogList.UpdateLayout();
        LogList.ScrollIntoView(item, alignment);
    }

    private void RestoreOffset(double offset)
    {
        _userScroll = false;
        LogList.UpdateLayout();
        _logScroller?.ChangeView(null, offset, null, disableAnimation: true);
    }

    private void FollowToggle_Changed(object sender, RoutedEventArgs e)
    {
        if (FollowToggle.IsChecked == true && _timeline.Resolve(_selection) is { State: var state } && state.IsActive()) ScrollToEnd();
    }

    // MARK: - Find

    private void FindToggle_Changed(object sender, RoutedEventArgs e)
    {
        var on = FindToggle.IsChecked == true;
        FindBar.Visibility = DevelopmentUi.Show(on);
        if (on)
        {
            FindBox.Focus(FocusState.Programmatic);
            FindBox.SelectAll();
            RecomputeMatches(keepPosition: false);
        }
        else
        {
            ClearMatches();
            UpdateFindCount();
        }
    }

    private void FindBox_TextChanged(object sender, TextChangedEventArgs e) => RecomputeMatches(keepPosition: false);

    private void FindBox_KeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key == VirtualKey.Enter)
        {
            e.Handled = true;
            Step(forward: !Microsoft.UI.Input.InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Shift).HasFlag(Windows.UI.Core.CoreVirtualKeyStates.Down));
        }
        else if (e.Key == VirtualKey.Escape)
        {
            e.Handled = true;
            FindToggle.IsChecked = false;
        }
    }

    private void FindNext_Click(object sender, RoutedEventArgs e) => Step(forward: true);

    private void FindPrevious_Click(object sender, RoutedEventArgs e) => Step(forward: false);

    private void FindClose_Click(object sender, RoutedEventArgs e) => FindToggle.IsChecked = false;

    private void ClearMatches()
    {
        foreach (var item in _marked)
        {
            item.IsMatch = false;
            item.IsCurrent = false;
        }
        _marked.Clear();
        _matches = new List<int>();
        _matchAt = -1;
    }

    private void RecomputeMatches(bool keepPosition)
    {
        var previous = keepPosition ? _matchAt : -1;
        ClearMatches();
        if (FindToggle.IsChecked != true || _log == null || string.IsNullOrEmpty(FindBox.Text))
        {
            UpdateFindCount();
            return;
        }
        _matches = _log.Doc.Find(FindBox.Text);
        foreach (var index in _matches)
        {
            _log.Items[index].IsMatch = true;
            _marked.Add(_log.Items[index]);
        }
        if (_matches.Count > 0) GoTo(Math.Min(Math.Max(previous, 0), _matches.Count - 1), scroll: !keepPosition);
        else UpdateFindCount();
    }

    private void Step(bool forward)
    {
        if (FindToggle.IsChecked != true || _matches.Count == 0) return;
        GoTo(RunLogDocument.Step(_matches, _matchAt, forward), scroll: true);
    }

    private void GoTo(int at, bool scroll)
    {
        if (_log == null || at < 0 || at >= _matches.Count) return;
        if (_matchAt >= 0 && _matchAt < _matches.Count) _log.Items[_matches[_matchAt]].IsCurrent = false;
        _matchAt = at;
        var line = _matches[at];
        var item = _log.Items[line];
        item.IsCurrent = true;
        if (scroll)
        {
            // A match inside a closed group opens it.
            var closed = _log.Doc.GroupsAround(line).Where(_collapsed.Contains).ToList();
            if (closed.Count > 0)
            {
                foreach (var group in closed) _collapsed.Remove(group);
                foreach (var header in _log.Items.Where(i => i.IsHeader && closed.Contains(i.Line.Opens!.Value))) header.IsCollapsed = false;
                RenderLog();
            }
            ScrollTo(item, ScrollIntoViewAlignment.Leading);
        }
        UpdateFindCount();
    }

    private void UpdateFindCount() =>
        FindCount.Text = FindToggle.IsChecked != true || string.IsNullOrEmpty(FindBox.Text) ? ""
            : _matches.Count == 0 ? "No matches" : $"{_matchAt + 1} of {_matches.Count}";

    // MARK: - Raw log

    private async void Raw_Click(object sender, RoutedEventArgs e)
    {
        if (_log is not { Raw.Length: > 0 } log) return;
        var shown = RunLogReading.Tail(log.Raw, RunLogReading.RawViewLimit);
        var box = new TextBox
        {
            Text = shown,
            IsReadOnly = true,
            AcceptsReturn = true,
            TextWrapping = TextWrapping.NoWrap,
            FontFamily = new FontFamily("Cascadia Mono, Consolas"),
            FontSize = 12,
            MinWidth = 600,
            Height = 400,
        };
        ScrollViewer.SetHorizontalScrollBarVisibility(box, ScrollBarVisibility.Auto);
        ScrollViewer.SetVerticalScrollBarVisibility(box, ScrollBarVisibility.Auto);
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(box, "Raw log");
        var dialog = new ContentDialog
        {
            XamlRoot = XamlRoot,
            Title = $"Raw log: {NodeTitle.Text}",
            Content = box,
            PrimaryButtonText = "Copy",
            CloseButtonText = "Done",
            DefaultButton = ContentDialogButton.Close,
            Style = (Style)Application.Current.Resources["DefaultContentDialogStyle"],
        };
        dialog.Resources["ContentDialogMaxWidth"] = 960d;
        dialog.Resources["ContentDialogMaxHeight"] = 720d;
        // Copy keeps the whole log, not only the part shown, and leaves the dialog open.
        dialog.PrimaryButtonClick += (_, args) =>
        {
            args.Cancel = true;
            DevelopmentUi.Copy(log.Raw);
        };
        await dialog.ShowAsync();
    }

    // MARK: - Layout

    private void Root_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        _stacked = e.NewSize.Width < RunOutlineLayout.StackBelow;
        Grid.SetRow(OutlinePane, 0);
        Grid.SetColumn(OutlinePane, 0);
        Grid.SetRow(LogPane, _stacked ? 1 : 0);
        Grid.SetColumn(LogPane, _stacked ? 0 : 2);
        Grid.SetColumnSpan(OutlinePane, _stacked ? 3 : 1);
        Grid.SetColumnSpan(LogPane, _stacked ? 3 : 1);
        Grid.SetRowSpan(OutlinePane, _stacked ? 1 : 2);
        Grid.SetRowSpan(LogPane, _stacked ? 1 : 2);
        DividerHost.Visibility = DevelopmentUi.Show(!_stacked);
        OutlineRow.Height = _stacked ? new GridLength(Math.Min(220, Math.Max(120, e.NewSize.Height * 0.4))) : new GridLength(1, GridUnitType.Star);
        LogRow.Height = _stacked ? new GridLength(1, GridUnitType.Star) : GridLength.Auto;
        OutlineColumn.Width = _stacked ? new GridLength(0) : new GridLength(RunOutlineLayout.Clamp(_outlineWidth, e.NewSize.Width));
        LogPane.Padding = _stacked ? new Thickness(0, 8, 0, 0) : new Thickness(8, 0, 0, 0);
    }

    private void Divider_DragDelta(object sender, DragDeltaEventArgs e) => MoveDivider(e.HorizontalChange);

    private void Divider_DragCompleted(object sender, DragCompletedEventArgs e) => RunOutlineStore.Save(_outlineWidth);

    private void Divider_KeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key is not (VirtualKey.Left or VirtualKey.Right)) return;
        e.Handled = true;
        MoveDivider(e.Key == VirtualKey.Left ? -20 : 20);
        RunOutlineStore.Save(_outlineWidth);
    }

    private void MoveDivider(double by)
    {
        if (_stacked) return;
        _outlineWidth = RunOutlineLayout.Clamp(_outlineWidth + by, Root.ActualWidth);
        OutlineColumn.Width = new GridLength(_outlineWidth);
    }
}

/// <summary>The outline width, remembered between runs in a small file beside FleetMate's other layouts. A demo or QA capture shows the default and never reads or writes it.</summary>
internal static class RunOutlineStore
{
    private static string Path => System.IO.Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "FleetMate", "run-outline.json");

    private static bool Skip => App.Services?.DemoMode != false;

    public static double Load()
    {
        if (Skip) return RunOutlineLayout.DefaultWidth;
        try
        {
            return File.Exists(Path) ? RunOutlineLayout.Parse(File.ReadAllText(Path)).Width : RunOutlineLayout.DefaultWidth;
        }
        catch (Exception ex)
        {
            Log.Debug(ex, "Pipelines: could not restore the outline width");
            return RunOutlineLayout.DefaultWidth;
        }
    }

    public static void Save(double width)
    {
        if (Skip) return;
        try
        {
            Directory.CreateDirectory(System.IO.Path.GetDirectoryName(Path)!);
            File.WriteAllText(Path, new RunOutlineLayout { Width = width }.Serialize());
        }
        catch (Exception ex)
        {
            Log.Debug(ex, "Pipelines: could not save the outline width");
        }
    }
}
