using FleetMate.Core.Links;
using FleetMate.Core.Models.Projects;
using FleetMate.Core.Services.Projects;
using FleetMate.Core.Shared;
using FleetMate.WinUI.Pages.Projects.Detail;
using FleetMate.WinUI.Shell;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Serilog;
using Windows.ApplicationModel.DataTransfer;

namespace FleetMate.WinUI.Pages.Projects;

/// <summary>
/// The card menu shared by board cards, Mine and Recent rows and query rows
/// (macOS taskContextMenu): Open in Browser, Copy Link and Copy ID for
/// everything; for Azure DevOps work items, State, Priority, Assign To, Area,
/// Iteration, Type, Reschedule, Create Branch and Create New Alike. Option
/// lists load once per project, the first time the menu opens for it. And
/// the New menu, whose items show only when this setup can create them.
/// </summary>
public sealed partial class ProjectsPage
{
    private sealed class MenuOptions
    {
        public List<DevOpsMember>? Members;
        public List<string>? Areas;
        public List<string>? Iterations;
        public List<string>? Types;
        public List<DevOpsRepository>? Repositories;
        public readonly Dictionary<string, List<string>> States = new(StringComparer.OrdinalIgnoreCase);
    }

    private readonly Dictionary<string, MenuOptions> _menuOptions = new(StringComparer.OrdinalIgnoreCase);

    private MenuOptions OptionsFor(string project)
    {
        if (!_menuOptions.TryGetValue(project, out var options)) _menuOptions[project] = options = new MenuOptions();
        return options;
    }

    private static string ProjectOf(UnifiedTask task) => TaskBoard.Meta(task, "project");

    private void Card_ContextRequested(UIElement sender, ContextRequestedEventArgs args)
    {
        if ((sender as FrameworkElement)?.Tag is not TaskCardItem card) return;
        args.Handled = true;
        ShowTaskMenu(card.Task, (FrameworkElement)sender, args.TryGetPosition(sender, out var at) ? at : null);
    }

    private void ShowTaskMenu(UnifiedTask task, FrameworkElement target, Windows.Foundation.Point? at)
    {
        var menu = BuildTaskMenu(task, target);
        if (at is { } point) menu.ShowAt(target, new FlyoutShowOptions { Position = point });
        else menu.ShowAt(target);
    }

    /// <summary>
    /// The card menu: <see cref="TaskMenuPlan"/> says which items and in which
    /// order (the Mac's work item menu); this gives each its action.
    /// </summary>
    internal MenuFlyout BuildTaskMenu(UnifiedTask task, FrameworkElement? anchor = null)
    {
        var menu = new MenuFlyout();
        var devOps = task.Provider == "azdevops" && int.TryParse(task.Id, out _);
        var typeName = TaskCardText.TypeName(task);
        var known = devOps && OptionsFor(ProjectOf(task)).States.TryGetValue(typeName, out var loaded) ? loaded : null;
        var plan = TaskMenuPlan.Build(task, known == null ? null : WorkItemDetailRules.QuickStatesFor(known, TaskBoard.Meta(task, "state")));
        var dynamic = new List<(MenuFlyoutSubItem Sub, string Key)>();

        foreach (var entry in plan)
        {
            if (entry.Command == TaskMenuCommand.SendToAgent)
                foreach (var item in AgentHandOff.MenuItems(() => [AgentContexts.WorkItem(task)], anchor)) menu.Items.Add(item);
            else menu.Items.Add(MenuItemFor(entry, task, anchor, dynamic));
        }

        if (dynamic.Count > 0 && task.Provider == "azdevops" && int.TryParse(task.Id, out var id))
        {
            foreach (var (sub, _) in dynamic) sub.Items.Add(new MenuFlyoutItem { Text = "Loading…", IsEnabled = false });
            menu.Opening += async (_, _) =>
            {
                foreach (var (sub, key) in dynamic) await FillAsync(sub, key, task, id);
            };
        }
        return menu;
    }

    private MenuFlyoutItemBase MenuItemFor(TaskMenuEntry entry, UnifiedTask task, FrameworkElement? anchor, List<(MenuFlyoutSubItem, string)> dynamic)
    {
        if (entry.IsSeparator) return new MenuFlyoutSeparator();
        var id = int.TryParse(task.Id, out var parsed) ? parsed : 0;
        switch (entry.Command)
        {
            case TaskMenuCommand.SetPriority:
            {
                var sub = Sub(entry.Text, "");
                foreach (var p in TaskBoard.Priorities.Where(p => p.Key > 0))
                    sub.Items.Add(Pick(p.Label, task.Priority == p.Key, () => _ = SetPriorityAsync(task, p.Key)));
                return sub;
            }
            case TaskMenuCommand.SetState: return Dynamic(entry, "state");
            case TaskMenuCommand.SetType: return Dynamic(entry, "type");
            case TaskMenuCommand.SetArea: return Dynamic(entry, "area");
            case TaskMenuCommand.SetPlan: return Dynamic(entry, "iteration");
            case TaskMenuCommand.AssignTo: return Dynamic(entry, "assign");
            case TaskMenuCommand.CreateBranch when entry.IsSubmenu: return Dynamic(entry, "branch");
            case TaskMenuCommand.Reschedule:
            {
                var sub = Sub(entry.Text, "");
                foreach (var child in entry.Children ?? [])
                    sub.Items.Add(child.IsSeparator ? new MenuFlyoutSeparator()
                        : Item(child.Text, null, () => _ = RescheduleAsync(task, id, child.Argument ?? ""), child.Enabled));
                return sub;
            }
        }
        return Item(entry.Text, null, () => Perform(entry, task, anchor), entry.Enabled);

        MenuFlyoutSubItem Dynamic(TaskMenuEntry e, string key)
        {
            var sub = Sub(e.Text, "");
            dynamic.Add((sub, key));
            return sub;
        }
    }

    /// <summary>Everything a plain menu item does. An agent item stands for the two the hand-off adds.</summary>
    private void Perform(TaskMenuEntry entry, UnifiedTask task, FrameworkElement? anchor)
    {
        switch (entry.Command)
        {
            case TaskMenuCommand.Open: _ = ShowLightboxAsync(task, anchor); break;
            case TaskMenuCommand.OpenInBrowser: if (task.ExternalUrl is { Length: > 0 } url) ExternalBrowser.Open(url); break;
            case TaskMenuCommand.CopyTitleAndLink: DetailUi.CopyTitleAndLink(task.Title, task.ExternalUrl); break;
            case TaskMenuCommand.CopyLink: Copy(task.ExternalUrl); break;
            case TaskMenuCommand.CopyReference: Copy(TaskMenuPlan.Reference(task)); break;
            case TaskMenuCommand.Complete:
            case TaskMenuCommand.Reactivate:
            case TaskMenuCommand.Reopen when task.Provider == "azdevops":
            case TaskMenuCommand.CloseAs when task.Provider == "azdevops":
                _ = SetStateAsync(task, entry.Argument ?? ""); break;
            case TaskMenuCommand.CloseAs: _ = SetIssueStateAsync(task, "closed", entry.Argument); break;
            case TaskMenuCommand.Reopen: _ = SetIssueStateAsync(task, "open", null); break;
            case TaskMenuCommand.CreateNewAlike when task.Provider == "azdevops": _ = ShowCreateWorkItemAsync(WorkItemPrefill.FromTask(task)); break;
            case TaskMenuCommand.CreateNewAlike: _ = ShowCreateIssueAsync(IssuePrefill.FromTask(task)); break;
            case TaskMenuCommand.CreateBranch: _ = CreateIssueBranchAsync(task); break;
            case TaskMenuCommand.Lock: _ = SetLockedAsync(task, true); break;
            case TaskMenuCommand.Unlock: _ = SetLockedAsync(task, false); break;
            case TaskMenuCommand.Delete: _ = DeleteAsync(task); break;
        }
    }

    /// <summary>Fill a submenu from the project's option lists; the current value shows checked and does nothing.</summary>
    private async Task FillAsync(MenuFlyoutSubItem sub, string key, UnifiedTask task, int id)
    {
        try
        {
            var entries = await EntriesAsync(key, task);
            sub.Items.Clear();
            if (entries.Count == 0)
            {
                sub.Items.Add(new MenuFlyoutItem { Text = _services.DemoMode ? "Not in demo mode" : "Nothing to choose", IsEnabled = false });
                return;
            }
            foreach (var (header, value, current) in entries)
                sub.Items.Add(key == "branch"
                    ? Item(header, null, () => _ = CreateBranchAsync(task, id, value))
                    : Pick(header, current, () => ApplyAsync(task, id, key, value)));
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "[projects] Could not load the {Key} menu", key);
            sub.Items.Clear();
            sub.Items.Add(new MenuFlyoutItem { Text = "Could not load", IsEnabled = false });
        }
    }

    private async Task<List<(string Header, string Value, bool Current)>> EntriesAsync(string key, UnifiedTask task)
    {
        var entries = new List<(string, string, bool)>();
        if (_services.DevOpsService is not { } devOps) return entries;
        var project = ProjectOf(task);
        var options = OptionsFor(project);
        var p = string.IsNullOrEmpty(project) ? null : project;
        var typeName = TaskCardText.TypeName(task);
        switch (key)
        {
            case "state":
                if (!options.States.TryGetValue(typeName, out var states))
                    options.States[typeName] = states = await devOps.GetWorkItemTypeStatesAsync(typeName, p);
                if (states.Count == 0) states = new() { "New", "Active", "Resolved", "Closed" };
                var current = TaskBoard.Meta(task, "state");
                entries.AddRange(states.Select(s => (s, s, string.Equals(s, current, StringComparison.OrdinalIgnoreCase))));
                break;
            case "assign":
                options.Members ??= await devOps.GetTeamMembersAsync(p);
                var assigned = TaskBoard.Meta(task, "assignedToUniqueName");
                entries.Add(("Unassigned", "", assigned.Length == 0));
                entries.AddRange(options.Members.Select(m => (m.DisplayName, m.UniqueName,
                    string.Equals(m.UniqueName, assigned, StringComparison.OrdinalIgnoreCase))));
                break;
            case "area":
                options.Areas ??= await devOps.GetAreaPathsAsync(p);
                entries.AddRange(options.Areas.Select(a => (a, a, a == TaskCardText.AreaPath(task))));
                break;
            case "iteration":
                options.Iterations ??= await devOps.GetIterationPathsAsync(p);
                var iteration = TaskBoard.Meta(task, "iterationPath");
                entries.AddRange(options.Iterations.Select(i => (i, i, i == iteration)));
                break;
            case "type":
                options.Types ??= await devOps.GetWorkItemTypeNamesAsync(p);
                entries.AddRange(options.Types.Select(t => (t, t, t == typeName)));
                break;
            case "branch":
                options.Repositories ??= await devOps.GetRepositoriesAsync(p);
                entries.AddRange(options.Repositories.Select(r => (r.Name, r.Id, false)));
                break;
        }
        return entries;
    }

    private async void ApplyAsync(UnifiedTask task, int id, string key, string value)
    {
        if (_services.DemoMode || _services.DevOpsService is not { } devOps)
        {
            ShowAction("Demo data can't be changed.", InfoBarSeverity.Informational);
            return;
        }
        var result = key switch
        {
            "state" => await devOps.SetWorkItemFieldAsync(id, "System.State", value, "add"),
            "assign" => await devOps.SetWorkItemFieldAsync(id, "System.AssignedTo", value),
            "area" => await devOps.SetWorkItemFieldAsync(id, "System.AreaPath", value),
            "iteration" => await devOps.SetWorkItemFieldAsync(id, "System.IterationPath", value),
            "type" => await devOps.SetWorkItemFieldAsync(id, "System.WorkItemType", value, "add"),
            _ => PullRequestActionResult.Failed($"Unknown menu action {key}"),
        };
        if (!result.Success)
        {
            ShowAction($"Could not update #{id}: {result.Error}", InfoBarSeverity.Warning);
            return;
        }
        await _services.RefreshProjectTaskAsync(task);
        ViewModel.Rebuild();
    }

    private async Task SetPriorityAsync(UnifiedTask task, int priority)
    {
        if (_services.DemoMode)
        {
            ShowAction("Demo data can't be changed.", InfoBarSeverity.Informational);
            return;
        }
        if (!await _services.UpdateProjectTaskAsync(task, new UpdateWorkItemRequest { Priority = priority }))
            ShowAction($"Azure DevOps did not accept the priority for #{task.Id}.", InfoBarSeverity.Warning);
        else ViewModel.Rebuild();
    }

    private async Task RescheduleAsync(UnifiedTask task, int id, string choice)
    {
        if (_services.DemoMode || _services.DevOpsService is not { } devOps)
        {
            ShowAction("Demo data can't be changed.", InfoBarSeverity.Informational);
            return;
        }
        var result = choice == "clear"
            ? await devOps.SetWorkItemFieldAsync(id, "Microsoft.VSTS.Scheduling.DueDate", null, "remove")
            : await devOps.SetWorkItemFieldAsync(id, "Microsoft.VSTS.Scheduling.DueDate",
                TaskBoard.RescheduleDate(choice, DateTime.Today).ToString("yyyy-MM-dd"));
        if (!result.Success)
        {
            ShowAction($"Could not reschedule #{id}: {result.Error}", InfoBarSeverity.Warning);
            return;
        }
        await _services.RefreshProjectTaskAsync(task);
        ViewModel.Rebuild();
    }

    private async Task SetStateAsync(UnifiedTask task, string state)
    {
        if (state.Length == 0 || !int.TryParse(task.Id, out var id)) return;
        ApplyAsync(task, id, "state", state);
        await Task.CompletedTask;
    }

    private GitHubProjectsService GitHub() => new(_services.Config.GitHubProviderOrDefault());

    private bool DemoRefused()
    {
        if (!_services.DemoMode) return false;
        ShowAction("Demo data can't be changed.", InfoBarSeverity.Informational);
        return true;
    }

    private async Task SetIssueStateAsync(UnifiedTask task, string state, string? reason)
    {
        if (DemoRefused() || TaskMenuPlan.IssueOf(task) is not { } issue) return;
        try
        {
            using var service = GitHub();
            await service.UpdateIssueAsync(issue.Owner, issue.Repo, issue.Number, state: state, stateReason: reason);
            await LoadAsync(force: true);
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "[projects] Could not change the state of {Repo}#{Number}", issue.Repo, issue.Number);
            ShowAction($"Could not update #{issue.Number}: {ex.Message}", InfoBarSeverity.Warning);
        }
    }

    private async Task SetLockedAsync(UnifiedTask task, bool locked)
    {
        if (DemoRefused() || TaskMenuPlan.IssueOf(task) is not { } issue) return;
        try
        {
            using var service = GitHub();
            if (locked) await service.LockIssueAsync(issue.Owner, issue.Repo, issue.Number);
            else await service.UnlockIssueAsync(issue.Owner, issue.Repo, issue.Number);
            task.Metadata["locked"] = locked ? "true" : "false";
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "[projects] Could not change the lock on {Repo}#{Number}", issue.Repo, issue.Number);
            ShowAction($"Could not {(locked ? "lock" : "unlock")} #{issue.Number}: {ex.Message}", InfoBarSeverity.Warning);
        }
    }

    /// <summary>Delete asks first. A work item moves to Removed; an issue is deleted outright.</summary>
    private async Task DeleteAsync(UnifiedTask task)
    {
        var devOps = task.Provider == "azdevops";
        var message = devOps ? "This will set the work item state to Removed." : $"Permanently delete #{task.Id}? This cannot be undone.";
        if (!await DetailUi.ConfirmAsync(XamlRoot, devOps ? "Delete work item?" : "Delete issue?", message, "Delete")) return;
        if (DemoRefused()) return;
        try
        {
            if (devOps)
            {
                if (_services.DevOpsService is not { } service || !int.TryParse(task.Id, out var id)) return;
                var result = await service.SetWorkItemFieldAsync(id, "System.State", "Removed", "add");
                if (!result.Success)
                {
                    ShowAction($"Could not delete #{id}: {result.Error}", InfoBarSeverity.Warning);
                    return;
                }
            }
            else if (TaskMenuPlan.IssueOf(task) is { } issue)
            {
                using var service = GitHub();
                var detail = await service.GetIssueDetailAsync(issue.Owner, issue.Repo, issue.Number);
                await service.DeleteIssueAsync(detail.NodeId);
            }
            else return;
            if (_selected is { } open && open.Provider == task.Provider && open.Id == task.Id) CloseDetail();
            await LoadAsync(force: true);
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "[projects] Could not delete {Provider} {Id}", task.Provider, task.Id);
            ShowAction($"Could not delete #{task.Id}: {ex.Message}", InfoBarSeverity.Warning);
        }
    }

    /// <summary>Create Branch on an issue: name it, and make it in the issue's repository linked to the issue.</summary>
    private async Task CreateIssueBranchAsync(UnifiedTask task)
    {
        if (TaskMenuPlan.IssueOf(task) is not { } issue) return;
        var name = new TextBox { Header = "Branch name", Text = WorkBranchName.Suggest(issue.Number, task.Title), SelectionStart = 0 };
        var from = new TextBox { Header = "From branch", PlaceholderText = "Default branch" };
        AutomationProperties.SetAutomationId(name, "ProjectsBranchName");
        AutomationProperties.SetAutomationId(from, "ProjectsBranchFrom");
        var dialog = new ContentDialog
        {
            XamlRoot = XamlRoot,
            Title = "Create Branch",
            Content = new StackPanel { Spacing = 12, MinWidth = 360, Children = { new TextBlock { Text = $"{issue.Owner}/{issue.Repo}", Style = (Style)Application.Current.Resources["CaptionTextBlockStyle"] }, name, from } },
            PrimaryButtonText = "Create",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Primary,
        };
        name.TextChanged += (_, _) => dialog.IsPrimaryButtonEnabled = name.Text.Trim().Length > 0;
        if (await dialog.ShowAsync() != ContentDialogResult.Primary || DemoRefused()) return;
        try
        {
            using var service = GitHub();
            var detail = await service.GetIssueDetailAsync(issue.Owner, issue.Repo, issue.Number);
            await service.CreateLinkedBranchAsync(issue.Owner, issue.Repo, detail.NodeId, name.Text.Trim(), from.Text.Trim());
            ShowAction($"Created {name.Text.Trim()} in {issue.Repo} and linked it to #{issue.Number}.", InfoBarSeverity.Success);
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "[projects] Could not create the branch for {Repo}#{Number}", issue.Repo, issue.Number);
            ShowAction($"Could not create the branch: {ex.Message}", InfoBarSeverity.Warning);
        }
    }

    private async Task CreateBranchAsync(UnifiedTask task, int id, string repoId)
    {
        var repo = OptionsFor(ProjectOf(task)).Repositories?.FirstOrDefault(r => r.Id == repoId);
        if (repo == null || _services.DevOpsService is not { } devOps) return;
        var result = await devOps.CreateBranchForWorkItemAsync(repo, id, task.Title);
        if (result.Success)
            ShowAction($"Created {AzureDevOpsService.BranchNameFor(id, task.Title)} in {repo.Name} and linked it to #{id}.", InfoBarSeverity.Success);
        else
            ShowAction($"Could not create the branch: {result.Error}", InfoBarSeverity.Warning);
    }

    private static void Copy(string? text)
    {
        if (string.IsNullOrEmpty(text)) return;
        var package = new DataPackage();
        package.SetText(text);
        Clipboard.SetContent(package);
    }

    private static MenuFlyoutItem Item(string text, string? glyph, Action action, bool enabled = true)
    {
        var item = new MenuFlyoutItem { Text = text, IsEnabled = enabled };
        if (glyph != null) item.Icon = new FontIcon { Glyph = glyph };
        item.Click += (_, _) => action();
        return item;
    }

    private static MenuFlyoutSubItem Sub(string text, string glyph) => new() { Text = text, Icon = new FontIcon { Glyph = glyph } };

    private static ToggleMenuFlyoutItem Pick(string text, bool current, Action action)
    {
        var item = new ToggleMenuFlyoutItem { Text = text, IsChecked = current, IsEnabled = !current };
        item.Click += (_, _) => action();
        return item;
    }

    // MARK: - New

    private void NewMenu_Opening(object sender, object e)
    {
        NewWorkItemMenu.Visibility = ProjectsViewModel.Show(_services.CanCreateWorkItem);
        NewIssueMenu.Visibility = ProjectsViewModel.Show(_services.CanCreateGitHubItem);
        NewProjectMenu.IsEnabled = _services.CanCreateGitHubItem;
    }

    private async void NewWorkItem_Click(object sender, RoutedEventArgs e) => await ShowCreateWorkItemAsync(null);

    private async Task ShowCreateWorkItemAsync(WorkItemPrefill? prefill)
    {
        if (_services.DemoMode || _services.DevOpsService is not { } devOps)
        {
            ShowAction(_services.DemoMode ? "Demo data can't be changed." : "Azure DevOps is not configured.", InfoBarSeverity.Informational);
            return;
        }
        var dialog = new CreateWorkItemDialog(devOps, prefill) { XamlRoot = XamlRoot };
        if (await dialog.ShowAsync() == ContentDialogResult.Primary)
        {
            ShowAction($"Created #{dialog.Created?.Id} {dialog.Created?.Title}.", InfoBarSeverity.Success);
            await LoadAsync(force: true);
        }
    }

    private async void NewIssue_Click(object sender, RoutedEventArgs e) => await ShowCreateIssueAsync(null);

    private async Task ShowCreateIssueAsync(IssuePrefill? prefill)
    {
        if (DemoRefused()) return;
        var dialog = new CreateIssueDialog(_services.Config.GitHubProviderOrDefault(), _services.GitHubProjectId, _services.GitHubProjectStatus, prefill)
        {
            XamlRoot = XamlRoot,
        };
        if (await dialog.ShowAsync() == ContentDialogResult.Primary)
        {
            ShowAction("Created the issue.", InfoBarSeverity.Success);
            await LoadAsync(force: true);
        }
    }

    private async void NewProject_Click(object sender, RoutedEventArgs e)
    {
        if (_services.DemoMode)
        {
            ShowAction("Demo data can't be changed.", InfoBarSeverity.Informational);
            return;
        }
        var service = new GitHubProjectsService(_services.Config.GitHubProviderOrDefault());
        if (!await service.AuthenticateAsync())
        {
            ShowAction("GitHub authentication failed.", InfoBarSeverity.Warning);
            return;
        }
        var dialog = new CreateProjectDialog(service, _services.Config) { XamlRoot = XamlRoot };
        if (await dialog.ShowAsync() == ContentDialogResult.Primary)
        {
            ShowAction("Created the project.", InfoBarSeverity.Success);
            await LoadAsync(force: true);
        }
    }
}
