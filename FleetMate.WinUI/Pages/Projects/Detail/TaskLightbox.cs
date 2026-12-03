using FleetMate.Core.Models.Projects;
using FleetMate.Core.Services.Projects;
using FleetMate.WinUI.Pages.Development.Shared;
using FleetMate.WinUI.Shell;
using FleetMate.WinUI.Shell.Widgets;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Serilog;

namespace FleetMate.WinUI.Pages.Projects.Detail;

/// <summary>
/// In-place viewer for an Azure DevOps work item or a GitHub issue, after the
/// macOS TaskLightboxView and FleetMate.GUI's TaskLightboxWindow: description,
/// attachments and the discussion on the left, the fields in a fixed column on
/// the right, over a scrim like the other lightboxes. The scrim, Escape or
/// Close dismisses it; Open in Projects hands the item to the detail pane.
/// Narrow, the fields stack under the text.
/// </summary>
public sealed partial class TaskLightbox : UserControl
{
    private const double StackBelow = 760;

    private readonly ShellServices _services = App.Services;
    private readonly TextBlock _idText = new() { Style = DetailUi.Style("BodyStrongTextBlockStyle"), Foreground = GraphTheme.Resource("AccentTextFillColorPrimaryBrush") };
    private readonly TextBlock _providerText = new() { Style = DetailUi.Style("CaptionTextBlockStyle"), FontWeight = Microsoft.UI.Text.FontWeights.SemiBold };
    private readonly TextBlock _titleText = new() { Style = DetailUi.Style("SubtitleTextBlockStyle"), TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true };
    private readonly StackPanel _bodyPanel = new() { Spacing = 8, Padding = new Thickness(0, 0, 12, 0) };
    private readonly StackPanel _metaPanel = new() { Spacing = 6, Padding = new Thickness(14) };
    private readonly Button _close;
    private readonly ColumnDefinition _metaColumn = new() { Width = new GridLength(360) };
    private readonly RowDefinition _metaRow = new() { Height = new GridLength(0) };
    private readonly Border _metaCard;
    private UnifiedTask _task = new();
    private WorkItemDetail? _attachmentDetail;
    private UIElement? _returnFocus;
    private int _generation;

    public TaskLightbox()
    {
        Visibility = Visibility.Collapsed;
        KeyDown += Lightbox_KeyDown;

        _close = DetailUi.IconButton("", "Close", Close);
        ToolTipService.SetToolTip(_close, "Close (Escape)");
        AutomationProperties.SetAutomationId(_close, "ProjectsLightboxClose");

        var openInProjects = new Button { Content = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Children = { new FontIcon { Glyph = "", FontSize = 14 }, new TextBlock { Text = "Open in Projects" } } } };
        AutomationProperties.SetAutomationId(openInProjects, "ProjectsLightboxOpenInProjects");
        AutomationProperties.SetName(openInProjects, "Open in Projects");
        ToolTipService.SetToolTip(openInProjects, "Show this item in the detail pane");
        openInProjects.Click += (_, _) => { var task = _task; Close(); OpenInProjectsRequested?.Invoke(this, task); };
        var copy = DetailUi.IconButton("", "Copy title and link", () => DetailUi.CopyTitleAndLink(_task.Title, _task.ExternalUrl));
        var browser = DetailUi.IconButton("", "Open in Web Browser", () => DetailUi.OpenUrl(_task.ExternalUrl));
        var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, VerticalAlignment = VerticalAlignment.Top, Children = { openInProjects, copy, browser, _close } };

        var provider = new Border
        {
            Child = _providerText,
            Padding = new Thickness(7, 1, 7, 1),
            VerticalAlignment = VerticalAlignment.Center,
            Background = GraphTheme.Resource("SubtleFillColorSecondaryBrush"),
            CornerRadius = (CornerRadius)Application.Current.Resources["ControlCornerRadius"],
        };
        var titleLine = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { _idText, provider } };
        var header = new Grid
        {
            ColumnSpacing = 12,
            ColumnDefinitions = { new() { Width = new GridLength(1, GridUnitType.Star) }, new() { Width = GridLength.Auto } },
            Children = { new StackPanel { Spacing = 4, Children = { titleLine, _titleText } }, actions },
        };
        Grid.SetColumn(actions, 1);
        AutomationProperties.SetHeadingLevel(_titleText, Microsoft.UI.Xaml.Automation.Peers.AutomationHeadingLevel.Level2);

        var bodyScroll = new ScrollViewer { Content = _bodyPanel, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        _metaCard = new Border
        {
            Style = DetailUi.Style("CardStyle"),
            Padding = new Thickness(0),
            Child = new ScrollViewer { Content = _metaPanel, VerticalScrollBarVisibility = ScrollBarVisibility.Auto },
        };
        var columns = new Grid
        {
            ColumnSpacing = 16,
            RowSpacing = 16,
            ColumnDefinitions = { new() { Width = new GridLength(1, GridUnitType.Star) }, _metaColumn },
            RowDefinitions = { new() { Height = new GridLength(1, GridUnitType.Star) }, _metaRow },
            Children = { bodyScroll, _metaCard },
        };
        Grid.SetColumn(_metaCard, 1);
        columns.SizeChanged += (_, e) =>
        {
            var stacked = e.NewSize.Width < StackBelow;
            _metaColumn.Width = stacked ? new GridLength(0) : new GridLength(360);
            _metaRow.Height = stacked ? new GridLength(180) : new GridLength(0);
            Grid.SetColumn(_metaCard, stacked ? 0 : 1);
            Grid.SetRow(_metaCard, stacked ? 1 : 0);
        };

        var layout = new Grid
        {
            RowSpacing = 14,
            RowDefinitions = { new() { Height = GridLength.Auto }, new() { Height = new GridLength(1, GridUnitType.Star) } },
            Children = { header, columns },
        };
        Grid.SetRow(columns, 1);

        var card = new Border
        {
            MaxWidth = 1200,
            Margin = new Thickness(32),
            Padding = new Thickness(20),
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Stretch,
            Background = GraphTheme.Resource("SolidBackgroundFillColorBaseBrush"),
            BorderBrush = GraphTheme.Resource("SurfaceStrokeColorDefaultBrush"),
            BorderThickness = new Thickness(1),
            CornerRadius = (CornerRadius)Application.Current.Resources["OverlayCornerRadius"],
            Child = layout,
        };
        AutomationProperties.SetAutomationId(card, "ProjectsLightbox");
        AutomationProperties.SetName(card, "Task");
        card.Tapped += (_, e) => e.Handled = true;

        var scrim = new Grid { Background = GraphTheme.Resource("SmokeFillColorDefaultBrush"), Children = { card } };
        scrim.Tapped += (_, _) => Close();
        Content = scrim;
    }

    public bool IsOpen => Visibility == Visibility.Visible;

    /// <summary>The task to show in the detail pane, from the header's Open in Projects.</summary>
    public event EventHandler<UnifiedTask>? OpenInProjectsRequested;

    /// <summary>Open on <paramref name="task"/>; a stub with only an id is enough, the rest loads here.</summary>
    public async Task ShowAsync(UnifiedTask task, UIElement? returnFocus = null)
    {
        _task = task;
        _returnFocus = returnFocus;
        _attachmentDetail = null;
        var generation = ++_generation;
        Visibility = Visibility.Visible;
        Render();
        _close.Focus(FocusState.Programmatic);

        if (task.Provider != "azdevops" || !int.TryParse(task.Id, out var id)) return;
        try
        {
            if (_services.DemoMode)
            {
                var now = DateTime.UtcNow;
                _attachmentDetail = TaskDetailDemoData.WorkItem(id, now);
                Render();
                RenderComments(TaskDetailDemoData.Discussion(now)
                    .Select(c => new LightboxComment(c.Author ?? "Unknown", c.Created, c.Text)).ToList());
                return;
            }
            if (_services.DevOpsService is not { } devOps) return;
            var item = await devOps.GetWorkItemAsync(id);
            if (generation != _generation) return;
            if (item != null) _task = item.AsUnifiedTask();
            _attachmentDetail = await devOps.GetWorkItemDetailAsync(id);
            if (generation != _generation) return;
            Render();

            var comments = await devOps.GetWorkItemCommentsAsync(id);
            if (generation != _generation) return;
            RenderComments(comments.Select(c => new LightboxComment(c.CreatedBy?.DisplayName ?? "Unknown", c.CreatedDate, c.Text ?? "")).ToList());
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "[projects] Lightbox load failed for work item {Id}", task.Id);
        }
    }

    public void Close()
    {
        if (!IsOpen) return;
        _generation++;
        Visibility = Visibility.Collapsed;
        _returnFocus?.Focus(FocusState.Programmatic);
    }

    private void Lightbox_KeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key != Windows.System.VirtualKey.Escape) return;
        e.Handled = true;
        Close();
    }

    private sealed record LightboxComment(string Author, DateTime? When, string Text);

    // MARK: - Rendering

    private bool IsAttachmentUrl(Uri uri) =>
        _services.DemoMode ? uri.Host.EndsWith(".example.com", StringComparison.OrdinalIgnoreCase) : _services.DevOpsService?.IsAttachmentUrl(uri) ?? false;

    private Func<Uri, bool> AttachmentFilter => IsAttachmentUrl;

    private Task<StagedRecordAttachment> DownloadAttachment(RecordAttachment attachment, CancellationToken ct) =>
        _services.DemoMode || _services.DevOpsService == null
            ? throw new InvalidOperationException("Demo data has no attachment files.")
            : _services.DevOpsService.DownloadRecordAttachmentAsync(attachment, ct);

    private void Render()
    {
        _idText.Text = $"#{_task.Id}";
        _providerText.Text = _task.Provider.ToUpperInvariant();
        _titleText.Text = _task.Title;
        AutomationProperties.SetName(this, _task.Provider == "github" ? $"Issue #{_task.Id}" : $"Work item #{_task.Id}");

        _bodyPanel.Children.Clear();
        _bodyPanel.Children.Add(Heading("Description", first: true));
        if (!string.IsNullOrWhiteSpace(_task.Description))
        {
            var viewer = new MarkdownView();
            viewer.Show(TaskDetailText.HtmlToText(_task.Description), 14);
            _bodyPanel.Children.Add(viewer);
        }
        else
        {
            _bodyPanel.Children.Add(DetailUi.Muted("No description."));
        }

        if (_attachmentDetail != null)
            RecordAttachmentSections.Add(_bodyPanel, WorkItemDetailRules.Attachments(_attachmentDetail, AttachmentFilter), DownloadAttachment);
        else if (_task.Provider == "github" && IssueDetailRules.ParseIssueUrl(_task.ExternalUrl) is { } issue && !_services.DemoMode)
            RecordAttachmentSections.Add(_bodyPanel, RecordAttachments.GitHub(_task.Description, null, _task.ExternalUrl ?? ""),
                (attachment, ct) => IssueAttachments.DownloadAsync(_services.Config.GitHubProviderOrDefault(), issue.Owner, issue.Repo, issue.Number, attachment, ct));

        _metaPanel.Children.Clear();
        var state = _task.Metadata.TryGetValue("state", out var s) && s.Length > 0 ? s : _task.State.ToString();
        _metaPanel.Children.Add(DetailUi.StateBadge(state, GraphTheme.Tone(TaskBoard.StateTone(state))));
        AddMeta("Type", Meta("workItemType"));
        AddMeta("Priority", WorkItemDetailRules.PriorityLabel(_task.Priority));
        AddMeta("Assigned To", _task.Assignees.Count > 0 ? string.Join(", ", _task.Assignees) : "(unassigned)");
        AddMeta("Area", Meta("areaPath"));
        AddMeta("Iteration", Meta("iterationPath"));
        if (_task.Labels.Count > 0) AddMeta("Tags", string.Join(", ", _task.Labels));
        if (_task.CreatedAt > DateTime.MinValue) AddMeta("Created", _task.CreatedAt.ToLocalTime().ToString("yyyy-MM-dd HH:mm"));
        if (_task.UpdatedAt > DateTime.MinValue) AddMeta("Modified", _task.UpdatedAt.ToLocalTime().ToString("yyyy-MM-dd HH:mm"));
    }

    private void RenderComments(List<LightboxComment> comments)
    {
        _bodyPanel.Children.Add(Heading($"Discussion ({comments.Count})"));
        if (comments.Count == 0)
        {
            _bodyPanel.Children.Add(DetailUi.Muted("No comments."));
            return;
        }

        foreach (var comment in comments)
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
            RecordAttachmentSections.Add(stack, RecordAttachments.Discover(comment.Text, AttachmentFilter), DownloadAttachment, heading: false);
            var card = DetailUi.Card(stack);
            AutomationProperties.SetName(card, $"Comment by {comment.Author}");
            _bodyPanel.Children.Add(card);
        }
    }

    private TextBlock Heading(string text, bool first = false)
    {
        var heading = DetailUi.Section(text);
        heading.Margin = new Thickness(0, first ? 0 : 12, 0, 0);
        return heading;
    }

    private string Meta(string key) => _task.Metadata.TryGetValue(key, out var v) && v.Length > 0 ? v : "–";

    private void AddMeta(string label, string value) => _metaPanel.Children.Add(DetailUi.Field(label, value, labelWidth: 96));
}
