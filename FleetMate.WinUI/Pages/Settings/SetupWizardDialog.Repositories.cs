using FleetMate.Core.Config;
using FleetMate.Core.Services.Repos;
using FleetMate.WinUI.Pages.Development.Repos;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Serilog;

namespace FleetMate.WinUI.Pages.Settings;

/// <summary>
/// The Repositories step: "Where do you keep your code?" The folders start as
/// the ones already chosen, or on a first run the usual places that exist on
/// this PC. Every clone found in them is listed the way the Repos sidebar
/// groups them, all selected, and any can be left out. Catalog repositories not
/// on this PC can be picked for cloning, none by default. Finish watches the
/// folders, tracks the selected clones, records the rest as untracked so they
/// are never picked up behind the person's back, and clones in the background.
/// The state and the save are <see cref="RepoSetupSelection"/>'s. Demo mode works on fictional repositories and saves nothing.
/// </summary>
internal sealed partial class SetupWizardDialog
{
    private RepoSetupSelection? _repo;
    private StackPanel? _repoContent;
    private static Task<RepoManager>? _demoRepos;

    private UIElement RepositoriesStep()
    {
        var panel = Heading("Where do you keep your code?",
            "Pick the folders that hold your git clones. FleetMate tracks every clone in them and keeps watching for new ones.");
        if (_repo == null && !_demo) _repo = new RepoSetupSelection(new RepoManager());
        if (_repo == null)
        {
            _ = PrepareDemoRepositoriesAsync();
            var busy = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Margin = new Thickness(0, 8, 0, 0) };
            busy.Children.Add(new ProgressRing { IsActive = true, Width = 16, Height = 16 });
            busy.Children.Add(Caption("Preparing sample repositories…"));
            panel.Children.Add(busy);
            return panel;
        }
        var firstTime = _repo.Roots == null;
        _repo.Load();
        _repoContent = new StackPanel { Spacing = 4 };
        panel.Children.Add(_repoContent);
        if (firstTime) _ = ScanRepositoriesAsync();
        RenderRepositories();
        return panel;
    }

    /// <summary>Fictional repositories in their own folder, built once, so the step shows the same thing every run.</summary>
    private async Task PrepareDemoRepositoriesAsync()
    {
        _demoRepos ??= RepoDemoFixture.CreateAsync(RepoDemoFixture.DefaultFolder + "-Setup");
        try
        {
            _repo = new RepoSetupSelection(await _demoRepos);
        }
        catch (Exception ex) when (ex is RepoException or IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
        {
            Log.Warning(ex, "[setup] The sample repositories could not be built");
            _repo = new RepoSetupSelection(new RepoManager(new RepoRegistryStore(
                Path.Combine(RepoDemoFixture.DefaultFolder + "-Setup", "Registry", "repos.json"))));
        }
        if (Steps[_step] == SetupWizardPlan.Repositories) Go(_step);
    }

    private Task ScanRepositoriesAsync() => _repo!.ScanAsync(() => DispatcherQueue.TryEnqueue(RenderRepositories));

    private void RenderRepositories()
    {
        if (_repo is not { } repo || _repoContent is not { } content) return;
        content.Children.Clear();
        content.Children.Add(Section("Folders", null));
        if (repo.Roots!.Count == 0) content.Children.Add(Caption("No folders yet. Add the one where you keep your code."));
        foreach (var root in repo.Roots.ToList())
        {
            var row = new Grid { ColumnSpacing = 8, Margin = new Thickness(0, 2, 0, 0) };
            row.ColumnDefinitions.Add(new ColumnDefinition());
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.Children.Add(new TextBlock { Text = root, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis });
            var remove = new Button { Content = "Remove" };
            AutomationProperties.SetName(remove, $"Stop looking in {root}");
            remove.Click += (_, _) =>
            {
                repo.RemoveFolder(root);
                _ = ScanRepositoriesAsync();
                RenderRepositories();
            };
            Grid.SetColumn(remove, 1);
            row.Children.Add(remove);
            content.Children.Add(row);
        }
        var add = new Button { Content = "Add Folder…", Margin = new Thickness(0, 6, 0, 0) };
        AutomationProperties.SetAutomationId(add, "SetupReposAddFolder");
        add.Click += (_, _) =>
        {
            var folders = RepoFolderPicker.Pick("Choose the folders where you keep your code", multiple: true);
            if (folders.Count == 0) return;
            repo.AddFolders(folders);
            _ = ScanRepositoriesAsync();
            RenderRepositories();
        };
        content.Children.Add(add);

        content.Children.Add(Section("Clones found", null));
        if (repo.IsScanning)
        {
            var busy = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
            busy.Children.Add(new ProgressRing { IsActive = true, Width = 14, Height = 14 });
            busy.Children.Add(Caption("Looking for clones…"));
            content.Children.Add(busy);
        }
        else
        {
            var usable = repo.Usable;
            if (usable.Count == 0)
                content.Children.Add(Caption(repo.Roots.Count == 0 ? "Add a folder to see its clones." : "No git clones in these folders."));
            else
            {
                content.Children.Add(Caption($"{usable.Count(repo.IsChosen)} of {usable.Count} selected. Untick any you don't work in."));
                foreach (var group in repo.FoundGroups())
                    content.Children.Add(GroupPanel(group, r => repo.IsChosen(r.Local!.Path), (r, on) => repo.SetChosen(r.Local!.Path, on),
                        r => repo.Detail(usable.First(c => c.Path == r.Local!.Path))));
                if (repo.WorkspaceCount > 0)
                    content.Children.Add(Caption("Clones marked “from a VS Code workspace” are listed in a .code-workspace file rather than found in the folders, so they start unticked."));
                if (repo.CommandCount > 0)
                    content.Children.Add(Caption("Clones whose settings can run commands start unticked. Tick one only if you know where it came from."));
            }
            if (repo.WithoutRemote > 0)
                content.Children.Add(Caption($"{repo.WithoutRemote} clone{(repo.WithoutRemote == 1 ? " has" : "s have")} no origin remote FleetMate can read, and {(repo.WithoutRemote == 1 ? "is" : "are")} left out."));
        }

        content.Children.Add(Section("Clone more (optional)", "Repositories you can see on Azure DevOps and GitHub that are not on this PC."));
        var load = new Button { Content = repo.Catalog.Count > 0 ? "Refresh Catalog" : "Load Catalog", IsEnabled = !repo.IsCatalogLoading && !_demo };
        AutomationProperties.SetAutomationId(load, "SetupReposLoadCatalog");
        load.Click += async (_, _) => await repo.LoadCatalogAsync(_config, () => DispatcherQueue.TryEnqueue(RenderRepositories));
        content.Children.Add(load);
        if (repo.IsCatalogLoading) content.Children.Add(Caption("Asking Azure DevOps and GitHub…"));
        if (repo.CatalogError != null) content.Children.Add(Caption(repo.CatalogError));
        var available = repo.AvailableGroups();
        if (available.Count > 0)
        {
            content.Children.Add(Caption($"Ticked ones are cloned into {repo.CloneRoot} in the background once setup finishes."));
            foreach (var group in available)
                content.Children.Add(GroupPanel(group, r => repo.ToClone.Contains(r.Id), (r, on) =>
                {
                    if (on) repo.ToClone.Add(r.Id); else repo.ToClone.Remove(r.Id);
                }, r => r.Catalog?.DefaultBranch is { } b ? $"default branch {b}" : ""));
        }
    }

    private static StackPanel Section(string title, string? note)
    {
        var panel = new StackPanel { Spacing = 2, Margin = new Thickness(0, 12, 0, 2) };
        panel.Children.Add(new TextBlock { Text = title, Style = Style("BodyStrongTextBlockStyle") });
        if (note != null) panel.Children.Add(Caption(note));
        return panel;
    }

    /// <summary>One project or owner: a box for the whole group, then one per repository.</summary>
    private FrameworkElement GroupPanel(RepoRecordGroup group, Func<RepoRecord, bool> isOn, Action<RepoRecord, bool> set, Func<RepoRecord, string> detail)
    {
        var panel = new StackPanel { Spacing = 0, Margin = new Thickness(0, 6, 0, 0) };
        var on = group.Records.Count(isOn);
        var all = new CheckBox
        {
            IsThreeState = true,
            IsChecked = on == group.Records.Count ? true : on == 0 ? false : null,
            Content = new TextBlock { Text = group.Title, FontWeight = FontWeights.SemiBold },
            MinHeight = 28,
        };
        AutomationProperties.SetName(all, group.Title);
        all.Click += (_, _) =>
        {
            var target = on != group.Records.Count;
            foreach (var record in group.Records) set(record, target);
            RenderRepositories();
        };
        panel.Children.Add(all);
        foreach (var record in group.Records)
        {
            var label = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
            label.Children.Add(new TextBlock { Text = record.Key.Name });
            if (detail(record) is { Length: > 0 } extra) label.Children.Add(new TextBlock
            {
                Text = extra, FontSize = 12, VerticalAlignment = VerticalAlignment.Center,
                Foreground = (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources["TextFillColorSecondaryBrush"],
            });
            var box = new CheckBox { IsChecked = isOn(record), Content = label, Margin = new Thickness(24, 0, 0, 0), MinHeight = 28 };
            AutomationProperties.SetName(box, record.Key.DisplayName);
            box.Click += (_, _) =>
            {
                set(record, box.IsChecked == true);
                RenderRepositories();
            };
            panel.Children.Add(box);
        }
        return panel;
    }

    /// <summary>
    /// Watch the chosen folders, track the ticked clones, record the unticked
    /// ones as untracked, then clone the ticked catalog repositories one at a
    /// time in the background.
    /// </summary>
    private void SaveRepositories()
    {
        if (_repo == null) return;
        if (_repo.Save() is { } error)
        {
            Log.Warning("[setup] {Error}", error);
            return;
        }
        var queue = DispatcherQueue;
        _ = _repo.CloneSelectedAsync(notify => queue.TryEnqueue(() => notify()));
    }

    /// <summary>One step drawn inside the page instead of a dialog, for the QA capture, which a dialog's popup layer would not appear in.</summary>
    internal async Task<UIElement> PreviewStepAsync(string title)
    {
        var index = Steps.ToList().IndexOf(title);
        Go(Math.Max(index, 0));
        if (title == SetupWizardPlan.Repositories)
        {
            for (var i = 0; i < 100 && _repo == null; i++) await Task.Delay(100);
            if (_repo != null)
            {
                Go(Math.Max(index, 0));
                await ScanRepositoriesAsync();
                RenderRepositories();
            }
        }
        var root = (UIElement)Content;
        // The page scrolls by itself; the dialog's height limit would cut the step short in the picture.
        if (root is ScrollViewer scroll) scroll.MaxHeight = double.PositiveInfinity;
        Content = null;
        return root;
    }
}
