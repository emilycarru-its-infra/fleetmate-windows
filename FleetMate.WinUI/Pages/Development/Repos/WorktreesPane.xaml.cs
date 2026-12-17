using System.ComponentModel;
using FleetMate.Core.Services.Repos;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.System;

namespace FleetMate.WinUI.Pages.Development.Repos;

/// <summary>
/// The selected repository's linked worktrees, below the repository list, as
/// in FleetMate for Mac: each one's branch, whether it has changes and how far
/// it is from its upstream or the default branch. Open, open a terminal there,
/// reveal in Explorer, create and remove. Removing one is checked first; one
/// with uncommitted or unpushed work, or not proved merged, is refused with
/// the reasons, never forced. Enter or a double-click opens a terminal there;
/// Delete asks to remove it.
/// </summary>
public sealed partial class WorktreesPane : UserControl
{
    private WorktreesModel? _model;
    private string? _rowsKey;

    public WorktreesPane()
    {
        InitializeComponent();
        RowMenus.Attach(WorktreeList, (item, _) => item is WorktreeRow row ? RowMenu(row) : null);
    }

    public void Attach(WorktreesModel model)
    {
        _model = model;
        model.PropertyChanged += OnModelChanged;
        Render();
    }

    private void OnModelChanged(object? sender, PropertyChangedEventArgs e) => DispatcherQueue.TryEnqueue(Render);

    private WorktreeRow? Selected => WorktreeList.SelectedItem as WorktreeRow;

    private void Render()
    {
        if (_model is not { } model) return;
        var rows = model.Items.Select(i => new WorktreeRow(i, model.CheckFor(i.Path))).ToList();
        var key = string.Join("\n", rows.Select(r => r.Key));
        if (key != _rowsKey)
        {
            // Keep the selection on the same worktree across a refresh.
            var selected = Selected?.Item.Path;
            _rowsKey = key;
            WorktreeList.ItemsSource = rows;
            WorktreeList.SelectedItem = rows.FirstOrDefault(r => r.Item.Path == selected);
        }
        SummaryText.Text = model.Summary;
        BusyRing.IsActive = model.IsBusy;
        var hasRepo = model.ClonePath != null;
        AddButton.IsEnabled = hasRepo && !model.IsBusy;
        ActionsButton.IsEnabled = hasRepo && !model.IsBusy;
        EmptyText.Text = model.ListProblem is { } problem ? "Could not list worktrees\n" + problem
            : hasRepo ? "No linked worktrees" : "Select a repository";
        EmptyText.Foreground = model.ListProblem != null ? RepoBrushes.Warning : RepoBrushes.Secondary;
        EmptyText.Visibility = DevelopmentUi.Show(rows.Count == 0);
    }

    // MARK: - Menus

    private void ActionsMenu_Opening(object sender, object e)
    {
        ActionsMenu.Items.Clear();
        if (_model is not { } model) return;
        ActionsMenu.Items.Add(RowMenus.Item("Check All", model.CheckAllAsync, model.Items.Count > 0, "\uE73E",
            "Check which worktrees are finished: merged, clean and left alone for three days"));
        ActionsMenu.Items.Add(RowMenus.Item("Clean Up…", CleanUpAsync, model.Removable.Count > 0, "\uE74D",
            "Remove every worktree Check All found finished"));
    }

    private MenuFlyout RowMenu(WorktreeRow row)
    {
        var menu = new MenuFlyout();
        var present = !row.Item.IsMissing;
        menu.Items.Add(RowMenus.Item("Open", () => Open(row), present, "\uE8DA", "Open the folder in Explorer"));
        menu.Items.Add(RowMenus.Item("Open in Terminal", () => OpenTerminalAsync(row), present, "\uE756"));
        menu.Items.Add(RowMenus.Item("Reveal in Explorer", () => RepoShell.Select(row.Item.Path), present, "\uE838"));
        menu.Items.Add(new MenuFlyoutSeparator());
        menu.Items.Add(RowMenus.Item("Copy Path", () => DevelopmentUi.Copy(row.Item.Path), glyph: "\uE8C8"));
        if (row.Item.Branch is { } branch) menu.Items.Add(RowMenus.Item("Copy Branch Name", () => DevelopmentUi.Copy(branch)));
        if (row.Check is { Keep.Count: > 0 } check) menu.Items.Add(RowMenus.Item("Copy Reasons", () => DevelopmentUi.Copy(check.Reasons)));
        menu.Items.Add(new MenuFlyoutSeparator());
        menu.Items.Add(RowMenus.Item("New Worktree…", () => AddAsync(), _model is { IsBusy: false }, "\uE710"));
        menu.Items.Add(RowMenus.Item("Remove…", () => RequestRemovalAsync(row), _model is { IsBusy: false }, "\uE74D",
            "Checked first: one with work that is not merged stays"));
        return menu;
    }

    private void WorktreeList_DoubleTapped(object sender, DoubleTappedRoutedEventArgs e)
    {
        if (Selected is { } row) _ = OpenTerminalAsync(row);
    }

    private void WorktreeList_KeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (Selected is not { } row) return;
        switch (e.Key)
        {
            case VirtualKey.Enter:
                e.Handled = true;
                _ = OpenTerminalAsync(row);
                break;
            case VirtualKey.Delete:
                e.Handled = true;
                _ = RequestRemovalAsync(row);
                break;
            case VirtualKey.C when Keys.Control:
                e.Handled = true;
                DevelopmentUi.Copy(row.Item.Path);
                break;
        }
    }

    // MARK: - Actions

    private static void Open(WorktreeRow row)
    {
        try { RepoShell.OpenWithDefaultApp(row.Item.Path); }
        catch (System.ComponentModel.Win32Exception) { RepoShell.Reveal(row.Item.Path); }
    }

    private async Task OpenTerminalAsync(WorktreeRow row)
    {
        if (_model == null || row.Item.IsMissing) return;
        if (await _model.FolderForTerminalAsync(row.Item.Path) is { } folder) RepoShell.OpenTerminal(folder);
    }

    /// <summary>
    /// Checks the one worktree first. Proved finished: one plain confirmation,
    /// Cancel the default. Anything else: it stays, and the dialog says why.
    /// </summary>
    private async Task RequestRemovalAsync(WorktreeRow row)
    {
        if (_model is not { } model || await model.RequestRemovalAsync(row.Item.Path) is not { } check) return;
        if (!check.IsRemovable)
        {
            await NotRemovedAsync(check);
            return;
        }
        var branch = check.Branch is { } name ? $"The branch {name} is kept." : "";
        var confirmed = await RepoDialogs.ConfirmAsync(XamlRoot, "Remove this worktree?",
            $"{RepoShell.Abbreviate(row.Item.Path)}\n\nIt is checked again first. The folder is deleted, not moved to the Recycle Bin. {branch}".Trim(),
            "Remove Worktree");
        if (confirmed) await model.RemoveAsync(new[] { check }, chosen: true);
    }

    private async Task CleanUpAsync()
    {
        if (_model is not { } model || model.Removable is not { Count: > 0 } removable) return;
        var shown = string.Join("\n", removable.Take(8).Select(c => RepoShell.Abbreviate(WorktreeRow.Native(c.Path))));
        var more = removable.Count > 8 ? $"\nand {removable.Count - 8} more" : "";
        var title = removable.Count == 1 ? "Remove this worktree?" : $"Remove {removable.Count} finished worktrees?";
        var action = removable.Count == 1 ? "Remove Worktree" : $"Remove {removable.Count} Worktrees";
        if (await RepoDialogs.ConfirmAsync(XamlRoot, title,
                shown + more + "\n\nEach is checked again first. The folders are deleted, not moved to the Recycle Bin. Branches are kept.", action))
            await model.RemoveAsync(removable, chosen: false);
    }

    /// <summary>Why a worktree stayed: the reasons, one a line, and a way to look at it.</summary>
    private async Task NotRemovedAsync(WorktreeRemovalCheck check)
    {
        if (XamlRoot == null) return;
        var panel = new StackPanel { Spacing = 8, MaxWidth = 460 };
        panel.Children.Add(new TextBlock
        {
            Text = RepoShell.Abbreviate(WorktreeRow.Native(check.Path)),
            Foreground = RepoBrushes.Secondary,
            Style = (Style)Application.Current.Resources["CaptionTextBlockStyle"],
            TextWrapping = TextWrapping.Wrap,
            IsTextSelectionEnabled = true,
        });
        foreach (var finding in check.Keep)
            panel.Children.Add(new TextBlock { Text = "•  " + finding.Detail, TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true });
        var dialog = new ContentDialog
        {
            XamlRoot = XamlRoot,
            Title = "This worktree was not removed",
            Content = panel,
            CloseButtonText = "OK",
            SecondaryButtonText = "Reveal in Explorer",
            DefaultButton = ContentDialogButton.Close,
            Style = (Style)Application.Current.Resources["DefaultContentDialogStyle"],
        };
        if (XamlRoot.Content is FrameworkElement shell) dialog.RequestedTheme = shell.ActualTheme;
        try
        {
            if (await dialog.ShowAsync() == ContentDialogResult.Secondary) RepoShell.Select(WorktreeRow.Native(check.Path));
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.Runtime.InteropServices.COMException)
        {
            // Another dialog is open; the reasons stay in Copy Reasons.
        }
    }

    private void AddButton_Click(object sender, RoutedEventArgs e) => _ = AddAsync();

    /// <summary>Asks for a branch, where it starts and where the worktree goes; problems show in the dialog, which stays open.</summary>
    private async Task AddAsync()
    {
        if (_model is not { ClonePath: { } clone } model || XamlRoot == null) return;
        var branch = new TextBox { Header = "New branch", PlaceholderText = "feature/name" };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetAutomationId(branch, "NewWorktreeBranch");
        var start = new TextBox { Header = "Start from", Text = await model.DefaultStartPointAsync() };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetAutomationId(start, "NewWorktreeStart");
        string? chosenParent = null;
        var location = new TextBlock { TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
        var choose = new Button { Content = "Choose…" };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetAutomationId(choose, "NewWorktreeChoose");
        ToolTipService.SetToolTip(choose, "Choose the folder the worktree goes in");
        var problem = new TextBlock { TextWrapping = TextWrapping.Wrap, Foreground = RepoBrushes.Warning, IsTextSelectionEnabled = true, Visibility = Visibility.Collapsed };

        string Name() => branch.Text.Trim().Replace('/', '-').Replace('\\', '-');
        string? Path() => branch.Text.Trim().Length == 0 ? null
            : chosenParent != null ? System.IO.Path.Combine(chosenParent, Name()) : model.DefaultLocation(branch.Text);
        void Update()
        {
            var path = Path();
            location.Text = path == null ? "Type a branch name" : RepoShell.Abbreviate(path);
            ToolTipService.SetToolTip(location, path);
        }
        branch.TextChanged += (_, _) => Update();
        choose.Click += (_, _) =>
        {
            var picked = RepoFolderPicker.Pick("Choose where the worktree goes", multiple: false, chosenParent ?? clone);
            if (picked.Count > 0) chosenParent = picked[0];
            Update();
        };
        Update();

        var where = new Grid { ColumnSpacing = 8 };
        where.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        where.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Grid.SetColumn(choose, 1);
        where.Children.Add(location);
        where.Children.Add(choose);
        var panel = new StackPanel { Spacing = 10, Width = 420 };
        panel.Children.Add(branch);
        panel.Children.Add(start);
        panel.Children.Add(new TextBlock { Text = "Location", Style = (Style)Application.Current.Resources["CaptionTextBlockStyle"] });
        panel.Children.Add(where);
        panel.Children.Add(problem);

        var dialog = new ContentDialog
        {
            XamlRoot = XamlRoot,
            Title = "New Worktree",
            Content = panel,
            PrimaryButtonText = "Create",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Primary,
            Style = (Style)Application.Current.Resources["DefaultContentDialogStyle"],
        };
        if (XamlRoot.Content is FrameworkElement shell) dialog.RequestedTheme = shell.ActualTheme;
        void Validate() => dialog.IsPrimaryButtonEnabled = branch.Text.Trim().Length > 0 && start.Text.Trim().Length > 0;
        branch.TextChanged += (_, _) => Validate();
        start.TextChanged += (_, _) => Validate();
        Validate();
        dialog.PrimaryButtonClick += async (_, args) =>
        {
            var deferral = args.GetDeferral();
            try
            {
                var path = Path();
                var failure = path == null ? "Type a branch name." : await model.AddAsync(path, branch.Text, start.Text);
                if (failure != null)
                {
                    problem.Text = failure;
                    problem.Visibility = Visibility.Visible;
                    args.Cancel = true;
                }
                else if (model.Items.FirstOrDefault(i => string.Equals(i.Path, path, StringComparison.OrdinalIgnoreCase)) is { } added)
                {
                    DispatcherQueue.TryEnqueue(() => WorktreeList.SelectedItem = (WorktreeList.ItemsSource as List<WorktreeRow>)?.FirstOrDefault(r => r.Item == added));
                }
            }
            finally
            {
                deferral.Complete();
            }
        };
        dialog.Opened += (_, _) => branch.Focus(FocusState.Programmatic);
        try
        {
            await dialog.ShowAsync();
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.Runtime.InteropServices.COMException)
        {
        }
    }

    // MARK: - QA capture

    /// <summary>For the capture: Check All, then the first worktree selected.</summary>
    public async Task ShowForCaptureAsync()
    {
        if (_model is not { } model) return;
        await model.RefreshAsync();
        await model.CheckAllAsync();
        Render();
        if (WorktreeList.ItemsSource is List<WorktreeRow> { Count: > 0 } rows) WorktreeList.SelectedItem = rows[0];
    }
}

/// <summary>One linked worktree in the pane: branch, then its state or what Check All found.</summary>
public sealed record WorktreeRow(WorktreeItem Item, WorktreeRemovalCheck? Check)
{
    public static string Native(string path) => path.Replace('/', '\\');

    public string Title => Item.Title;

    /// <summary>Mac's wording: Finished, Review: why, or the reason it stays.</summary>
    public string StatusText => Item.IsMissing || Check == null ? Item.StatusText : Check.Result switch
    {
        WorktreeRemovalCheck.Outcome.Remove => "Finished",
        WorktreeRemovalCheck.Outcome.Review => "Review: " + (Check.MainFinding?.Detail ?? "not sure"),
        _ => Check.MainFinding?.Detail ?? "Keep",
    };

    public string StatusGlyph => Item.IsMissing || Item.StatusError != null ? "\uE7BA" : Check?.Result switch
    {
        WorktreeRemovalCheck.Outcome.Remove => "\uE73E",
        WorktreeRemovalCheck.Outcome.Review => "\uE7B3",
        WorktreeRemovalCheck.Outcome.Keep => Check.MainFinding?.Reason == WorktreeRemovalCheck.Reason.RecentlyUsed ? "\uE823" : "\uE72E",
        _ => Item.Worktree.IsLocked ? "\uE72E" : "\uE8AB",
    };

    public Brush StatusBrush => Item.IsMissing || Item.StatusError != null ? RepoBrushes.Warning
        : Check?.Result == WorktreeRemovalCheck.Outcome.Remove ? RepoBrushes.Success : RepoBrushes.Secondary;

    public string Tooltip
    {
        get
        {
            var lines = new List<string> { RepoShell.Abbreviate(Item.Path) };
            if (Item.SyncDescription.Length > 0) lines.Add(Item.SyncDescription);
            if (Item.StatusError != null) lines.Add(Item.StatusError);
            if (Check is { Keep.Count: > 0 }) lines.Add(Check.Reasons);
            return string.Join("\n", lines);
        }
    }

    /// <summary>What decides whether the list is rebuilt.</summary>
    public string Key => $"{Item}|{Check?.Result}|{Check?.Reasons}";

    public override string ToString() => $"{Title}, {StatusText}, {Item.FolderName}";
}
