using FleetMate.Core.Models.Projects;
using FleetMate.Core.Services.Projects;
using FleetMate.Core.Shared;
using FleetMate.WinUI.Pages.Development.Shared;
using FleetMate.WinUI.Shell;
using FleetMate.WinUI.Shell.Widgets;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Serilog;
using Windows.System;

namespace FleetMate.WinUI.Pages.Projects.Detail;

/// <summary>
/// The large view of an Azure DevOps work item or a GitHub issue, after the
/// Mac's work item lightbox: a panel up to 90% of the page over a scrim, with
/// Back, Forward and a trail of every item it has shown, then the item split
/// into reading (description, attachments, relations), discussion and fields
/// by <see cref="LightboxColumns"/> — one scrolling column when narrow, fields
/// beside the text at a laptop width, and three columns on a large display.
/// A related item chosen inside joins the trail. The scrim, Escape or Close
/// dismisses it; Open in Projects hands the item to the detail pane.
/// </summary>
public sealed partial class TaskLightbox : UserControl
{
    /// <summary>One item the lightbox has shown or is about to: the task, and what was read about it.</summary>
    private sealed class Entry
    {
        public UnifiedTask Task = new();
        public WorkItemDetail? Detail;
        public List<LightboxComment> Comments = new();
        public Dictionary<int, WorkItem> Linked = new();
        public GitHubIssueDetail? Issue;
        public IssueCommentThread? Thread;
        public bool Loaded, Loading;
        public string? Error, Notice;

        public bool HasDiscussion => Thread != null ? Thread.Comments.Count > 0 : Comments.Count > 0;
    }

    private sealed record LightboxComment(string Author, DateTime? When, string Text);

    private readonly ShellServices _services = App.Services;
    private readonly Dictionary<string, Entry> _entries = new();
    private LightboxHistory<string> _history = new("");
    private int _session;

    private readonly Button _back, _forward, _close, _openInProjects;
    private readonly StackPanel _crumbs = new() { Orientation = Orientation.Horizontal, Spacing = 4, VerticalAlignment = VerticalAlignment.Center };
    private readonly ScrollViewer _crumbScroll;
    private readonly TextBlock _idText = new() { Style = DetailUi.Style("BodyStrongTextBlockStyle"), Foreground = GraphTheme.Resource("AccentTextFillColorPrimaryBrush"), VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock _kindText = new() { Style = DetailUi.Style("CaptionTextBlockStyle"), FontWeight = Microsoft.UI.Text.FontWeights.SemiBold };
    private readonly TextBlock _containerText = new() { Style = DetailUi.Style("BodyTextBlockStyle"), Foreground = DetailUi.Secondary, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
    private readonly StackPanel _actions = new() { Orientation = Orientation.Horizontal, Spacing = 4 };
    private readonly ChipWrapPanel _summary = new() { Spacing = 14, LineSpacing = 6 };
    private readonly Grid _columnsHost = new();

    /// <summary>What the panels sit in now. Held here, since asking a panel for its Parent does not always name the container.</summary>
    private readonly List<StackPanel> _stacks = new();
    private readonly List<Border> _frames = new();
    private readonly StackPanel _reading = new() { Spacing = 8, MaxWidth = LightboxColumns.ReadingMax - 40, HorizontalAlignment = HorizontalAlignment.Left };
    private readonly StackPanel _discussion = new() { Spacing = 8 };
    private readonly StackPanel _side = new() { Spacing = 6 };
    private readonly Border _card;
    private readonly List<ScrollViewer> _scrollers = new();
    private LightboxArrangement? _arranged;
    private bool _arrangedDiscussion;
    private UIElement? _returnFocus;

    public TaskLightbox()
    {
        Visibility = Visibility.Collapsed;
        KeyDown += Lightbox_KeyDown;

        _back = DetailUi.IconButton("\uE72B", "Back", () => Go(() => _history.Back()));
        _forward = DetailUi.IconButton("\uE72A", "Forward", () => Go(() => _history.Forward()));
        ToolTipService.SetToolTip(_back, "Back (Alt+Left)");
        ToolTipService.SetToolTip(_forward, "Forward (Alt+Right)");
        AutomationProperties.SetAutomationId(_back, "ProjectsLightboxBack");
        AutomationProperties.SetAutomationId(_forward, "ProjectsLightboxForward");
        AddAccelerator(VirtualKey.Left, VirtualKeyModifiers.Menu, () => Go(() => _history.Back()));
        AddAccelerator(VirtualKey.Right, VirtualKeyModifiers.Menu, () => Go(() => _history.Forward()));
        AddAccelerator((VirtualKey)219, VirtualKeyModifiers.Control, () => Go(() => _history.Back()));
        AddAccelerator((VirtualKey)221, VirtualKeyModifiers.Control, () => Go(() => _history.Forward()));

        _close = DetailUi.IconButton("\uE711", "Close", Close);
        ToolTipService.SetToolTip(_close, "Close (Escape)");
        AutomationProperties.SetAutomationId(_close, "ProjectsLightboxClose");

        _openInProjects = new Button { Content = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Children = { new FontIcon { Glyph = "\uE762", FontSize = 14 }, new TextBlock { Text = "Open in Projects" } } } };
        AutomationProperties.SetAutomationId(_openInProjects, "ProjectsLightboxOpenInProjects");
        AutomationProperties.SetName(_openInProjects, "Open in Projects");
        ToolTipService.SetToolTip(_openInProjects, "Close the lightbox and show this item in the detail pane");
        _openInProjects.Click += (_, _) => { var task = Current.Task; Close(); OpenInProjectsRequested?.Invoke(this, task); };

        _crumbScroll = new ScrollViewer
        {
            Content = _crumbs,
            HorizontalScrollMode = ScrollMode.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Hidden,
            VerticalScrollMode = ScrollMode.Disabled,
            VerticalScrollBarVisibility = ScrollBarVisibility.Disabled,
            VerticalAlignment = VerticalAlignment.Center,
        };
        AutomationProperties.SetName(_crumbScroll, "Breadcrumbs");
        AutomationProperties.SetAutomationId(_crumbScroll, "ProjectsLightboxTrail");

        var chrome = new Grid
        {
            Padding = new Thickness(12, 8, 12, 8),
            ColumnSpacing = 8,
            ColumnDefinitions =
            {
                new() { Width = GridLength.Auto }, new() { Width = GridLength.Auto },
                new() { Width = new GridLength(1, GridUnitType.Star) },
                new() { Width = GridLength.Auto }, new() { Width = GridLength.Auto },
            },
            Children = { _back, _forward, _crumbScroll, _openInProjects, _close },
        };
        Grid.SetColumn(_forward, 1);
        Grid.SetColumn(_crumbScroll, 2);
        Grid.SetColumn(_openInProjects, 3);
        Grid.SetColumn(_close, 4);

        var provider = new Border
        {
            Child = _kindText,
            Padding = new Thickness(7, 1, 7, 1),
            VerticalAlignment = VerticalAlignment.Center,
            Background = GraphTheme.Resource("SubtleFillColorSecondaryBrush"),
            CornerRadius = (CornerRadius)Application.Current.Resources["ControlCornerRadius"],
        };
        var identity = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, VerticalAlignment = VerticalAlignment.Center, Children = { _idText, provider, _containerText } };
        var header = new Grid
        {
            Padding = new Thickness(16, 10, 16, 10),
            ColumnSpacing = 8,
            ColumnDefinitions = { new() { Width = new GridLength(1, GridUnitType.Star) }, new() { Width = GridLength.Auto } },
            Children = { identity, _actions },
        };
        Grid.SetColumn(_actions, 1);

        _summary.Margin = new Thickness(16, 0, 16, 10);
        _discussion.Margin = new Thickness(0);
        _columnsHost.SizeChanged += (_, _) => Arrange();

        var ruleTop = Rule();
        var ruleBottom = Rule();
        var layout = new Grid
        {
            RowDefinitions =
            {
                new() { Height = GridLength.Auto }, new() { Height = GridLength.Auto }, new() { Height = GridLength.Auto },
                new() { Height = GridLength.Auto }, new() { Height = GridLength.Auto }, new() { Height = new GridLength(1, GridUnitType.Star) },
            },
            Children = { chrome, ruleTop, header, _summary, ruleBottom, _columnsHost },
        };
        Grid.SetRow(ruleTop, 1);
        Grid.SetRow(header, 2);
        Grid.SetRow(_summary, 3);
        Grid.SetRow(ruleBottom, 4);
        Grid.SetRow(_columnsHost, 5);

        _card = new Border
        {
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Background = GraphTheme.Resource("SolidBackgroundFillColorBaseBrush"),
            BorderBrush = GraphTheme.Resource("SurfaceStrokeColorDefaultBrush"),
            BorderThickness = new Thickness(1),
            CornerRadius = (CornerRadius)Application.Current.Resources["OverlayCornerRadius"],
            Child = layout,
        };
        AutomationProperties.SetAutomationId(_card, "ProjectsLightbox");
        _card.Tapped += (_, e) => e.Handled = true;

        var scrim = new Grid { Background = GraphTheme.Resource("SmokeFillColorDefaultBrush"), Children = { _card } };
        scrim.Tapped += (_, _) => Close();
        Content = scrim;
        SizeChanged += (_, _) => FitCard();
    }

    public bool IsOpen => Visibility == Visibility.Visible;

    /// <summary>The task to show in the detail pane, from the header's Open in Projects.</summary>
    public event EventHandler<UnifiedTask>? OpenInProjectsRequested;

    private bool Demo => _services.DemoMode;

    private Entry Current => _entries[_history.Current];

    private void AddAccelerator(VirtualKey key, VirtualKeyModifiers modifiers, Action action)
    {
        var accelerator = new KeyboardAccelerator { Key = key, Modifiers = modifiers };
        accelerator.Invoked += (_, e) => { e.Handled = true; action(); };
        KeyboardAccelerators.Add(accelerator);
    }

    private static string? MetaOf(UnifiedTask task, string key) => task.Metadata.TryGetValue(key, out var v) && v.Length > 0 ? v : null;

    private static string StateOf(UnifiedTask task) => task.Metadata.TryGetValue("state", out var s) && s.Length > 0 ? s : task.State.ToString();

    private static Border Rule() => new() { Height = 1, Background = GraphTheme.Resource("DividerStrokeColorDefaultBrush") };

    // MARK: - Opening and moving

    /// <summary>Open on <paramref name="task"/>; a stub with only an id is enough, the rest loads here. The trail starts over.</summary>
    public async Task ShowAsync(UnifiedTask task, UIElement? returnFocus = null)
    {
        _session++;
        _returnFocus = returnFocus;
        _entries.Clear();
        _entries[task.CompositeKey] = new Entry { Task = task };
        _history = new LightboxHistory<string>(task.CompositeKey);
        Visibility = Visibility.Visible;
        _close.Focus(FocusState.Programmatic);
        await ShowCurrentAsync();
    }

    public void Close()
    {
        if (!IsOpen) return;
        _session++;
        Visibility = Visibility.Collapsed;
        _returnFocus?.Focus(FocusState.Programmatic);
    }

    /// <summary>Back, Forward or a crumb: move the trail, then show where it is.</summary>
    private void Go(Action move)
    {
        if (!IsOpen) return;
        move();
        _ = ShowCurrentAsync();
    }

    /// <summary>A related item chosen inside: it joins the trail and shows.</summary>
    private async Task OpenInsideAsync(UnifiedTask task)
    {
        if (!_entries.ContainsKey(task.CompositeKey)) _entries[task.CompositeKey] = new Entry { Task = task };
        _history.Push(task.CompositeKey);
        await ShowCurrentAsync();
    }

    private async Task ShowCurrentAsync()
    {
        var entry = Current;
        Render(resetScroll: true);
        if (entry.Loaded || entry.Loading) return;
        entry.Loading = true;
        var session = _session;
        try
        {
            if (entry.Task.Provider == "github") await LoadIssueAsync(entry, session);
            else await LoadWorkItemAsync(entry, session);
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "[projects] Lightbox load failed for {Provider} {Id}", entry.Task.Provider, entry.Task.Id);
            entry.Error = "Could not read all of this item.";
        }
        finally
        {
            entry.Loading = false;
            entry.Loaded = true;
        }
        RedrawIfCurrent(entry, session);
    }

    private void RedrawIfCurrent(Entry entry, int session)
    {
        if (session == _session && IsOpen && ReferenceEquals(Current, entry)) Render();
    }

    private void Lightbox_KeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key != VirtualKey.Escape) return;
        e.Handled = true;
        Close();
    }

    // MARK: - Loading

    private async Task LoadWorkItemAsync(Entry entry, int session)
    {
        if (entry.Task.Provider != "azdevops" || !int.TryParse(entry.Task.Id, out var id)) return;
        if (Demo)
        {
            var now = DateTime.UtcNow;
            entry.Detail = TaskDetailDemoData.WorkItem(id, now);
            entry.Task.DueDate ??= entry.Detail.DueDate;
            entry.Linked = ProjectsDemoData.WorkItems(now).ToDictionary(w => w.Id);
            entry.Comments = TaskDetailDemoData.Discussion(now).Select(c => new LightboxComment(c.Author ?? "Unknown", c.Created, c.Text)).ToList();
            return;
        }
        if (_services.DevOpsService is not { } devOps) return;

        var item = await devOps.GetWorkItemAsync(id);
        if (item != null)
        {
            var fresh = item.AsUnifiedTask();
            fresh.ExternalUrl ??= entry.Task.ExternalUrl;
            entry.Task = fresh;
        }
        entry.Detail = await devOps.GetWorkItemDetailAsync(id);
        if (entry.Detail != null) entry.Task.DueDate ??= entry.Detail.DueDate;
        RedrawIfCurrent(entry, session);

        var linkedIds = entry.Detail?.Relations
            .Where(r => r.Kind is not (WorkItemRelationKind.Artifact or WorkItemRelationKind.Attachment))
            .Select(r => r.LinkedWorkItemId).OfType<int>().Distinct().ToList() ?? new List<int>();
        var linked = linkedIds.Count > 0 ? devOps.GetWorkItemsByIdsAsync(linkedIds) : Task.FromResult(new List<WorkItem>());
        var comments = await devOps.GetWorkItemCommentsAsync(id);
        entry.Comments = comments.Select(c => new LightboxComment(c.CreatedBy?.DisplayName ?? "Unknown", c.CreatedDate, c.Text ?? "")).ToList();
        try { entry.Linked = (await linked).ToDictionary(w => w.Id); }
        catch (Exception ex) { Log.Debug(ex, "[projects] Related items of work item {Id} unavailable", id); }
    }

    private async Task LoadIssueAsync(Entry entry, int session)
    {
        if (TaskMenuPlan.IssueOf(entry.Task) is not { } issue) return;
        GitHubIssueDetail detail;
        List<GitHubComment> comments;
        if (Demo)
        {
            var now = DateTime.UtcNow;
            detail = TaskDetailDemoData.Issue(issue.Owner, issue.Repo, issue.Number, now);
            comments = TaskDetailDemoData.IssueComments(now);
        }
        else
        {
            using var service = new GitHubProjectsService(_services.Config.GitHubProviderOrDefault());
            var d = service.GetIssueDetailAsync(issue.Owner, issue.Repo, issue.Number);
            var c = service.ListIssueCommentsWithReactionsAsync(issue.Owner, issue.Repo, issue.Number);
            (detail, comments) = (await d, await c);
        }
        entry.Issue = detail;
        var thread = new IssueCommentThread(issue.Owner, issue.Repo, issue.Number, detail.HtmlUrl,
            (attachment, ct) => DownloadIssueAttachment(issue, attachment, ct), () => XamlRoot) { Comments = comments };
        thread.Changed += () => RedrawIfCurrent(entry, session);
        thread.Failed += message => { entry.Notice = message; RedrawIfCurrent(entry, session); };
        await thread.LoadViewerAsync();
        entry.Thread = thread;
    }

    private Task<StagedRecordAttachment> DownloadIssueAttachment((string Owner, string Repo, int Number) issue, RecordAttachment attachment, CancellationToken ct) =>
        Demo
            ? throw new InvalidOperationException("Demo data has no attachment files.")
            : IssueAttachments.DownloadAsync(_services.Config.GitHubProviderOrDefault(), issue.Owner, issue.Repo, issue.Number, attachment, ct);

    private bool IsAttachmentUrl(Uri uri) =>
        Demo ? uri.Host.EndsWith(".example.com", StringComparison.OrdinalIgnoreCase) : _services.DevOpsService?.IsAttachmentUrl(uri) ?? false;

    private Task<StagedRecordAttachment> DownloadAttachment(RecordAttachment attachment, CancellationToken ct) =>
        Demo || _services.DevOpsService == null
            ? throw new InvalidOperationException("Demo data has no attachment files.")
            : _services.DevOpsService.DownloadRecordAttachmentAsync(attachment, ct);

    // MARK: - Rendering

    private void Render(bool resetScroll = false)
    {
        var entry = Current;
        var task = entry.Task;
        var github = task.Provider == "github";

        AutomationProperties.SetName(this, $"Lightbox, {(github ? "issue" : "work item")} #{task.Id} {task.Title}".TrimEnd());
        AutomationProperties.SetName(_card, $"{(github ? "Issue" : "Work item")} #{task.Id}");
        _idText.Text = github && TaskMenuPlan.IssueOf(task) is { } issueRef ? $"#{issueRef.Number}" : $"#{task.Id}";
        _kindText.Text = github ? "GITHUB" : (entry.Detail?.Type is { Length: > 0 } type ? type.ToUpperInvariant() : "DEVOPS");
        _containerText.Text = github ? (TaskMenuPlan.IssueOf(task) is { } r ? $"{r.Owner}/{r.Repo}" : "") : (entry.Detail?.Project ?? MetaOf(task, "project") ?? "");

        RenderChrome();
        RenderActions(task);
        RenderSummary(entry);
        _reading.Children.Clear();
        _discussion.Children.Clear();
        _side.Children.Clear();
        if (github) RenderIssue(entry); else RenderWorkItem(entry);

        FitCard();
        Arrange(force: true);
        if (resetScroll) foreach (var scroller in _scrollers) scroller.ChangeView(0, 0, null, disableAnimation: true);
    }

    private void RenderChrome()
    {
        _back.IsEnabled = _history.CanGoBack;
        _forward.IsEnabled = _history.CanGoForward;
        _crumbs.Children.Clear();
        FrameworkElement? current = null;
        for (var i = 0; i < _history.Entries.Count; i++)
        {
            if (i > 0) _crumbs.Children.Add(new FontIcon { Glyph = "\uE76C", FontSize = 10, Foreground = GraphTheme.Resource("TextFillColorTertiaryBrush") });
            var crumb = Crumb(i);
            _crumbs.Children.Add(crumb);
            if (i == _history.Index) current = crumb;
        }
        current?.StartBringIntoView(new BringIntoViewOptions { AnimationDesired = false });
    }

    /// <summary>One item of the trail: the current one is bold, those ahead (which Forward returns to) are dimmed.</summary>
    private Button Crumb(int position)
    {
        var task = _entries[_history.Entries[position]].Task;
        var title = string.IsNullOrWhiteSpace(task.Title) ? $"#{task.Id}" : $"#{task.Id} {task.Title}";
        var isCurrent = position == _history.Index;
        var text = new TextBlock
        {
            Text = title,
            MaxWidth = 240,
            TextTrimming = TextTrimming.CharacterEllipsis,
            Style = DetailUi.Style("BodyTextBlockStyle"),
            FontWeight = isCurrent ? Microsoft.UI.Text.FontWeights.SemiBold : Microsoft.UI.Text.FontWeights.Normal,
            Foreground = GraphTheme.Resource(isCurrent ? "TextFillColorPrimaryBrush" : position > _history.Index ? "TextFillColorTertiaryBrush" : "TextFillColorSecondaryBrush"),
        };
        var button = new Button { Content = text, Padding = new Thickness(6, 2, 6, 2), Style = DetailUi.Style("SubtleButtonStyle") };
        AutomationProperties.SetName(button, title + (isCurrent ? ", current" : position > _history.Index ? ", ahead" : ""));
        AutomationProperties.SetAutomationId(button, $"ProjectsLightboxCrumb{position}");
        ToolTipService.SetToolTip(button, title);
        button.Click += (_, _) =>
        {
            if (isCurrent) return;
            Go(() => _history.GoTo(position));
            _close.Focus(FocusState.Programmatic);
        };
        return button;
    }

    private void RenderActions(UnifiedTask task)
    {
        _actions.Children.Clear();
        var agent = DetailUi.IconButton("\uE756", "Send to Agent", () => { });
        AutomationProperties.SetAutomationId(agent, "ProjectsLightboxAgent");
        AgentHandOff.AttachButton(agent, () => AgentContexts.WorkItem(Current.Task), requiresTerminal: true);
        _actions.Children.Add(agent);
        _actions.Children.Add(DetailUi.IconButton("\uE8C8", "Copy title and link", () => DetailUi.CopyTitleAndLink(task.Title, task.ExternalUrl)));
        _actions.Children.Add(DetailUi.IconButton("\uE774", "Open in Web Browser", () => DetailUi.OpenUrl(task.ExternalUrl)));
    }

    /// <summary>State, people, priority, area, plan, due date, tags and when it changed on a line, so the lightbox says where the item is at before any scrolling.</summary>
    private void RenderSummary(Entry entry)
    {
        _summary.Children.Clear();
        var task = entry.Task;
        void Add(string text, Brush? tone = null, string? tip = null)
        {
            var block = new TextBlock { Text = text, Style = DetailUi.Style("BodyTextBlockStyle"), Foreground = tone ?? DetailUi.Secondary, TextWrapping = TextWrapping.NoWrap };
            if (tip != null) ToolTipService.SetToolTip(block, tip);
            _summary.Children.Add(block);
        }

        var github = task.Provider == "github";
        var state = github ? (entry.Issue?.State is "closed" ? "Closed" : task.State == TaskState.Closed ? "Closed" : "Open") : StateOf(task);
        _summary.Children.Add(DetailUi.StateBadge(state, GraphTheme.Tone(TaskBoard.StateTone(state))));
        var people = github ? (entry.Issue?.Assignees.Select(a => a.Login).ToList() ?? task.Assignees) : task.Assignees;
        Add(people.Count == 0 ? "Unassigned" : string.Join(", ", people));
        if (task.Priority is > 0) Add($"Priority {task.Priority}");
        if (!github && MetaOf(task, "areaPath") is { Length: > 0 } area) Add(area.Split('\\').Last(), tip: area);
        if (!github && MetaOf(task, "iterationPath") is { Length: > 0 } iteration) Add(iteration.Split('\\').Last(), tip: iteration);
        if (github && entry.Issue?.Milestone is { } milestone) Add(milestone.Title);
        if (task.DueDate != null)
            Add($"Due {TaskDue.Label(task)}", TaskDue.IsOverdue(task, DateTime.Today) ? GraphTheme.Resource("SystemFillColorCautionBrush") : null, TaskDue.Description(task, DateTime.Today));
        var tags = github ? (entry.Issue?.Labels.Select(l => l.Name).ToList() ?? task.Labels) : task.Labels;
        if (tags.Count > 0) _summary.Children.Add(DetailUi.Tags(tags));
        if (task.UpdatedAt > DateTime.MinValue) Add($"Updated {TaskDetailText.Relative(task.UpdatedAt, DateTime.UtcNow)}", tip: task.UpdatedAt.ToLocalTime().ToString("f"));
    }

    private void RenderWorkItem(Entry entry)
    {
        var task = entry.Task;
        var title = new TextBlock { Text = task.Title, Style = DetailUi.Style("SubtitleTextBlockStyle"), TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true };
        AutomationProperties.SetHeadingLevel(title, Microsoft.UI.Xaml.Automation.Peers.AutomationHeadingLevel.Level2);
        _reading.Children.Add(title);
        AddNotices(entry);

        _reading.Children.Add(DetailUi.Section("Description"));
        if (!string.IsNullOrWhiteSpace(task.Description))
        {
            var viewer = new MarkdownView();
            viewer.Show(TaskDetailText.HtmlToText(task.Description), 14);
            _reading.Children.Add(viewer);
        }
        else if (entry.Detail is { Description: { Length: > 0 } description })
        {
            var viewer = new MarkdownView();
            viewer.Show(TaskDetailText.HtmlToText(description), 14);
            _reading.Children.Add(viewer);
        }
        else _reading.Children.Add(DetailUi.Muted("No description."));

        if (entry.Detail != null)
        {
            RecordAttachmentSections.Add(_reading, WorkItemDetailRules.Attachments(entry.Detail, IsAttachmentUrl), DownloadAttachment);
            AddRelations(entry);
        }

        _discussion.Children.Add(DetailUi.Section($"Discussion ({entry.Comments.Count})"));
        if (entry.Comments.Count == 0 && entry.Loaded) _discussion.Children.Add(DetailUi.Muted("No comments."));
        foreach (var comment in entry.Comments)
        {
            var when = DetailUi.Muted(comment.When?.ToLocalTime().ToString("MMM d, yyyy h:mm tt") ?? "");
            when.VerticalAlignment = VerticalAlignment.Center;
            var author = new TextBlock { Text = comment.Author, Style = DetailUi.Style("BodyStrongTextBlockStyle"), TextTrimming = TextTrimming.CharacterEllipsis };
            var head = new Grid
            {
                ColumnSpacing = 8,
                ColumnDefinitions = { new() { Width = new GridLength(1, GridUnitType.Star) }, new() { Width = GridLength.Auto } },
                Children = { author, when },
            };
            Grid.SetColumn(when, 1);
            var stack = new StackPanel { Spacing = 6, Children = { head, DetailUi.Body(TaskDetailText.HtmlToText(comment.Text)) } };
            RecordAttachmentSections.Add(stack, RecordAttachments.Discover(comment.Text, IsAttachmentUrl), DownloadAttachment, heading: false);
            var card = DetailUi.Card(stack);
            AutomationProperties.SetName(card, $"Comment by {comment.Author}");
            _discussion.Children.Add(card);
        }

        _side.Children.Add(DetailUi.Section("Details"));
        void Meta(string label, string value) => _side.Children.Add(DetailUi.Field(label, value, labelWidth: 96));
        string Value(string key) => MetaOf(task, key) ?? "–";
        var state = StateOf(task);
        _side.Children.Add(DetailUi.StateBadge(state, GraphTheme.Tone(TaskBoard.StateTone(state))));
        Meta("Type", Value("workItemType"));
        Meta("Priority", WorkItemDetailRules.PriorityLabel(task.Priority));
        Meta("Assigned To", task.Assignees.Count > 0 ? string.Join(", ", task.Assignees) : "(unassigned)");
        Meta("Area", Value("areaPath"));
        Meta("Iteration", Value("iterationPath"));
        if (task.DueDate != null)
            _side.Children.Add(DetailUi.Field("Due", TaskDue.Label(task), TaskDue.IsOverdue(task, DateTime.Today) ? GraphTheme.Resource("SystemFillColorCautionBrush") : null, 96));
        if (task.Labels.Count > 0) Meta("Tags", string.Join(", ", task.Labels));
        if (task.CreatedAt > DateTime.MinValue) Meta("Created", task.CreatedAt.ToLocalTime().ToString("yyyy-MM-dd HH:mm"));
        if (task.UpdatedAt > DateTime.MinValue) Meta("Modified", task.UpdatedAt.ToLocalTime().ToString("yyyy-MM-dd HH:mm"));
    }

    /// <summary>The item's parent, children and related items. One chosen joins the trail.</summary>
    private void AddRelations(Entry entry)
    {
        var relations = entry.Detail!.Relations
            .Where(r => r.LinkedWorkItemId != null && r.Kind is not (WorkItemRelationKind.Artifact or WorkItemRelationKind.Attachment)).ToList();
        if (relations.Count == 0) return;
        _reading.Children.Add(DetailUi.Section($"Relations ({relations.Count})"));
        var order = new[]
        {
            WorkItemRelationKind.Parent, WorkItemRelationKind.Child, WorkItemRelationKind.Related,
            WorkItemRelationKind.Predecessor, WorkItemRelationKind.Successor, WorkItemRelationKind.Other,
        };
        foreach (var kind in order)
        {
            var group = relations.Where(r => r.Kind == kind).ToList();
            if (group.Count == 0) continue;
            var heading = DetailUi.Muted((kind == WorkItemRelationKind.Other ? "Other Links" : kind.ToString()).ToUpperInvariant());
            heading.Margin = new Thickness(0, 4, 0, 0);
            _reading.Children.Add(heading);
            foreach (var relation in group)
            {
                var id = relation.LinkedWorkItemId!.Value;
                var info = entry.Linked.TryGetValue(id, out var w) ? $"{w.Title} · {w.State}" : "";
                var link = DetailUi.Link($"#{id} {info}".Trim(), () => _ = OpenRelatedAsync(id), $"Open #{id} {info}".Trim());
                AutomationProperties.SetAutomationId(link, $"ProjectsLightboxRelation{id}");
                _reading.Children.Add(link);
            }
        }
    }

    /// <summary>Read a related work item and show it, adding it to the trail.</summary>
    private async Task OpenRelatedAsync(int id)
    {
        var entry = Current;
        var session = _session;
        try
        {
            UnifiedTask? task = null;
            if (Demo) task = ProjectsDemoData.Tasks(DateTime.UtcNow).FirstOrDefault(t => t.Provider == "azdevops" && t.Id == id.ToString());
            else if (_services.DevOpsService is { } devOps && await devOps.GetWorkItemAsync(id) is { } item) task = item.AsUnifiedTask();
            if (session != _session) return;
            if (task == null)
            {
                entry.Notice = $"Could not open #{id}.";
                RedrawIfCurrent(entry, session);
                return;
            }
            await OpenInsideAsync(task);
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "[projects] Could not open related work item {Id}", id);
            entry.Notice = $"Could not open #{id}.";
            RedrawIfCurrent(entry, session);
        }
    }

    /// <summary>Test and capture hook: open the first related item of the current work item inside the lightbox.</summary>
    internal async Task OpenFirstRelatedAsync()
    {
        while (IsOpen && !Current.Loaded) await Task.Delay(50);
        if (Current.Detail?.Relations.Select(r => r.LinkedWorkItemId).OfType<int>().FirstOrDefault() is int id and > 0) await OpenRelatedAsync(id);
    }

    private void AddNotices(Entry entry)
    {
        if (entry.Error != null) _reading.Children.Add(DetailUi.Alert(entry.Error));
        if (entry.Notice != null) _reading.Children.Add(DetailUi.Alert(entry.Notice));
    }

    private void RenderIssue(Entry entry)
    {
        var task = entry.Task;
        var issue = entry.Issue;
        var title = new TextBlock { Text = issue?.Title ?? task.Title, Style = DetailUi.Style("SubtitleTextBlockStyle"), TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true };
        AutomationProperties.SetHeadingLevel(title, Microsoft.UI.Xaml.Automation.Peers.AutomationHeadingLevel.Level2);
        _reading.Children.Add(title);
        AddNotices(entry);

        _reading.Children.Add(DetailUi.Section("Description"));
        var body = issue != null ? issue.Body : task.Description;
        if (string.IsNullOrWhiteSpace(body)) _reading.Children.Add(DetailUi.Muted("No description provided."));
        else
        {
            var viewer = new MarkdownView();
            viewer.Show(body, 14);
            _reading.Children.Add(viewer);
        }
        if (TaskMenuPlan.IssueOf(task) is { } reference && !Demo)
            RecordAttachmentSections.Add(_reading, RecordAttachments.GitHub(body, issue?.BodyHtml, issue?.HtmlUrl ?? task.ExternalUrl ?? ""),
                (attachment, ct) => DownloadIssueAttachment(reference, attachment, ct));
        if (issue?.PullRequest?.HtmlUrl is { Length: > 0 } prUrl)
            _reading.Children.Add(DetailUi.Link($"Pull request #{prUrl.Split('/').Last()}{(issue.PullRequest.MergedAt != null ? " (merged)" : "")}", () => DetailUi.OpenUrl(prUrl)));

        var comments = entry.Thread?.Comments.Count ?? 0;
        _discussion.Children.Add(DetailUi.Section($"Discussion ({comments})"));
        if (comments == 0 && entry.Loaded) _discussion.Children.Add(DetailUi.Muted("No comments."));
        if (entry.Thread != null) foreach (var card in entry.Thread.Cards()) _discussion.Children.Add(card);

        _side.Children.Add(DetailUi.Section("Details"));
        void Meta(string label, string value) => _side.Children.Add(DetailUi.Field(label, value, labelWidth: 96));
        var open = (issue?.State ?? (task.State == TaskState.Closed ? "closed" : "open")) == "open";
        _side.Children.Add(DetailUi.StateBadge(open ? "Open" : "Closed", GraphTheme.Tone(TaskBoard.StateTone(open ? "Open" : "Closed"))));
        if (issue?.Locked == true || TaskMenuPlan.IsLocked(task)) Meta("Conversation", "Locked");
        Meta("Assignees", issue?.Assignees.Count > 0 ? string.Join(", ", issue.Assignees.Select(a => a.Login)) : task.Assignees.Count > 0 ? string.Join(", ", task.Assignees) : "No assignees");
        Meta("Labels", issue?.Labels.Count > 0 ? string.Join(", ", issue.Labels.Select(l => l.Name)) : task.Labels.Count > 0 ? string.Join(", ", task.Labels) : "No labels");
        Meta("Milestone", issue?.Milestone is { } milestone ? milestone.Title + (milestone.DueOn is { } due ? $" · due {due.ToLocalTime():yyyy-MM-dd}" : "") : "No milestone");
        if (issue?.User is { } user) Meta("Opened by", user.Login);
        var created = issue?.CreatedAt ?? task.CreatedAt;
        var updated = issue?.UpdatedAt ?? task.UpdatedAt;
        if (created > DateTime.MinValue) Meta("Created", created.ToLocalTime().ToString("yyyy-MM-dd HH:mm"));
        if (updated > DateTime.MinValue) Meta("Updated", updated.ToLocalTime().ToString("yyyy-MM-dd HH:mm"));
        if (issue?.ClosedAt is { } closed) Meta("Closed", closed.ToLocalTime().ToString("yyyy-MM-dd HH:mm"));
    }

    // MARK: - Layout

    /// <summary>As wide as the item's columns are worth, up to 90% of the page, so a large display leaves the view behind showing rather than gutters inside the panel.</summary>
    private void FitCard()
    {
        if (ActualWidth <= 0 || ActualHeight <= 0 || _entries.Count == 0 || !_entries.ContainsKey(_history.Current)) return;
        _card.Width = Math.Min(ActualWidth * 0.9, LightboxColumns.NaturalWidth(Current.HasDiscussion));
        _card.Height = ActualHeight * 0.9;
    }

    /// <summary>
    /// Lay the reading, discussion and fields panels out by the plan for the
    /// width there is. The containers are rebuilt only when the arrangement
    /// changes; otherwise the columns just take their new widths.
    /// </summary>
    private void Arrange(bool force = false)
    {
        var width = _columnsHost.ActualWidth;
        if (width <= 0 || _entries.Count == 0 || !_entries.ContainsKey(_history.Current)) return;
        var hasDiscussion = Current.HasDiscussion;
        var plan = LightboxColumns.Plan(width, hasDiscussion);
        if (!force && plan.Arrangement == _arranged && hasDiscussion == _arrangedDiscussion && _columnsHost.ColumnDefinitions.Count > 0)
        {
            ApplyWidths(plan);
            return;
        }
        if (plan.Arrangement == _arranged && hasDiscussion == _arrangedDiscussion && _columnsHost.ColumnDefinitions.Count > 0)
        {
            // Same shape, new content: the panels were refilled in place and keep their scroll position.
            ApplyWidths(plan);
            return;
        }

        _arranged = plan.Arrangement;
        _arrangedDiscussion = hasDiscussion;
        ReleasePanels();
        _columnsHost.Children.Clear();
        _columnsHost.ColumnDefinitions.Clear();
        _scrollers.Clear();

        switch (plan.Arrangement)
        {
            case LightboxArrangement.Stacked:
            {
                var stack = new StackPanel { Spacing = 12, Children = { _reading, Rule(), _discussion, Rule(), _side } };
                _stacks.Add(stack);
                _columnsHost.Children.Add(Scroll(stack, new Thickness(16), "Item"));
                break;
            }
            case LightboxArrangement.ReadingAndSide:
            {
                var left = new StackPanel { Spacing = 12, MaxWidth = LightboxColumns.ReadingMax - 40, HorizontalAlignment = HorizontalAlignment.Left, Children = { _reading, Rule(), _discussion } };
                _stacks.Add(left);
                AddColumn(Scroll(left, new Thickness(20, 16, 20, 16), "Description and discussion"), plan.ReadingWidth);
                AddColumn(VRule(), LightboxColumns.Divider);
                AddColumn(Scroll(_side, new Thickness(16), "Details"), plan.SideWidth);
                break;
            }
            default:
                AddColumn(Scroll(_reading, new Thickness(20, 16, 20, 16), "Description"), plan.ReadingWidth);
                AddColumn(VRule(), LightboxColumns.Divider);
                AddColumn(Scroll(_discussion, new Thickness(20, 16, 20, 16), "Discussion"), plan.DiscussionWidth);
                AddColumn(VRule(), LightboxColumns.Divider);
                AddColumn(Scroll(_side, new Thickness(16), "Details"), plan.SideWidth);
                break;
        }
    }

    private void ApplyWidths(LightboxColumns plan)
    {
        var widths = plan.Arrangement switch
        {
            LightboxArrangement.Stacked => Array.Empty<double>(),
            LightboxArrangement.ReadingAndSide => new[] { plan.ReadingWidth, LightboxColumns.Divider, plan.SideWidth },
            _ => new[] { plan.ReadingWidth, LightboxColumns.Divider, plan.DiscussionWidth, LightboxColumns.Divider, plan.SideWidth },
        };
        for (var i = 0; i < widths.Length && i < _columnsHost.ColumnDefinitions.Count; i++)
            _columnsHost.ColumnDefinitions[i].Width = new GridLength(widths[i]);
    }

    private void AddColumn(FrameworkElement element, double width)
    {
        _columnsHost.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(width) });
        Grid.SetColumn(element, _columnsHost.ColumnDefinitions.Count - 1);
        _columnsHost.Children.Add(element);
    }

    private ScrollViewer Scroll(UIElement content, Thickness padding, string name)
    {
        var frame = new Border { Padding = padding, Child = content };
        _frames.Add(frame);
        var scroller = new ScrollViewer
        {
            Content = frame,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            HorizontalScrollMode = ScrollMode.Disabled,
        };
        AutomationProperties.SetName(scroller, name);
        _scrollers.Add(scroller);
        return scroller;
    }

    private static Border VRule() => new() { Width = 1, Background = GraphTheme.Resource("DividerStrokeColorDefaultBrush") };

    /// <summary>Empty the previous arrangement's containers, so the panels can go into new ones.</summary>
    private void ReleasePanels()
    {
        foreach (var stack in _stacks) stack.Children.Clear();
        foreach (var frame in _frames) frame.Child = null;
        _stacks.Clear();
        _frames.Clear();
    }
}
