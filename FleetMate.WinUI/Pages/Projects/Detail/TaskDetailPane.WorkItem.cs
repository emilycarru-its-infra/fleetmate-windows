using FleetMate.Core.Links;
using FleetMate.Core.Services.Projects.Tasks;
using FleetMate.WinUI.Pages.Development;
using FleetMate.WinUI.Shell.Widgets;
using FleetMate.Core.Models.Projects;
using FleetMate.Core.Services.Projects;
using FleetMate.WinUI.Pages.Development.Shared;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Serilog;
using Windows.System;

namespace FleetMate.WinUI.Pages.Projects.Detail;

/// <summary>
/// The Azure DevOps work item, after the macOS AzDoTaskSidebarView and the
/// FleetMate.GUI sidebar: header actions (Edit or Save All, Done or Reactivate,
/// Delete, copy link, open in the browser), parent, fields, description,
/// attachments, Development (code links and Link to Code), relations, the
/// discussion with reactions, effort, repro steps, acceptance criteria and dates.
/// </summary>
public sealed partial class TaskDetailPane
{
    private static HashSet<string>? s_me;

    private WorkItemDetail? _detail;
    private WorkItemDetail? _parent;
    private Dictionary<int, WorkItem> _linked = new();
    private List<WorkItemDiscussionComment> _comments = new();
    private List<string> _states = new();
    private List<DevOpsMember> _members = new();
    private List<string> _areas = new();
    private List<string> _iterations = new();
    private bool _editing;
    private bool _awaitingSignIn;
    private EditForm? _form;
    private TextBox? _commentBox;

    private AzureDevOpsService? DevOps => _services.DevOpsService;

    /// <summary>The edit-mode controls, read back by Save All.</summary>
    private sealed class EditForm
    {
        public TextBox Title = null!;
        public ComboBox State = null!, Type = null!, Priority = null!, Assignee = null!, Area = null!, Iteration = null!;
        public CalendarDatePicker Due = null!;
        public TextBox Tags = null!, Description = null!;
        public NumberBox Original = null!, Remaining = null!, Completed = null!;
        public TextBox? Repro, Acceptance;
        public string DescriptionStart = "", ReproStart = "", AcceptanceStart = "";
    }

    // MARK: - Load

    private async Task LoadWorkItemAsync(UnifiedTask task)
    {
        if (!int.TryParse(task.Id, out var id) || (!Demo && DevOps == null))
        {
            RenderBasic(task);
            return;
        }

        var token = ++_loadToken;
        _detail = _parent = null;
        _editing = false;
        _awaitingSignIn = false;
        _actionError = null;
        _form = null;
        _commentBox = null;
        _comments = new();
        _linked = new();
        ShowLoading("Loading work item…");

        var startedSignedIn = _services.IsDevOpsSignedIn;
        WorkItemDetail? detail = null;
        try
        {
            detail = Demo ? TaskDetailDemoData.WorkItem(id, DateTime.UtcNow) : await DevOps!.GetWorkItemDetailAsync(id);
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "[projects] Work item {Id} unavailable", id);
        }
        if (token != _loadToken) return;

        if (detail == null)
        {
            // A link that launched the app gets here before sign-in finishes:
            // hold the item rather than show an empty stub.
            switch (_services.DevOpsRetry(startedSignedIn))
            {
                case SignInRetry.RetryNow:
                    await LoadWorkItemAsync(task);
                    return;
                case SignInRetry.WaitForSignIn:
                    _awaitingSignIn = true;
                    _body.Children.Clear();
                    _body.Children.Add(new DevOpsSignInWaitPanel($"#{task.Id}"));
                    return;
            }
            RenderBasic(task);
            _body.Children.Insert(0, LoadFailedNotice(task));
            return;
        }

        _detail = detail;
        _titleText.Text = detail.Title;
        Render();

        // Everything else fills in behind the first paint.
        try
        {
            if (Demo)
            {
                var now = DateTime.UtcNow;
                _comments = TaskDetailDemoData.Discussion(now);
                _parent = TaskDetailDemoData.Parent(now);
                _linked = ProjectsDemoData.WorkItems(now).ToDictionary(w => w.Id);
                _states = TaskDetailDemoData.States.ToList();
                s_me = WorkItemDetailRules.OwnNames(TaskDetailDemoData.OwnNames);
            }
            else
            {
                var service = DevOps!;
                var project = detail.Project;
                var commentsTask = service.GetDiscussionAsync(id, project);
                var parentTask = detail.ParentId is int pid ? service.GetWorkItemDetailAsync(pid) : Task.FromResult<WorkItemDetail?>(null);
                var linkedIds = detail.Relations.Where(r => r.Kind is not (WorkItemRelationKind.Artifact or WorkItemRelationKind.Parent or WorkItemRelationKind.Attachment))
                    .Select(r => r.LinkedWorkItemId).OfType<int>().Distinct().ToList();
                var linkedTask = linkedIds.Count > 0 ? service.GetWorkItemsByIdsAsync(linkedIds) : Task.FromResult(new List<WorkItem>());
                var statesTask = SafeAsync(() => service.GetWorkItemTypeStatesAsync(detail.Type, project));
                s_me ??= await SignedInNamesAsync(service);

                _comments = await commentsTask;
                _parent = await parentTask;
                _linked = (await linkedTask).ToDictionary(w => w.Id);
                _states = await statesTask ?? new();
            }
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "[projects] Work item {Id} extras unavailable", id);
        }
        if (token != _loadToken) return;
        Render();
    }

    /// <summary>The work item load failed; Retry signs in first when sign-in is the problem, silently.</summary>
    private FrameworkElement LoadFailedNotice(UnifiedTask task)
    {
        var retry = new Button { Content = "Retry" };
        retry.Click += async (_, _) =>
        {
            if (!await _services.RetryDevOpsRequestAsync(() => LoadWorkItemAsync(task)))
            {
                _awaitingSignIn = true;
                _body.Children.Clear();
                _body.Children.Add(new DevOpsSignInWaitPanel($"#{task.Id}"));
            }
        };
        return new StackPanel
        {
            Spacing = 6,
            Children = { DetailUi.Alert("Couldn't load this work item from Azure DevOps."), retry },
        };
    }

    private static async Task<HashSet<string>> SignedInNamesAsync(AzureDevOpsService service)
    {
        var identity = await SafeAsync(service.GetCurrentIdentityAsync);
        return WorkItemDetailRules.OwnNames(identity?.Id, identity?.Account, identity?.DisplayName, service.SsoUserName);
    }

    private static async Task<T?> SafeAsync<T>(Func<Task<T>> load)
    {
        try { return await load(); }
        catch (Exception ex) { Log.Debug(ex, "[projects] detail option list unavailable"); return default; }
    }

    // MARK: - Render

    private void Render()
    {
        if (_detail is not { } d) return;
        var offset = KeepScroll();
        _body.Children.Clear();

        _body.Children.Add(HeaderCommands(d));
        if (_actionError != null) _body.Children.Add(DetailUi.Alert(_actionError));
        if (_parent != null) _body.Children.Add(ParentLink(_parent));
        if (_editing) RenderEditFields(d); else RenderFields(d);

        RenderLongText("Description", d.Description, _form?.Description, "No description provided.");
        var attachments = WorkItemDetailRules.Attachments(d, AttachmentFilter);
        RecordAttachmentSections.Add(_body, attachments, DownloadAttachment);
        RenderDevelopment(d);
        RenderRelations(d);

        var isBug = d.Type.Equals("Bug", StringComparison.OrdinalIgnoreCase);
        var isStory = d.Type.Equals("User Story", StringComparison.OrdinalIgnoreCase);
        if (!string.IsNullOrEmpty(d.ReproSteps) || (_editing && isBug)) RenderLongText("Repro Steps", d.ReproSteps, _form?.Repro, null);
        if (!string.IsNullOrEmpty(d.AcceptanceCriteria) || (_editing && isStory)) RenderLongText("Acceptance Criteria", d.AcceptanceCriteria, _form?.Acceptance, null);

        RenderAddComment(d);
        RenderComments(d);
        if (_editing || d.HasEffort) RenderEffort(d);
        RenderDates(d);
        RestoreScroll(offset);
    }

    private bool IsAttachmentUrl(Uri uri) =>
        Demo ? uri.Host.EndsWith(".example.com", StringComparison.OrdinalIgnoreCase) : DevOps?.IsAttachmentUrl(uri) ?? false;

    private Func<Uri, bool> AttachmentFilter => IsAttachmentUrl;

    private Task<StagedRecordAttachment> DownloadAttachment(RecordAttachment attachment, CancellationToken ct) =>
        Demo || DevOps == null
            ? throw new InvalidOperationException("Demo data has no attachment files.")
            : DevOps.DownloadRecordAttachmentAsync(attachment, ct);

    // MARK: - Header

    private CommandBar HeaderCommands(WorkItemDetail d)
    {
        var bar = new CommandBar
        {
            DefaultLabelPosition = CommandBarDefaultLabelPosition.Right,
            Background = new Microsoft.UI.Xaml.Media.SolidColorBrush(Microsoft.UI.Colors.Transparent),
            HorizontalAlignment = HorizontalAlignment.Left,
            IsDynamicOverflowEnabled = true,
        };
        AutomationProperties.SetName(bar, "Work item actions");

        AppBarButton Command(string glyph, string label, Action click, string? id = null)
        {
            var button = new AppBarButton { Label = label, Icon = new FontIcon { Glyph = glyph } };
            AutomationProperties.SetName(button, label);
            if (id != null) AutomationProperties.SetAutomationId(button, id);
            button.Click += (_, _) => click();
            return button;
        }

        if (_editing)
        {
            bar.PrimaryCommands.Add(Command("\uE74E", "Save All", () => _ = SaveAllAsync(), "WorkItemSaveAll"));
            bar.PrimaryCommands.Add(Command("\uE711", "Cancel", () => { _editing = false; _form = null; Render(); }, "WorkItemCancelEdit"));
        }
        else
        {
            bar.PrimaryCommands.Add(Command("\uE70F", "Edit", () => _ = EnterEditAsync(), "WorkItemEdit"));
        }

        var (done, reopen, isTerminal) = WorkItemDetailRules.QuickStatesFor(_states, d.State);
        if (!isTerminal && done != null) bar.PrimaryCommands.Add(Command("\uE73E", done, () => _ = QuickStateAsync(done), "WorkItemDone"));
        if (isTerminal && reopen != null) bar.PrimaryCommands.Add(Command("\uE777", $"Reactivate ({reopen})", () => _ = QuickStateAsync(reopen), "WorkItemReactivate"));
        bar.PrimaryCommands.Add(Command("\uE74D", "Delete", () => _ = RemoveAsync(), "WorkItemDelete"));
        bar.PrimaryCommands.Add(Command("\uE8C8", "Copy title and link", () => DetailUi.CopyTitleAndLink(d.Title, d.WebUrl), "WorkItemCopyLink"));
        bar.PrimaryCommands.Add(Command("\uE774", "Open in Azure DevOps", () => DetailUi.OpenUrl(d.WebUrl), "WorkItemOpen"));
        bar.PrimaryCommands.Add(Command("\uE740", "Open large view", () => ExpandRequested?.Invoke(this, EventArgs.Empty), "WorkItemExpand"));
        bar.SecondaryCommands.Add(new AppBarButton { Label = "Notification Settings…" });
        ((AppBarButton)bar.SecondaryCommands[0]).Click += (_, _) => DetailUi.OpenUrl(WorkItemDetailRules.NotificationSettingsUrl(d.WebUrl));
        return bar;
    }

    private FrameworkElement ParentLink(WorkItemDetail parent)
    {
        var text = $"↑ {parent.Type} #{parent.Id} {parent.Title}" + (parent.BoardColumn is { Length: > 0 } col ? $" · {col}" : "");
        return DetailUi.Link(text, () => OpenWorkItem(parent.Id));
    }

    // MARK: - Fields

    private void RenderFields(WorkItemDetail d)
    {
        _body.Children.Add(DetailUi.Section("Details"));
        _body.Children.Add(DetailUi.Field("State", d.State + (string.IsNullOrEmpty(d.Reason) ? "" : $" ({d.Reason})"),
            GraphTheme.Tone(TaskBoard.StateTone(d.State))));
        _body.Children.Add(DetailUi.Field("Type", d.Type));
        _body.Children.Add(DetailUi.Field("Priority", WorkItemDetailRules.PriorityLabel(d.Priority)));
        _body.Children.Add(DetailUi.Field("Due Date", d.DueDate?.ToLocalTime().ToString("yyyy-MM-dd") ?? "–"));
        _body.Children.Add(DetailUi.Field("Assigned To", d.AssignedTo ?? "Unassigned"));
        _body.Children.Add(DetailUi.Field("Area Path", d.AreaPath ?? "–"));
        _body.Children.Add(DetailUi.Field("Iteration", d.IterationPath ?? "–"));
        if (d.TagList.Count > 0) _body.Children.Add(DetailUi.Tags(d.TagList));
    }

    /// <summary>The QA capture's way into edit mode, once the demo item has loaded.</summary>
    internal async Task EnterEditForCaptureAsync()
    {
        for (var i = 0; i < 50 && _detail == null; i++) await Task.Delay(50);
        await EnterEditAsync();
    }

    private async Task EnterEditAsync()
    {
        if (_detail is not { } d) return;
        if (Demo)
        {
            _members = TaskDetailDemoData.Members.ToList();
            _areas = TaskDetailDemoData.Areas.ToList();
            _iterations = TaskDetailDemoData.Iterations.ToList();
        }
        else if (DevOps is { } service)
        {
            var project = d.Project;
            var members = SafeAsync(() => service.GetTeamMembersAsync(project));
            var areas = SafeAsync(() => service.GetAreaPathsAsync(project));
            var iterations = SafeAsync(() => service.GetIterationPathsAsync(project));
            _members = await members ?? new();
            _areas = await areas ?? new();
            _iterations = await iterations ?? new();
        }
        else return;
        _editing = true;
        _form = null;
        Render();
    }

    /// <summary>
    /// The form is built once per edit session and re-attached on every
    /// render, so a reaction or a posted comment never discards typed edits.
    /// </summary>
    private void RenderEditFields(WorkItemDetail d)
    {
        var f = _form ??= BuildForm(d);
        _body.Children.Add(DetailUi.Section("Title"));
        _body.Children.Add(DetailUi.Detach(f.Title));
        _body.Children.Add(DetailUi.Section("Details"));
        foreach (FrameworkElement field in new FrameworkElement[] { f.State, f.Type, f.Priority, f.Due, f.Assignee, f.Area, f.Iteration, f.Tags })
            _body.Children.Add(DetailUi.Detach(field));
    }

    private EditForm BuildForm(WorkItemDetail d)
    {
        var f = new EditForm();
        f.Title = Named(new TextBox { Header = "Title", Text = d.Title, TextWrapping = TextWrapping.Wrap }, "WorkItemTitleBox");

        f.State = Combo("State", _states.Count > 0 ? _states : new() { d.State }, d.State);
        f.Type = Combo("Type", WorkItemDetailRules.WorkItemTypes.Union(new[] { d.Type }).ToList(), d.Type);
        f.Priority = Combo("Priority", WorkItemDetailRules.PriorityLabels.ToList(), WorkItemDetailRules.PriorityLabel(d.Priority));
        f.Due = Named(new CalendarDatePicker { Header = "Due Date", PlaceholderText = "No due date", Date = d.DueDate is { } due ? new DateTimeOffset(due.ToLocalTime().Date) : null }, "WorkItemDueDate");

        f.Assignee = Named(new ComboBox { Header = "Assigned To", IsEditable = _members.Count == 0, HorizontalAlignment = HorizontalAlignment.Stretch }, "WorkItemAssignee");
        f.Assignee.Items.Add(new ComboBoxItem { Content = "Unassigned", Tag = "" });
        foreach (var m in _members) f.Assignee.Items.Add(new ComboBoxItem { Content = m.DisplayName, Tag = m.UniqueName });
        var current = f.Assignee.Items.OfType<ComboBoxItem>()
            .FirstOrDefault(i => string.Equals(i.Tag as string, d.AssignedToUniqueName ?? "", StringComparison.OrdinalIgnoreCase));
        if (current == null && !string.IsNullOrEmpty(d.AssignedToUniqueName))
        {
            current = new ComboBoxItem { Content = d.AssignedTo ?? d.AssignedToUniqueName, Tag = d.AssignedToUniqueName };
            f.Assignee.Items.Add(current);
        }
        f.Assignee.SelectedItem = current ?? f.Assignee.Items[0];
        f.Area = Combo("Area Path", _areas.Count > 0 ? _areas : new() { d.AreaPath ?? "" }, d.AreaPath ?? "");
        f.Iteration = Combo("Iteration", _iterations.Count > 0 ? _iterations : new() { d.IterationPath ?? "" }, d.IterationPath ?? "");
        f.Tags = Named(new TextBox { Header = "Tags (separate with ;)", Text = string.Join("; ", d.TagList) }, "WorkItemTags");

        f.DescriptionStart = TaskDetailText.HtmlToText(d.Description ?? "");
        f.Description = LongBox("Description", f.DescriptionStart, "WorkItemDescription");
        f.ReproStart = TaskDetailText.HtmlToText(d.ReproSteps ?? "");
        f.Repro = LongBox("Repro Steps", f.ReproStart, "WorkItemRepro");
        f.AcceptanceStart = TaskDetailText.HtmlToText(d.AcceptanceCriteria ?? "");
        f.Acceptance = LongBox("Acceptance Criteria", f.AcceptanceStart, "WorkItemAcceptance");
        f.Original = EffortBox("Original (hours)", d.OriginalEstimate, "WorkItemOriginal");
        f.Remaining = EffortBox("Remaining (hours)", d.RemainingWork, "WorkItemRemaining");
        f.Completed = EffortBox("Completed (hours)", d.CompletedWork, "WorkItemCompleted");
        return f;
    }

    private static T Named<T>(T control, string id) where T : DependencyObject
    {
        AutomationProperties.SetAutomationId(control, id);
        return control;
    }

    private static ComboBox Combo(string header, List<string> items, string selected)
    {
        var combo = new ComboBox { Header = header, HorizontalAlignment = HorizontalAlignment.Stretch };
        AutomationProperties.SetAutomationId(combo, "WorkItem" + header.Replace(" ", ""));
        foreach (var item in items.Where(i => i.Length > 0).Distinct()) combo.Items.Add(item);
        if (!combo.Items.Contains(selected) && selected.Length > 0 && selected != "–") combo.Items.Insert(0, selected);
        combo.SelectedItem = selected;
        return combo;
    }

    private static TextBox LongBox(string header, string text, string id)
    {
        var box = new TextBox { Header = header, Text = text, AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, MinHeight = 96, MaxHeight = 260 };
        ScrollViewer.SetVerticalScrollBarVisibility(box, ScrollBarVisibility.Auto);
        AutomationProperties.SetAutomationId(box, id);
        return box;
    }

    private static NumberBox EffortBox(string header, double? value, string id)
    {
        var box = new NumberBox { Header = header, Value = value ?? double.NaN, Minimum = 0, SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Hidden, MinWidth = 120 };
        AutomationProperties.SetAutomationId(box, id);
        return box;
    }

    private async Task SaveAllAsync()
    {
        if (_detail is not { } d || _form is not { } f) return;
        if (Demo)
        {
            _actionError = "Demo data can't be changed.";
            Render();
            return;
        }
        if (DevOps is not { } service) return;

        static double? Hours(NumberBox box) => double.IsNaN(box.Value) ? null : box.Value;
        static string? Changed(TextBox? box, string start) => box == null || box.Text == start ? null : TaskDetailText.TextToHtml(box.Text);

        var edit = new WorkItemEdit
        {
            Title = f.Title.Text,
            State = f.State.SelectedItem as string,
            Type = f.Type.SelectedItem as string,
            Priority = f.Priority.SelectedIndex >= 0 ? f.Priority.SelectedIndex + 1 : null,
            AssignedToUniqueName = (f.Assignee.SelectedItem as ComboBoxItem)?.Tag as string ?? f.Assignee.Text,
            AreaPath = f.Area.SelectedItem as string,
            IterationPath = f.Iteration.SelectedItem as string,
            Tags = f.Tags.Text,
            DueDate = f.Due.Date?.Date,
            Description = Changed(f.Description, f.DescriptionStart),
            ReproSteps = Changed(f.Repro, f.ReproStart),
            AcceptanceCriteria = Changed(f.Acceptance, f.AcceptanceStart),
            OriginalEstimate = Hours(f.Original),
            RemainingWork = Hours(f.Remaining),
            CompletedWork = Hours(f.Completed),
        };

        var result = await service.SaveWorkItemAsync(d, edit);
        if (!result.Success)
        {
            _actionError = result.Error;
            Render();
            return;
        }

        _editing = false;
        _form = null;
        _actionError = null;
        await ReloadAsync();
    }

    private async Task QuickStateAsync(string state)
    {
        if (_detail is not { } d) return;
        if (Demo)
        {
            _actionError = "Demo data can't be changed.";
            Render();
            return;
        }
        if (DevOps is not { } service) return;
        var result = await service.SetWorkItemFieldAsync(d.Id, "System.State", state, "add");
        _actionError = result.Success ? null : result.Error;
        await ReloadAsync();
    }

    private async Task RemoveAsync()
    {
        if (_detail is not { } d) return;
        if (!await DetailUi.ConfirmAsync(XamlRoot, "Delete work item?", "This will set the work item state to Removed.", "Delete")) return;
        if (Demo)
        {
            _actionError = "Demo data can't be changed.";
            Render();
            return;
        }
        if (DevOps is not { } service) return;

        var result = await service.SetWorkItemFieldAsync(d.Id, "System.State", "Removed", "add");
        if (!result.Success)
        {
            _actionError = result.Error;
            Render();
            return;
        }
        RaiseUpdated();
        CloseRequested?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Re-read the item after an edit and tell the page its row changed.</summary>
    private async Task ReloadAsync()
    {
        if (_detail is not { } d || DevOps is not { } service) return;
        var fresh = await service.GetWorkItemDetailAsync(d.Id);
        if (fresh != null)
        {
            _detail = fresh;
            _titleText.Text = fresh.Title;
            var states = await SafeAsync(() => service.GetWorkItemTypeStatesAsync(fresh.Type, fresh.Project));
            if (states?.Count > 0) _states = states;
        }
        Render();
        RaiseUpdated();
    }

    // MARK: - Long text

    private void RenderLongText(string title, string? html, TextBox? editor, string? empty)
    {
        _body.Children.Add(DetailUi.Section(title));
        if (_editing && editor != null)
        {
            // The edit box carries its own header, which is this heading.
            editor.Header = null;
            AutomationProperties.SetName(editor, title);
            _body.Children.Add(DetailUi.Detach(editor));
            return;
        }
        if (string.IsNullOrWhiteSpace(html))
        {
            if (empty != null) _body.Children.Add(DetailUi.Muted(empty));
            return;
        }
        var viewer = new MarkdownView();
        viewer.Show(TaskDetailText.HtmlToText(html), 14);
        _body.Children.Add(viewer);
    }

    // MARK: - Development

    private void RenderDevelopment(WorkItemDetail d)
    {
        var link = new Button { Content = "Link to code" };
        AutomationProperties.SetAutomationId(link, "WorkItemLinkCode");
        link.Click += async (_, _) => await OpenLinkCodeAsync(d);
        _body.Children.Add(DetailUi.Section("Development", link));

        var artifacts = d.Relations.Where(r => r.Kind == WorkItemRelationKind.Artifact).ToList();
        if (artifacts.Count == 0)
        {
            _body.Children.Add(DetailUi.Muted("No linked commits, branches, or pull requests."));
            return;
        }

        foreach (var a in artifacts)
        {
            var row = new StackPanel { Spacing = 0 };
            row.Children.Add(DetailUi.Muted((a.Name ?? AzureDevOpsService.ArtifactKind(a.Url)).ToUpperInvariant()));
            var label = AzureDevOpsService.ArtifactLabel(a.Url);
            var web = Demo ? "" : DevOps?.ArtifactWebUrl(a.Url);
            row.Children.Add(string.IsNullOrEmpty(web) ? DetailUi.Body(label) : DetailUi.Link(label, () => DetailUi.OpenUrl(web)));
            if (!string.IsNullOrEmpty(a.Comment)) row.Children.Add(DetailUi.Muted(a.Comment));
            _body.Children.Add(row);
        }
    }

    private async Task OpenLinkCodeAsync(WorkItemDetail d)
    {
        if (!Demo && DevOps == null) return;
        var dialog = new LinkCodeDialog(Demo ? null : DevOps, d) { XamlRoot = XamlRoot };
        if (await dialog.ShowAsync() == ContentDialogResult.Primary) await ReloadAsync();
    }

    // MARK: - Relations

    private void RenderRelations(WorkItemDetail d)
    {
        var relations = d.Relations.Where(r => r.Kind is not (WorkItemRelationKind.Artifact or WorkItemRelationKind.Attachment)).ToList();
        if (relations.Count == 0) return;

        _body.Children.Add(DetailUi.Section($"Relations ({relations.Count})"));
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
            _body.Children.Add(heading);
            foreach (var r in group)
            {
                if (r.LinkedWorkItemId is not int id)
                {
                    _body.Children.Add(DetailUi.Body(r.Name ?? r.Url));
                    continue;
                }
                var info = kind == WorkItemRelationKind.Parent && _parent?.Id == id
                    ? $"{_parent.Title} · {_parent.State}"
                    : _linked.TryGetValue(id, out var w) ? $"{w.Title} · {w.State}"
                    + (w.ChangedDate is { } changed ? $" · {TaskDetailText.Relative(changed, DateTime.UtcNow)}" : "") : "";
                _body.Children.Add(DetailUi.Link($"#{id} {info}".Trim(), () => OpenWorkItem(id)));
            }
        }
    }

    /// <summary>Open a parent or related item in this pane.</summary>
    private async void OpenWorkItem(int id)
    {
        try
        {
            WorkItem? item = null;
            if (Demo) item = ProjectsDemoData.WorkItems(DateTime.UtcNow).FirstOrDefault(w => w.Id == id);
            else if (DevOps is { } service) item = await service.GetWorkItemAsync(id);
            if (item != null) Show(AzureDevOpsTaskProvider.MapToUnifiedTask(item));
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "[projects] Could not open work item {Id}", id);
        }
    }

    // MARK: - Discussion

    private void RenderAddComment(WorkItemDetail d)
    {
        _body.Children.Add(DetailUi.Section("Add Comment"));
        var box = _commentBox ??= BuildCommentBox();
        _body.Children.Add(DetailUi.Detach(box));

        var send = new Button { Content = "Send", HorizontalAlignment = HorizontalAlignment.Right, Style = DetailUi.Style("AccentButtonStyle") };
        AutomationProperties.SetAutomationId(send, "WorkItemCommentSend");
        send.Click += async (_, _) => await SubmitCommentAsync(d, send);
        box.KeyboardAccelerators.Clear();
        var accelerator = new Microsoft.UI.Xaml.Input.KeyboardAccelerator { Key = VirtualKey.Enter, Modifiers = VirtualKeyModifiers.Control };
        accelerator.Invoked += async (_, e) => { e.Handled = true; await SubmitCommentAsync(d, send); };
        box.KeyboardAccelerators.Add(accelerator);

        var footer = new Grid
        {
            ColumnDefinitions = { new() { Width = new GridLength(1, GridUnitType.Star) }, new() { Width = GridLength.Auto } },
            Children = { DetailUi.Muted("Ctrl+Enter to post"), send },
        };
        footer.Children[0].SetValue(VerticalAlignmentProperty, VerticalAlignment.Center);
        Grid.SetColumn(send, 1);
        _body.Children.Add(footer);
    }

    private static TextBox BuildCommentBox()
    {
        var box = new TextBox { AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, MinHeight = 72, MaxHeight = 200, PlaceholderText = "Write a comment" };
        ScrollViewer.SetVerticalScrollBarVisibility(box, ScrollBarVisibility.Auto);
        AutomationProperties.SetAutomationId(box, "WorkItemCommentBox");
        AutomationProperties.SetName(box, "Add comment");
        return box;
    }

    private async Task SubmitCommentAsync(WorkItemDetail d, Button send)
    {
        var text = _commentBox?.Text.Trim() ?? "";
        if (text.Length == 0) return;
        if (Demo)
        {
            _actionError = "Demo data can't be changed.";
            Render();
            return;
        }
        if (DevOps is not { } service) return;
        send.IsEnabled = false;
        var added = await service.AddDiscussionCommentAsync(d.Id, d.Project, TaskDetailText.MentionsToHtml(TaskDetailText.TextToHtml(text), _members));
        send.IsEnabled = true;
        if (added == null)
        {
            _actionError = "Could not post the comment.";
            Render();
            return;
        }
        _comments.Insert(0, added);
        _actionError = null;
        _commentBox!.Text = "";
        Render();
    }

    private void RenderComments(WorkItemDetail d)
    {
        _body.Children.Add(DetailUi.Section($"Comments ({_comments.Count})"));
        if (_comments.Count == 0)
        {
            _body.Children.Add(DetailUi.Muted("No comments yet."));
            return;
        }
        foreach (var c in _comments) _body.Children.Add(CommentCard(d, c));
    }

    private FrameworkElement CommentCard(WorkItemDetail d, WorkItemDiscussionComment c)
    {
        var body = new StackPanel { Spacing = 4 };
        var card = DetailUi.Card(body);
        AutomationProperties.SetName(card, $"Comment by {c.Author ?? "Unknown"}");

        var own = WorkItemDetailRules.IsOwnComment(c, s_me);
        var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 0 };
        if (c.Created is { } created)
        {
            var when = DetailUi.Muted(TaskDetailText.Relative(created, DateTime.UtcNow));
            when.VerticalAlignment = VerticalAlignment.Center;
            when.Margin = new Thickness(0, 0, 4, 0);
            actions.Children.Add(when);
        }
        actions.Children.Add(DetailUi.IconButton("\uE8C8", "Copy comment link", () => DetailUi.CopyText($"{d.WebUrl}#{c.Id}"), small: true));
        if (own)
        {
            actions.Children.Add(DetailUi.IconButton("\uE70F", "Edit comment", () => EditComment(d, c, body), small: true));
            actions.Children.Add(DetailUi.IconButton("\uE74D", "Delete comment", () => _ = DeleteCommentAsync(d, c), small: true));
        }
        var author = new TextBlock { Text = c.Author ?? "Unknown", Style = DetailUi.Style("BodyStrongTextBlockStyle"), VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
        var head = new Grid
        {
            ColumnSpacing = 8,
            ColumnDefinitions = { new() { Width = new GridLength(1, GridUnitType.Star) }, new() { Width = GridLength.Auto } },
            Children = { author, actions },
        };
        Grid.SetColumn(actions, 1);
        body.Children.Add(head);
        body.Children.Add(DetailUi.Body(TaskDetailText.HtmlToText(c.Text)));
        RecordAttachmentSections.Add(body, RecordAttachments.Discover(c.Text, AttachmentFilter), DownloadAttachment, heading: false);
        body.Children.Add(ReactionRow(d, c));
        return card;
    }

    private FrameworkElement ReactionRow(WorkItemDetail d, WorkItemDiscussionComment c)
    {
        var row = new ChipWrapPanel { Spacing = 4, LineSpacing = 4 };
        foreach (var r in c.Reactions)
        {
            var emoji = WorkItemDetailRules.Reactions.FirstOrDefault(x => x.Type == r.Type).Emoji;
            if (emoji == null) continue;
            var chip = new ToggleButton { Content = $"{emoji} {r.Count}", IsChecked = r.Engaged, Padding = new Thickness(8, 2, 8, 2) };
            AutomationProperties.SetName(chip, $"{r.Type} reaction, {r.Count}" + (r.Engaged ? ", yours" : ""));
            ToolTipService.SetToolTip(chip, r.Engaged ? "Remove your reaction" : "React");
            chip.Click += async (_, _) => await ReactAsync(d, c, r.Type, !r.Engaged);
            row.Children.Add(chip);
        }

        var add = new Button { Content = new FontIcon { Glyph = "\uE76E", FontSize = 14 }, Padding = new Thickness(8, 2, 8, 2) };
        AutomationProperties.SetName(add, "Add reaction");
        ToolTipService.SetToolTip(add, "Add reaction");
        var menu = new MenuFlyout();
        foreach (var (type, emoji) in WorkItemDetailRules.Reactions)
        {
            var item = new MenuFlyoutItem { Text = $"{emoji} {type}" };
            AutomationProperties.SetName(item, type);
            item.Click += async (_, _) => await ReactAsync(d, c, type, true);
            menu.Items.Add(item);
        }
        add.Flyout = menu;
        row.Children.Add(add);
        return row;
    }

    private async Task ReactAsync(WorkItemDetail d, WorkItemDiscussionComment c, string type, bool add)
    {
        if (Demo)
        {
            c.Reactions = WorkItemDetailRules.ApplyReaction(c.Reactions, type, add);
            Render();
            return;
        }
        if (DevOps is not { } service) return;
        if (!await service.SetCommentReactionAsync(d.Id, d.Project, c.Id, type, add))
        {
            _actionError = "Could not update the reaction.";
            Render();
            return;
        }
        c.Reactions = WorkItemDetailRules.ApplyReaction(c.Reactions, type, add);
        Render();
    }

    private void EditComment(WorkItemDetail d, WorkItemDiscussionComment c, StackPanel body)
    {
        var editor = new TextBox { Text = TaskDetailText.HtmlToText(c.Text), AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, MinHeight = 72 };
        AutomationProperties.SetName(editor, "Edit comment");
        var save = new Button { Content = "Save", Style = DetailUi.Style("AccentButtonStyle") };
        var cancel = new Button { Content = "Cancel" };
        cancel.Click += (_, _) => Render();
        save.Click += async (_, _) =>
        {
            if (editor.Text.Trim().Length == 0) return;
            if (Demo)
            {
                _actionError = "Demo data can't be changed.";
                Render();
                return;
            }
            if (DevOps is not { } service) return;
            var updated = await service.UpdateDiscussionCommentAsync(d.Id, d.Project, c.Id, TaskDetailText.MentionsToHtml(TaskDetailText.TextToHtml(editor.Text), _members));
            if (updated != null) c.Text = updated.Text; else _actionError = "Could not save the comment.";
            Render();
        };
        body.Children.Clear();
        body.Children.Add(editor);
        body.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right, Children = { cancel, save } });
        editor.Focus(FocusState.Programmatic);
    }

    private async Task DeleteCommentAsync(WorkItemDetail d, WorkItemDiscussionComment c)
    {
        if (!await DetailUi.ConfirmAsync(XamlRoot, "Delete comment?", "This cannot be undone.", "Delete")) return;
        if (Demo)
        {
            _actionError = "Demo data can't be changed.";
            Render();
            return;
        }
        if (DevOps is not { } service) return;
        if (await service.DeleteDiscussionCommentAsync(d.Id, d.Project, c.Id)) _comments.Remove(c);
        else _actionError = "Could not delete the comment.";
        Render();
    }

    // MARK: - Effort and dates

    private void RenderEffort(WorkItemDetail d)
    {
        _body.Children.Add(DetailUi.Section("Effort"));
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 20 };
        void Cell(string label, double? value, NumberBox? box)
        {
            if (_editing && box != null)
            {
                row.Children.Add(DetailUi.Detach(box));
                return;
            }
            var cell = new StackPanel { Children = { DetailUi.Muted(label), DetailUi.Body(value is { } v ? $"{v:0.#}h" : "–") } };
            row.Children.Add(cell);
        }
        Cell("Original", d.OriginalEstimate, _form?.Original);
        Cell("Remaining", d.RemainingWork, _form?.Remaining);
        Cell("Completed", d.CompletedWork, _form?.Completed);
        _body.Children.Add(row);
    }

    private void RenderDates(WorkItemDetail d)
    {
        _body.Children.Add(DetailUi.Section("Dates"));
        void Row(string label, DateTime? when, string? by)
        {
            if (when is not { } w) return;
            _body.Children.Add(DetailUi.Field(label, $"{w.ToLocalTime():yyyy-MM-dd HH:mm}" + (by != null ? $" by {by}" : "")));
        }
        Row("Created", d.Created, d.CreatedBy);
        Row("Changed", d.Changed, d.ChangedBy);
        Row("State Changed", d.StateChanged, null);
        Row("Resolved", d.Resolved, d.ResolvedBy);
        Row("Closed", d.Closed, d.ClosedBy);
    }
}
