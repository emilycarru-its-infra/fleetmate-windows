using FleetMate.Core.Models.Projects;
using FleetMate.Core.Services.Projects;
using FleetMate.Core.Services.Projects.Tasks;
using FleetMate.Core.Shared;
using FleetMate.WinUI.Pages.Development.Shared;
using FleetMate.WinUI.Shell;
using FleetMate.WinUI.Shell.Widgets;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Serilog;

namespace FleetMate.WinUI.Pages.Projects.Detail;

/// <summary>
/// The selected item beside the Projects view, after FleetMate.GUI's
/// TaskDetailPanel and the macOS sidebars: an Azure DevOps work item or a
/// GitHub issue, loaded in full and editable in place. Work items edit all
/// at once (Edit, then Save All) and finish or reactivate from the header;
/// issues edit the title and description inline. Both read and add comments,
/// show their links and attachments, and keep unsaved text across a redraw.
/// Descriptions and comments are other people's words, so they show as text
/// or through <see cref="MarkdownView"/>, never as markup.
/// </summary>
public sealed partial class TaskDetailPane : UserControl
{
    private readonly ShellServices _services = App.Services;
    private readonly TextBlock _idText;
    private readonly TextBlock _titleText;
    private readonly StackPanel _body = new() { Spacing = 8 };
    private readonly ScrollViewer _scroll;
    private UnifiedTask _item;
    private int _loadToken;
    private string? _actionError;

    public TaskDetailPane(UnifiedTask task)
    {
        _item = task;
        AutomationProperties.SetAutomationId(this, "ProjectsTaskDetail");

        var close = DetailUi.IconButton("\uE711", "Close detail", () => CloseRequested?.Invoke(this, EventArgs.Empty));
        close.VerticalAlignment = VerticalAlignment.Top;
        ToolTipService.SetToolTip(close, "Close (Esc)");
        close.KeyboardAccelerators.Add(new Microsoft.UI.Xaml.Input.KeyboardAccelerator { Key = Windows.System.VirtualKey.Escape });

        var agent = DetailUi.IconButton("\uE756", "Send to Agent", () => { });
        agent.VerticalAlignment = VerticalAlignment.Top;
        AutomationProperties.SetAutomationId(agent, "ProjectsSendToAgent");
        AgentHandOff.AttachButton(agent, () => AgentContexts.WorkItem(_item), requiresTerminal: true);
        var actions = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Top, Children = { agent, close } };

        _idText = new TextBlock { Style = DetailUi.Style("CaptionTextBlockStyle"), Foreground = DetailUi.Secondary };
        _titleText = new TextBlock { Style = DetailUi.Style("SubtitleTextBlockStyle"), TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true };
        AutomationProperties.SetHeadingLevel(_titleText, Microsoft.UI.Xaml.Automation.Peers.AutomationHeadingLevel.Level2);
        var heading = new Grid
        {
            ColumnSpacing = 8,
            ColumnDefinitions = { new() { Width = new GridLength(1, GridUnitType.Star) }, new() { Width = GridLength.Auto } },
            Children = { new StackPanel { Spacing = 2, Children = { _idText, _titleText } }, actions },
        };
        Grid.SetColumn(actions, 1);

        _scroll = new ScrollViewer { Content = _body, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Padding = new Thickness(0, 0, 12, 0) };
        var layout = new Grid { RowSpacing = 8, RowDefinitions = { new() { Height = GridLength.Auto }, new() { Height = new GridLength(1, GridUnitType.Star) } } };
        layout.Children.Add(heading);
        layout.Children.Add(_scroll);
        Grid.SetRow(_scroll, 1);
        Content = new Border { Style = DetailUi.Style("CardStyle"), Child = layout };

        Loaded += (_, _) => _services.DevOpsSignedIn += OnDevOpsSignedIn;
        Unloaded += (_, _) => _services.DevOpsSignedIn -= OnDevOpsSignedIn;
        Show(task);
    }

    /// <summary>The item shown now; it changes when a parent or related item opens in this pane.</summary>
    public UnifiedTask Item => _item;

    public event EventHandler? CloseRequested;

    /// <summary>The item changed on the server; the view behind should refresh its row.</summary>
    public event EventHandler? TaskUpdated;

    public event EventHandler? ExpandRequested;

    private bool Demo => _services.DemoMode;

    private void RaiseUpdated() => TaskUpdated?.Invoke(this, EventArgs.Empty);

    /// <summary>Load <paramref name="task"/> in full, replacing what the pane shows.</summary>
    public void Show(UnifiedTask task)
    {
        _item = task;
        _loadToken++;
        _actionError = null;
        _body.Children.Clear();
        _idText.Text = task.Provider == "azdevops"
            ? $"{TaskCardText.TypeName(task)} {task.Id}".Trim()
            : $"{TaskCardText.ProviderName(task.Provider)} #{task.Id}";
        _titleText.Text = task.Title;
        AutomationProperties.SetName(this, $"Detail: {task.Title}");

        switch (task.Provider.ToLowerInvariant())
        {
            case "azdevops": _ = LoadWorkItemAsync(task); break;
            case "github": _ = LoadIssueAsync(task); break;
            default: RenderBasic(task); break;
        }
    }

    private void OnDevOpsSignedIn()
    {
        if (!_awaitingSignIn || !string.Equals(_item.Provider, "azdevops", StringComparison.OrdinalIgnoreCase)) return;
        DispatcherQueue.TryEnqueue(() => _ = LoadWorkItemAsync(_item));
    }

    // MARK: - Shared drawing

    private double KeepScroll() => _scroll.VerticalOffset;

    private void RestoreScroll(double offset)
    {
        _scroll.UpdateLayout();
        _scroll.ChangeView(null, offset, null, disableAnimation: true);
    }

    private ProgressRing Busy() => new() { IsActive = true, Width = 24, Height = 24, HorizontalAlignment = HorizontalAlignment.Left };

    private void ShowLoading(string text)
    {
        _body.Children.Clear();
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { Busy(), DetailUi.Muted(text) } };
        row.Children[1].SetValue(VerticalAlignmentProperty, VerticalAlignment.Center);
        _body.Children.Add(row);
    }

    private static string DateText(DateTime? when, string format = "yyyy-MM-dd HH:mm") =>
        when is { } w && w > DateTime.MinValue ? w.ToLocalTime().ToString(format) : "";

    // MARK: - Fallback

    /// <summary>
    /// What the list already loaded, for an item whose full record did not
    /// load or whose provider has no editor, with Open in Browser and, where a
    /// provider can change it, a state picker.
    /// </summary>
    private void RenderBasic(UnifiedTask task)
    {
        var offset = KeepScroll();
        _body.Children.Clear();
        if (_actionError != null) _body.Children.Add(DetailUi.Alert(_actionError));

        var state = TaskBoard.Meta(task, "state", task.State.ToString());
        _body.Children.Add(DetailUi.StateBadge(state, GraphTheme.Tone(TaskBoard.StateTone(state))));
        void Add(string label, string value)
        {
            if (!string.IsNullOrWhiteSpace(value)) _body.Children.Add(DetailUi.Field(label, value));
        }
        Add("Type", TaskBoard.Meta(task, "workItemType", ""));
        Add("Priority", task.Priority is int p and > 0 ? WorkItemDetailRules.PriorityLabel(p) : "");
        Add("Assigned To", task.Assignees.Count > 0 ? TaskCardText.Assignees(task) : "Unassigned");
        Add("Area", TaskCardText.AreaPath(task));
        Add("Iteration", TaskCardText.Iteration(task));
        if (task.Labels.Count > 0) _body.Children.Add(DetailUi.Tags(task.Labels));
        Add("Due", task.DueDate?.ToLocalTime().ToString("yyyy-MM-dd") ?? "");
        Add("Created", DateText(task.CreatedAt));
        Add("Changed", DateText(task.UpdatedAt));

        if (!string.IsNullOrWhiteSpace(task.Description))
        {
            _body.Children.Add(DetailUi.Section("Description"));
            var viewer = new MarkdownView();
            viewer.Show(task.Provider == "azdevops" ? TaskDetailText.HtmlToText(task.Description) : task.Description, 14);
            _body.Children.Add(viewer);
        }

        _body.Children.Add(DetailUi.Section("Actions"));
        var open = new Button { Content = "Open in Browser", IsEnabled = !string.IsNullOrEmpty(task.ExternalUrl) };
        AutomationProperties.SetAutomationId(open, "ProjectsOpenInBrowser");
        open.Click += (_, _) => DetailUi.OpenUrl(task.ExternalUrl);
        _body.Children.Add(open);

        if (task.Provider.Equals("gitea", StringComparison.OrdinalIgnoreCase))
        {
            _body.Children.Add(DetailUi.Muted("Open in Gitea to edit"));
        }
        else if (!Demo && _services.TaskProvider(task.Provider) is { } provider)
        {
            _body.Children.Add(DetailUi.Section("Quick Edit"));
            var states = new ComboBox { Header = "State", MinWidth = 160 };
            foreach (var s in Enum.GetValues<TaskState>()) states.Items.Add(s);
            states.SelectedItem = task.State;
            AutomationProperties.SetAutomationId(states, "ProjectsQuickState");
            var update = new Button { Content = "Update State" };
            update.Click += async (_, _) =>
            {
                if (states.SelectedItem is not TaskState next || next == task.State) return;
                update.IsEnabled = false;
                try
                {
                    await provider.UpdateTaskAsync(task.Id, new UpdateTaskRequest { State = next });
                    task.State = next;
                    RaiseUpdated();
                }
                catch (Exception ex)
                {
                    Log.Warning(ex, "[projects] Failed to update task state");
                    _actionError = "Could not update the state.";
                }
                RenderBasic(task);
            };
            _body.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, VerticalAlignment = VerticalAlignment.Bottom, Children = { states, update } });
            update.VerticalAlignment = VerticalAlignment.Bottom;
        }
        RestoreScroll(offset);
    }
}
