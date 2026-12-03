using FleetMate.Core.Config;
using FleetMate.WinUI.Shell.Widgets;
using FleetMate.Core.Models.Projects;
using FleetMate.Core.Services.Projects;
using FleetMate.WinUI.Pages.Development.Shared;
using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Serilog;
using Windows.System;

namespace FleetMate.WinUI.Pages.Projects.Detail;

/// <summary>
/// The GitHub issue, after the macOS GitHubIssueSidebarView and the
/// FleetMate.GUI sidebar: state and lock in the header, title and description
/// edited in place, assignees, labels, milestone, linked pull request, author
/// and dates, the comment thread with a composer, and Actions (Close or
/// Reopen, Lock or Unlock, Duplicate, Delete).
/// </summary>
public sealed partial class TaskDetailPane
{
    private sealed record IssueRef(string Owner, string Repo, int Number);

    private IssueRef? _issueRef;
    private GitHubIssueDetail? _issue;
    private List<GitHubComment> _issueComments = new();
    private bool _editingIssueTitle;
    private bool _editingIssueBody;
    private bool _issueActionsOpen;
    private string? _issueNotice;
    private TextBox? _issueCommentBox;

    private GitHubProviderConfig GitHubConfig => _services.Config.GitHubProviderOrDefault();

    /// <summary>Run one call against a fresh service and dispose it, as the Mac sidebar does.</summary>
    private async Task<T> WithGitHubAsync<T>(Func<GitHubProjectsService, Task<T>> call)
    {
        using var service = new GitHubProjectsService(GitHubConfig);
        return await call(service);
    }

    /// <summary>Owner, repository and number: from the issue's web address, or from the demo item's repository.</summary>
    private IssueRef? ResolveIssue(UnifiedTask task)
    {
        if (IssueDetailRules.ParseIssueUrl(task.ExternalUrl) is { } parsed) return new IssueRef(parsed.Owner, parsed.Repo, parsed.Number);
        if (Demo && int.TryParse(task.Id, out var number) && task.Metadata.TryGetValue("repository", out var repository) && repository.Split('/') is [var owner, var repo])
            return new IssueRef(owner, repo, number);
        return null;
    }

    private async Task LoadIssueAsync(UnifiedTask task)
    {
        if (ResolveIssue(task) is not { } reference)
        {
            RenderBasic(task);
            return;
        }

        var token = ++_loadToken;
        _issueRef = reference;
        _issue = null;
        _issueComments = new();
        _editingIssueTitle = _editingIssueBody = _issueActionsOpen = false;
        _actionError = _issueNotice = null;
        _issueCommentBox = null;
        ShowLoading("Loading issue…");

        try
        {
            GitHubIssueDetail detail;
            List<GitHubComment> comments;
            if (Demo)
            {
                var now = DateTime.UtcNow;
                detail = TaskDetailDemoData.Issue(reference.Owner, reference.Repo, reference.Number, now);
                comments = TaskDetailDemoData.IssueComments(now);
            }
            else
            {
                (detail, comments) = await WithGitHubAsync(async s =>
                {
                    var d = s.GetIssueDetailAsync(reference.Owner, reference.Repo, reference.Number);
                    var c = s.ListIssueCommentsAsync(reference.Owner, reference.Repo, reference.Number);
                    return (await d, await c);
                });
            }
            if (token != _loadToken) return;
            _issue = detail;
            _issueComments = comments;
            _titleText.Text = detail.Title;
            _idText.Text = $"{reference.Owner}/{reference.Repo}#{reference.Number}";
            RenderIssue();
        }
        catch (Exception ex)
        {
            if (token != _loadToken) return;
            Log.Warning(ex, "[projects] issue {Repo}#{Number} unavailable", reference.Repo, reference.Number);
            RenderBasic(task);
        }
    }

    private void RenderIssue()
    {
        if (_issue is not { } issue) return;
        var offset = KeepScroll();
        _body.Children.Clear();

        _body.Children.Add(IssueHeader(issue));
        if (_actionError != null) _body.Children.Add(DetailUi.Alert(_actionError));
        if (_issueNotice != null) _body.Children.Add(DetailUi.Alert(_issueNotice, informational: true));

        RenderIssueTitle(issue);
        RenderIssueBody(issue);
        if (_issueRef is { } reference)
            RecordAttachmentSections.Add(_body, RecordAttachments.GitHub(issue.Body, issue.BodyHtml, issue.HtmlUrl),
                (attachment, ct) => DownloadIssueAttachment(reference, attachment, ct));
        RenderIssueMetadata(issue);
        RenderIssueComments(issue);
        RenderIssueComposer();
        RenderIssueActions(issue);
        RestoreScroll(offset);
    }

    private Task<StagedRecordAttachment> DownloadIssueAttachment(IssueRef reference, RecordAttachment attachment, CancellationToken ct) =>
        Demo
            ? throw new InvalidOperationException("Demo data has no attachment files.")
            : IssueAttachments.DownloadAsync(GitHubConfig, reference.Owner, reference.Repo, reference.Number, attachment, ct);

    private FrameworkElement IssueHeader(GitHubIssueDetail issue)
    {
        var bar = new CommandBar
        {
            DefaultLabelPosition = CommandBarDefaultLabelPosition.Right,
            Background = new SolidColorBrush(Colors.Transparent),
            HorizontalAlignment = HorizontalAlignment.Left,
            IsDynamicOverflowEnabled = true,
        };
        AutomationProperties.SetName(bar, "Issue actions");
        AppBarButton Command(string glyph, string label, Action click, string id)
        {
            var button = new AppBarButton { Label = label, Icon = new FontIcon { Glyph = glyph } };
            AutomationProperties.SetName(button, label);
            AutomationProperties.SetAutomationId(button, id);
            button.Click += (_, _) => click();
            return button;
        }
        bar.PrimaryCommands.Add(Command("", "Copy title and link", () => DetailUi.CopyTitleAndLink(issue.Title, issue.HtmlUrl), "IssueCopyLink"));
        bar.PrimaryCommands.Add(Command("", "Open in GitHub", () => DetailUi.OpenUrl(issue.HtmlUrl), "IssueOpen"));
        bar.PrimaryCommands.Add(Command("", "Open large view", () => ExpandRequested?.Invoke(this, EventArgs.Empty), "IssueExpand"));

        var open = issue.State == "open";
        var state = DetailUi.StateBadge(open ? "Open" : "Closed", GraphTheme.Tone(open ? TaskBoard.StateTone("Open") : TaskBoard.StateTone("Closed")));
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { state } };
        if (issue.Locked)
        {
            var locked = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4, VerticalAlignment = VerticalAlignment.Center };
            locked.Children.Add(new FontIcon { Glyph = "", FontSize = 12 });
            locked.Children.Add(new TextBlock { Text = "Locked", Style = DetailUi.Style("CaptionTextBlockStyle") });
            AutomationProperties.SetName(locked, "Locked");
            row.Children.Add(locked);
        }
        return new StackPanel { Spacing = 4, Children = { row, bar } };
    }

    // MARK: - Title and description

    private void RenderIssueTitle(GitHubIssueDetail issue)
    {
        if (!_editingIssueTitle)
        {
            var edit = DetailUi.IconButton("", "Edit title", () => { _editingIssueTitle = true; RenderIssue(); }, small: true);
            AutomationProperties.SetAutomationId(edit, "IssueEditTitle");
            var title = new TextBlock { Text = issue.Title, Style = DetailUi.Style("BodyStrongTextBlockStyle"), TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true, VerticalAlignment = VerticalAlignment.Center };
            var row = new Grid
            {
                ColumnSpacing = 8,
                ColumnDefinitions = { new() { Width = new GridLength(1, GridUnitType.Star) }, new() { Width = GridLength.Auto } },
                Children = { title, edit },
            };
            Grid.SetColumn(edit, 1);
            _body.Children.Add(row);
            return;
        }

        var box = new TextBox { Header = "Title", Text = issue.Title, TextWrapping = TextWrapping.Wrap };
        AutomationProperties.SetAutomationId(box, "IssueTitleBox");
        _body.Children.Add(box);
        _body.Children.Add(SaveCancel(
            async () => await UpdateIssueAsync(s => s.UpdateIssueAsync(_issueRef!.Owner, _issueRef.Repo, _issueRef.Number, title: box.Text.Trim()),
                () => _editingIssueTitle = false),
            () => { _editingIssueTitle = false; RenderIssue(); },
            () => box.Text.Trim().Length > 0));
        box.Focus(FocusState.Programmatic);
    }

    private void RenderIssueBody(GitHubIssueDetail issue)
    {
        if (_editingIssueBody)
        {
            _body.Children.Add(DetailUi.Section("Description"));
            var box = new TextBox { Text = issue.Body ?? "", AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, MinHeight = 140, MaxHeight = 360 };
            ScrollViewer.SetVerticalScrollBarVisibility(box, ScrollBarVisibility.Auto);
            AutomationProperties.SetAutomationId(box, "IssueBodyBox");
            AutomationProperties.SetName(box, "Description");
            _body.Children.Add(box);
            _body.Children.Add(SaveCancel(
                async () => await UpdateIssueAsync(s => s.UpdateIssueAsync(_issueRef!.Owner, _issueRef.Repo, _issueRef.Number, body: box.Text),
                    () => _editingIssueBody = false),
                () => { _editingIssueBody = false; RenderIssue(); },
                () => true));
            return;
        }

        var edit = DetailUi.IconButton("", "Edit description", () => { _editingIssueBody = true; RenderIssue(); }, small: true);
        AutomationProperties.SetAutomationId(edit, "IssueEditBody");
        _body.Children.Add(DetailUi.Section("Description", edit));
        if (string.IsNullOrWhiteSpace(issue.Body))
        {
            _body.Children.Add(DetailUi.Muted("No description provided."));
            return;
        }
        var viewer = new MarkdownView();
        viewer.Show(issue.Body, 14);
        _body.Children.Add(viewer);
    }

    private FrameworkElement SaveCancel(Func<Task> save, Action cancel, Func<bool> canSave)
    {
        var cancelButton = new Button { Content = "Cancel" };
        var saveButton = new Button { Content = "Save", Style = DetailUi.Style("AccentButtonStyle") };
        cancelButton.Click += (_, _) => cancel();
        saveButton.Click += async (_, _) =>
        {
            if (!canSave()) return;
            saveButton.IsEnabled = false;
            await save();
            saveButton.IsEnabled = true;
        };
        return new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right, Children = { cancelButton, saveButton } };
    }

    /// <summary>Apply an edit that returns the updated issue, then redraw.</summary>
    private async Task UpdateIssueAsync(Func<GitHubProjectsService, Task<GitHubIssueDetail>> call, Action? onSuccess = null)
    {
        if (Demo)
        {
            _actionError = "Demo data can't be changed.";
            RenderIssue();
            return;
        }
        try
        {
            _issue = await WithGitHubAsync(call);
            _actionError = null;
            onSuccess?.Invoke();
            _titleText.Text = _issue.Title;
            RaiseUpdated();
        }
        catch (Exception ex)
        {
            _actionError = ex.Message;
        }
        RenderIssue();
    }

    // MARK: - Metadata

    private void RenderIssueMetadata(GitHubIssueDetail issue)
    {
        _body.Children.Add(DetailUi.Section("Details"));
        _body.Children.Add(DetailUi.Field("Assignees", issue.Assignees.Count > 0 ? string.Join(", ", issue.Assignees.Select(a => a.Login)) : "No assignees"));

        if (issue.Labels.Count == 0)
        {
            _body.Children.Add(DetailUi.Field("Labels", "No labels"));
        }
        else
        {
            _body.Children.Add(DetailUi.Tags(issue.Labels.Select(l => l.Name), name =>
            {
                var label = issue.Labels.First(l => l.Name == name);
                var (r, g, b) = IssueDetailRules.LabelRgb(label.Color);
                return new SolidColorBrush(Windows.UI.Color.FromArgb(70, r, g, b));
            }));
        }

        _body.Children.Add(DetailUi.Field("Milestone", issue.Milestone is { } ms
            ? ms.Title + (ms.DueOn is { } due ? $" · due {due.ToLocalTime():yyyy-MM-dd}" : "")
            : "No milestone"));

        if (issue.PullRequest?.HtmlUrl is { Length: > 0 } prUrl)
            _body.Children.Add(DetailUi.Link($"Pull request #{prUrl.Split('/').Last()}{(issue.PullRequest.MergedAt != null ? " (merged)" : "")}", () => DetailUi.OpenUrl(prUrl)));

        if (issue.User is { } user) _body.Children.Add(DetailUi.Field("Opened by", user.Login));
        _body.Children.Add(DetailUi.Field("Created", issue.CreatedAt.ToLocalTime().ToString("yyyy-MM-dd HH:mm")));
        _body.Children.Add(DetailUi.Field("Updated", issue.UpdatedAt.ToLocalTime().ToString("yyyy-MM-dd HH:mm")));
        if (issue.ClosedAt is { } closed) _body.Children.Add(DetailUi.Field("Closed", closed.ToLocalTime().ToString("yyyy-MM-dd HH:mm")));
    }

    // MARK: - Comments

    private void RenderIssueComments(GitHubIssueDetail issue)
    {
        _body.Children.Add(DetailUi.Section($"Comments ({_issueComments.Count})"));
        if (_issueComments.Count == 0)
        {
            _body.Children.Add(DetailUi.Muted("No comments yet."));
            return;
        }

        foreach (var c in _issueComments)
        {
            var when = DetailUi.Muted(TaskDetailText.Relative(c.CreatedAt, DateTime.UtcNow));
            when.VerticalAlignment = VerticalAlignment.Center;
            var author = new TextBlock { Text = c.User?.Login ?? "Unknown", Style = DetailUi.Style("BodyStrongTextBlockStyle"), TextTrimming = TextTrimming.CharacterEllipsis };
            var head = new Grid
            {
                ColumnSpacing = 8,
                ColumnDefinitions = { new() { Width = new GridLength(1, GridUnitType.Star) }, new() { Width = GridLength.Auto } },
                Children = { author, when },
            };
            Grid.SetColumn(when, 1);
            var body = new StackPanel { Spacing = 4, Children = { head, DetailUi.Body(c.Body) } };
            if (_issueRef is { } reference)
                RecordAttachmentSections.Add(body, RecordAttachments.GitHub(c.Body, c.BodyHtml, issue.HtmlUrl),
                    (attachment, ct) => DownloadIssueAttachment(reference, attachment, ct), heading: false);
            var card = DetailUi.Card(body);
            AutomationProperties.SetName(card, $"Comment by {c.User?.Login ?? "Unknown"}");
            _body.Children.Add(card);
        }
    }

    private void RenderIssueComposer()
    {
        _body.Children.Add(DetailUi.Section("Add Comment"));
        var box = _issueCommentBox ??= BuildIssueCommentBox();
        _body.Children.Add(DetailUi.Detach(box));

        var send = new Button { Content = "Comment", Style = DetailUi.Style("AccentButtonStyle") };
        AutomationProperties.SetAutomationId(send, "IssueCommentSend");
        send.Click += async (_, _) => await SubmitIssueCommentAsync(send);
        box.KeyboardAccelerators.Clear();
        var accelerator = new Microsoft.UI.Xaml.Input.KeyboardAccelerator { Key = VirtualKey.Enter, Modifiers = VirtualKeyModifiers.Control };
        accelerator.Invoked += async (_, e) => { e.Handled = true; await SubmitIssueCommentAsync(send); };
        box.KeyboardAccelerators.Add(accelerator);

        var footer = new Grid
        {
            ColumnDefinitions = { new() { Width = new GridLength(1, GridUnitType.Star) }, new() { Width = GridLength.Auto } },
            Children = { DetailUi.Muted("Supports Markdown · Ctrl+Enter to post"), send },
        };
        footer.Children[0].SetValue(VerticalAlignmentProperty, VerticalAlignment.Center);
        Grid.SetColumn(send, 1);
        _body.Children.Add(footer);
    }

    private static TextBox BuildIssueCommentBox()
    {
        var box = new TextBox { AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, MinHeight = 72, MaxHeight = 200, PlaceholderText = "Write a comment" };
        ScrollViewer.SetVerticalScrollBarVisibility(box, ScrollBarVisibility.Auto);
        AutomationProperties.SetAutomationId(box, "IssueCommentBox");
        AutomationProperties.SetName(box, "Add comment");
        return box;
    }

    private async Task SubmitIssueCommentAsync(Button send)
    {
        var text = _issueCommentBox?.Text.Trim() ?? "";
        if (text.Length == 0 || _issueRef is not { } r) return;
        if (Demo)
        {
            _actionError = "Demo data can't be changed.";
            RenderIssue();
            return;
        }
        send.IsEnabled = false;
        try
        {
            var comment = await WithGitHubAsync(s => s.CreateIssueCommentAsync(r.Owner, r.Repo, r.Number, text));
            _issueComments.Add(comment);
            _actionError = null;
            _issueCommentBox!.Text = "";
        }
        catch (Exception ex)
        {
            _actionError = ex.Message;
        }
        RenderIssue();
    }

    // MARK: - Actions

    private void RenderIssueActions(GitHubIssueDetail issue)
    {
        if (_issueRef is not { } r) return;
        var panel = new StackPanel { Spacing = 8 };
        Button Action(string text, Func<Task> run, string id)
        {
            var b = new Button { Content = text, HorizontalAlignment = HorizontalAlignment.Left, MinWidth = 160 };
            AutomationProperties.SetAutomationId(b, id);
            b.Click += async (_, _) => { b.IsEnabled = false; await run(); b.IsEnabled = true; };
            panel.Children.Add(b);
            return b;
        }

        var open = issue.State == "open";
        Action(open ? "Close Issue" : "Reopen Issue", async () =>
        {
            if (open && !await DetailUi.ConfirmAsync(XamlRoot, "Close issue?", $"Close #{r.Number}?", "Close Issue")) return;
            await UpdateIssueAsync(s => s.UpdateIssueAsync(r.Owner, r.Repo, r.Number, state: open ? "closed" : "open"));
        }, "IssueToggleState");
        Action(issue.Locked ? "Unlock Issue" : "Lock Issue", async () =>
        {
            if (Demo) { _actionError = "Demo data can't be changed."; RenderIssue(); return; }
            try
            {
                await WithGitHubAsync(async s =>
                {
                    if (issue.Locked) await s.UnlockIssueAsync(r.Owner, r.Repo, r.Number);
                    else await s.LockIssueAsync(r.Owner, r.Repo, r.Number);
                    return true;
                });
                issue.Locked = !issue.Locked;
                _actionError = null;
            }
            catch (Exception ex) { _actionError = ex.Message; }
            RenderIssue();
        }, "IssueToggleLock");
        Action("Duplicate Issue", async () =>
        {
            if (Demo) { _actionError = "Demo data can't be changed."; RenderIssue(); return; }
            try
            {
                var (title, body) = IssueDetailRules.DuplicateOf(r.Number, issue.Title, issue.Body);
                var created = await WithGitHubAsync(async s =>
                    await s.CreateIssueAsync(await s.GetRepositoryIdAsync(r.Owner, r.Repo), title, body));
                _issueNotice = $"Created #{created.Number}.";
                _actionError = null;
                RaiseUpdated();
            }
            catch (Exception ex) { _actionError = ex.Message; }
            RenderIssue();
        }, "IssueDuplicate");
        Action("Delete Issue", async () =>
        {
            if (!await DetailUi.ConfirmAsync(XamlRoot, "Delete issue?", $"Permanently delete #{r.Number}? This cannot be undone.", "Delete Issue")) return;
            if (Demo) { _actionError = "Demo data can't be changed."; RenderIssue(); return; }
            try
            {
                await WithGitHubAsync(async s => { await s.DeleteIssueAsync(issue.NodeId); return true; });
                RaiseUpdated();
                CloseRequested?.Invoke(this, EventArgs.Empty);
                return;
            }
            catch (Exception ex) { _actionError = ex.Message; }
            RenderIssue();
        }, "IssueDelete");

        var expander = new Expander
        {
            Header = "Actions",
            IsExpanded = _issueActionsOpen,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Left,
            Content = panel,
            Margin = new Thickness(0, 8, 0, 0),
        };
        AutomationProperties.SetAutomationId(expander, "IssueActions");
        expander.Expanding += (_, _) => _issueActionsOpen = true;
        expander.Collapsed += (_, _) => _issueActionsOpen = false;
        _body.Children.Add(expander);
    }
}
