using FleetMate.Core.Config;
using FleetMate.Core.Models.Projects;
using FleetMate.Core.Services.Projects;
using FleetMate.WinUI.Pages.Development.Shared;
using FleetMate.WinUI.Shell;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Serilog;

namespace FleetMate.WinUI.Pages.Projects.Detail;

/// <summary>
/// The comments on one GitHub issue, for the detail pane and the lightbox: a
/// card per comment with Edit and Delete on the signed-in person's own (decided
/// by <see cref="GitHubCommentRules.IsOwn"/>, from the host's account), and a
/// row of reactions to add or take back. Bodies are other people's words: they
/// show as text, and attachments open only through the checked preview.
/// </summary>
internal sealed class IssueCommentThread
{
    /// <summary>One signed-in account per app configuration; a configuration reload replaces the services and so the cache.</summary>
    private static (ShellServices Services, GitHubViewer Viewer)? s_viewer;

    private readonly ShellServices _services = App.Services;
    private readonly string _owner, _repo, _htmlUrl;
    private readonly int _number;
    private readonly Func<RecordAttachment, CancellationToken, Task<StagedRecordAttachment>> _download;
    private readonly Func<XamlRoot?> _root;
    private long? _editing;
    private string? _draft;

    public IssueCommentThread(string owner, string repo, int number, string htmlUrl,
        Func<RecordAttachment, CancellationToken, Task<StagedRecordAttachment>> download, Func<XamlRoot?> root)
    {
        (_owner, _repo, _number, _htmlUrl, _download, _root) = (owner, repo, number, htmlUrl, download, root);
    }

    public List<GitHubComment> Comments { get; set; } = new();

    public GitHubViewer? Viewer { get; private set; }

    /// <summary>The thread changed and its cards need drawing again.</summary>
    public event Action? Changed;

    /// <summary>A change was refused or failed; the text says why.</summary>
    public event Action<string>? Failed;

    private bool Demo => _services.DemoMode;

    private GitHubProviderConfig Config => _services.Config.GitHubProviderOrDefault();

    /// <summary>Read the signed-in account. A failure leaves nobody as the author, so no comment offers Edit or Delete.</summary>
    public async Task LoadViewerAsync()
    {
        if (Demo)
        {
            Viewer = new GitHubViewer(1, ProjectsDemoData.Viewer);
            return;
        }
        if (s_viewer is { } cached && ReferenceEquals(cached.Services, _services))
        {
            Viewer = cached.Viewer;
            return;
        }
        try
        {
            using var service = new GitHubProjectsService(Config);
            Viewer = await service.GetViewerAsync();
            if (Viewer.Id > 0 || Viewer.Login.Length > 0) s_viewer = (_services, Viewer);
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "[projects] The GitHub account is unavailable; no comment can be edited");
        }
    }

    // MARK: - Cards

    public IEnumerable<FrameworkElement> Cards() => Comments.Select(Card);

    private FrameworkElement Card(GitHubComment c)
    {
        var author = c.User?.Login ?? "Unknown";
        var body = new StackPanel { Spacing = 4 };
        var card = DetailUi.Card(body);
        AutomationProperties.SetName(card, $"Comment by {author}");

        var own = GitHubCommentRules.IsOwn(c, Viewer);
        var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 0 };
        var when = DetailUi.Muted(TaskDetailText.Relative(c.CreatedAt, DateTime.UtcNow));
        when.VerticalAlignment = VerticalAlignment.Center;
        when.Margin = new Thickness(0, 0, 4, 0);
        actions.Children.Add(when);
        if (own && _editing != c.Id)
        {
            var edit = DetailUi.IconButton("\uE70F", "Edit comment", () => { _editing = c.Id; _draft = null; Changed?.Invoke(); }, small: true);
            AutomationProperties.SetAutomationId(edit, "IssueCommentEdit");
            var delete = DetailUi.IconButton("\uE74D", "Delete comment", () => _ = DeleteAsync(c), small: true);
            AutomationProperties.SetAutomationId(delete, "IssueCommentDelete");
            actions.Children.Add(edit);
            actions.Children.Add(delete);
        }
        var name = new TextBlock { Text = author, Style = DetailUi.Style("BodyStrongTextBlockStyle"), VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
        var head = new Grid
        {
            ColumnSpacing = 8,
            ColumnDefinitions = { new() { Width = new GridLength(1, GridUnitType.Star) }, new() { Width = GridLength.Auto } },
            Children = { name, actions },
        };
        Grid.SetColumn(actions, 1);
        body.Children.Add(head);

        if (_editing == c.Id && own)
        {
            body.Children.Add(Editor(c));
            return card;
        }
        body.Children.Add(DetailUi.Body(c.Body));
        RecordAttachmentSections.Add(body, RecordAttachments.GitHub(c.Body, c.BodyHtml, _htmlUrl), _download, heading: false);
        body.Children.Add(ReactionRow(c));
        return card;
    }

    private FrameworkElement Editor(GitHubComment c)
    {
        var box = new TextBox { Text = _draft ?? c.Body, AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, MinHeight = 72, MaxHeight = 240 };
        ScrollViewer.SetVerticalScrollBarVisibility(box, ScrollBarVisibility.Auto);
        AutomationProperties.SetName(box, "Edit comment");
        AutomationProperties.SetAutomationId(box, "IssueCommentEditBox");
        // Another card's reaction redraws the thread; what was typed here stays.
        box.TextChanged += (_, _) => _draft = box.Text;
        var cancel = new Button { Content = "Cancel" };
        var save = new Button { Content = "Save", Style = DetailUi.Style("AccentButtonStyle") };
        AutomationProperties.SetAutomationId(save, "IssueCommentSave");
        cancel.Click += (_, _) => { _editing = null; _draft = null; Changed?.Invoke(); };
        save.Click += async (_, _) =>
        {
            if (box.Text.Trim().Length == 0) return;
            save.IsEnabled = false;
            await SaveAsync(c, box.Text);
            save.IsEnabled = true;
        };
        box.Loaded += (_, _) => box.Focus(FocusState.Programmatic);
        return new StackPanel
        {
            Spacing = 8,
            Children =
            {
                box,
                new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right, Children = { cancel, save } },
            },
        };
    }

    private FrameworkElement ReactionRow(GitHubComment c)
    {
        var row = new ChipWrapPanel { Spacing = 4, LineSpacing = 4 };
        foreach (var r in c.Reactions)
        {
            var title = GitHubCommentRules.Title(r.Content);
            var chip = new ToggleButton { Content = $"{title} {r.Count}", IsChecked = r.Mine, Padding = new Thickness(8, 2, 8, 2) };
            AutomationProperties.SetName(chip, $"{title} reaction, {r.Count}" + (r.Mine ? ", yours" : ""));
            ToolTipService.SetToolTip(chip, r.Mine ? "Remove your reaction" : "React");
            chip.Click += async (_, _) => await ReactAsync(c, r.Content, !r.Mine);
            row.Children.Add(chip);
        }

        var add = new Button { Content = new FontIcon { Glyph = "\uE76E", FontSize = 14 }, Padding = new Thickness(8, 2, 8, 2) };
        AutomationProperties.SetName(add, "Add reaction");
        AutomationProperties.SetAutomationId(add, "IssueCommentAddReaction");
        ToolTipService.SetToolTip(add, "Add reaction");
        var menu = new MenuFlyout();
        foreach (var (content, title) in GitHubCommentRules.Choices)
        {
            var item = new MenuFlyoutItem { Text = title };
            AutomationProperties.SetName(item, title);
            item.Click += async (_, _) => await ReactAsync(c, content, true);
            menu.Items.Add(item);
        }
        add.Flyout = menu;
        row.Children.Add(add);
        return row;
    }

    // MARK: - Changes

    private async Task SaveAsync(GitHubComment c, string text)
    {
        if (Demo) { Failed?.Invoke("Demo data can't be changed."); return; }
        try
        {
            using var service = new GitHubProjectsService(Config);
            var updated = await service.UpdateIssueCommentAsync(_owner, _repo, c.Id, text);
            c.Body = updated.Body;
            c.BodyHtml = updated.BodyHtml;
            c.UpdatedAt = updated.UpdatedAt;
            _editing = null;
            _draft = null;
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "[projects] Could not save the comment on {Repo}#{Number}", _repo, _number);
            Failed?.Invoke($"Could not save the comment: {ex.Message}");
            return;
        }
        Changed?.Invoke();
    }

    private async Task DeleteAsync(GitHubComment c)
    {
        if (!await DetailUi.ConfirmAsync(_root(), "Delete comment?", "This cannot be undone.", "Delete")) return;
        if (Demo) { Failed?.Invoke("Demo data can't be changed."); return; }
        try
        {
            using var service = new GitHubProjectsService(Config);
            await service.DeleteIssueCommentAsync(_owner, _repo, c.Id);
            Comments.Remove(c);
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "[projects] Could not delete the comment on {Repo}#{Number}", _repo, _number);
            Failed?.Invoke($"Could not delete the comment: {ex.Message}");
            return;
        }
        Changed?.Invoke();
    }

    private async Task ReactAsync(GitHubComment c, string content, bool add)
    {
        if (!Demo)
        {
            try
            {
                using var service = new GitHubProjectsService(Config);
                await service.SetCommentReactionAsync(c.NodeId, content, add);
            }
            catch (Exception ex)
            {
                Log.Warning(ex, "[projects] Could not update the reaction on {Repo}#{Number}", _repo, _number);
                Failed?.Invoke($"Could not update the reaction: {ex.Message}");
                return;
            }
        }
        c.Reactions = GitHubCommentRules.Apply(c.Reactions, content, add);
        Changed?.Invoke();
    }
}
