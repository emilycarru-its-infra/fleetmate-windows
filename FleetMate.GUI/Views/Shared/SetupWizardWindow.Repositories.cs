using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using FleetMate.Core.Services.Repos;
using FleetMate.GUI.Views.Development.Repos;
using Microsoft.Win32;
using Serilog;

namespace FleetMate.GUI.Views.Shared;

/// <summary>
/// The Repositories step: "Where do you keep your code?" The folders start as
/// the ones already chosen, or on a first run the usual places that exist on
/// this PC. Every clone found in them is listed the way the Repos sidebar
/// groups them, all selected, and any can be left out. Catalog repositories
/// not on this PC can be picked for cloning, none by default. Finish watches
/// the folders, tracks the selected clones, records the rest as untracked so
/// they are never picked up behind the person's back, and clones in the
/// background.
/// </summary>
public sealed partial class SetupWizardWindow
{
    private const string RepositoriesStepTitle = "Repositories";

    private readonly RepoSetupSelection _repo = new(new RepoManager());

    private UIElement RepositoriesStep()
    {
        var firstTime = _repo.Roots == null;
        _repo.Load();
        if (firstTime) _ = ScanRepositoriesAsync();

        var panel = Heading("Where do you keep your code?",
            "Pick the folders that hold your git clones. FleetMate tracks every clone in them and keeps watching for new ones.");
        var content = new StackPanel();
        panel.Children.Add(content);

        void Render()
        {
            content.Children.Clear();
            Section(content, "Folders");
            if (_repo.Roots!.Count == 0)
                content.Children.Add(Note("No folders yet. Add the one where you keep your code.", top: 4));
            foreach (var root in _repo.Roots!.ToList())
            {
                var row = new DockPanel { Margin = new Thickness(0, 4, 0, 0) };
                var remove = new Button { Content = "Remove", Padding = new Thickness(10, 2, 10, 2), ToolTip = $"Stop looking in {root}" };
                remove.Click += (_, _) =>
                {
                    _repo.RemoveFolder(root);
                    _ = ScanRepositoriesAsync();
                    Render();
                };
                DockPanel.SetDock(remove, Dock.Right);
                row.Children.Add(remove);
                row.Children.Add(new TextBlock { Text = root, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis });
                content.Children.Add(row);
            }
            var add = new Button { Content = "Add Folder…", Padding = new Thickness(12, 4, 12, 4), HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 8, 0, 0) };
            System.Windows.Automation.AutomationProperties.SetAutomationId(add, "SetupReposAddFolder");
            add.Click += (_, _) =>
            {
                var dialog = new OpenFolderDialog { Title = "Choose the folders where you keep your code", Multiselect = true };
                if (dialog.ShowDialog(this) != true) return;
                _repo.AddFolders(dialog.FolderNames);
                _ = ScanRepositoriesAsync();
                Render();
            };
            content.Children.Add(add);

            Section(content, "Clones found");
            if (_repo.IsScanning)
            {
                var busy = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 6, 0, 0) };
                busy.Children.Add(new ModernWpf.Controls.ProgressRing { IsActive = true, Width = 14, Height = 14, Margin = new Thickness(0, 0, 8, 0) });
                busy.Children.Add(Note("Looking for clones…", top: 0));
                content.Children.Add(busy);
            }
            else
            {
                var usable = _repo.Usable;
                if (usable.Count == 0)
                    content.Children.Add(Note(_repo.Roots!.Count == 0 ? "Add a folder to see its clones." : "No git clones in these folders.", top: 4));
                else
                {
                    content.Children.Add(Note($"{usable.Count(_repo.IsChosen)} of {usable.Count} selected. Untick any you don't work in.", top: 2));
                    foreach (var group in _repo.FoundGroups())
                        content.Children.Add(GroupPanel(group,
                            r => _repo.IsChosen(r.Local!.Path),
                            (r, on) => _repo.SetChosen(r.Local!.Path, on),
                            r => _repo.Detail(usable.First(c => c.Path == r.Local!.Path)),
                            Render));
                    if (_repo.WorkspaceCount > 0)
                        content.Children.Add(Note("Clones marked “from a VS Code workspace” are listed in a .code-workspace file rather than found in the folders, so they start unticked.", top: 6));
                    if (_repo.CommandCount > 0)
                        content.Children.Add(Note("Clones whose settings can run commands start unticked. Tick one only if you know where it came from.", top: 6));
                }
                var noRemote = _repo.WithoutRemote;
                if (noRemote > 0)
                    content.Children.Add(Note($"{noRemote} clone{(noRemote == 1 ? " has" : "s have")} no origin remote FleetMate can read, and {(noRemote == 1 ? "is" : "are")} left out.", top: 6));
            }

            Section(content, "Clone more (optional)", "Repositories you can see on Azure DevOps and GitHub that are not on this PC.");
            var load = new Button { Content = _repo.Catalog.Count > 0 ? "Refresh Catalog" : "Load Catalog", Padding = new Thickness(12, 4, 12, 4),
                HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 6, 0, 0), IsEnabled = !_repo.IsCatalogLoading };
            load.Click += async (_, _) => { await _repo.LoadCatalogAsync((Application.Current as App)?.Config ?? _config, Render); Render(); };
            content.Children.Add(load);
            if (_repo.IsCatalogLoading) content.Children.Add(Note("Asking Azure DevOps and GitHub…", top: 4));
            if (_repo.CatalogError != null) content.Children.Add(Note(_repo.CatalogError, top: 4));
            var available = _repo.AvailableGroups();
            if (available.Count > 0)
            {
                content.Children.Add(Note($"Ticked ones are cloned into {_repo.CloneRoot} in the background once setup finishes.", top: 6));
                foreach (var group in available)
                    content.Children.Add(GroupPanel(group, r => _repo.ToClone.Contains(r.Id), (r, on) =>
                    {
                        if (on) _repo.ToClone.Add(r.Id); else _repo.ToClone.Remove(r.Id);
                    }, r => r.Catalog?.DefaultBranch is { } b ? $"default branch {b}" : "", Render));
            }
        }

        _repoRender = Render;
        Render();
        return panel;
    }

    private Action? _repoRender;

    /// <summary>One project or owner: a box for the whole group, then one per repository.</summary>
    private static FrameworkElement GroupPanel(RepoRecordGroup group, Func<RepoRecord, bool> isOn,
        Action<RepoRecord, bool> set, Func<RepoRecord, string> detail, Action render)
    {
        var panel = new StackPanel { Margin = new Thickness(0, 8, 0, 0) };
        var on = group.Records.Count(isOn);
        var all = new CheckBox
        {
            IsThreeState = false,
            IsChecked = on == group.Records.Count ? true : on == 0 ? false : null,
            Content = new TextBlock { Text = group.Title, FontWeight = FontWeights.SemiBold },
        };
        System.Windows.Automation.AutomationProperties.SetName(all, group.Title);
        all.Click += (_, _) =>
        {
            var target = on != group.Records.Count;
            foreach (var record in group.Records) set(record, target);
            render();
        };
        panel.Children.Add(all);
        foreach (var record in group.Records)
        {
            var label = new StackPanel { Orientation = Orientation.Horizontal };
            label.Children.Add(new TextBlock { Text = record.Key.Name });
            var extra = detail(record);
            if (extra.Length > 0)
            {
                var hint = new TextBlock { Text = "  " + extra, FontSize = 11, VerticalAlignment = VerticalAlignment.Center };
                hint.SetResourceReference(TextBlock.ForegroundProperty, "SystemControlForegroundBaseMediumBrush");
                label.Children.Add(hint);
            }
            var box = new CheckBox { IsChecked = isOn(record), Content = label, Margin = new Thickness(22, 2, 0, 0) };
            System.Windows.Automation.AutomationProperties.SetName(box, record.Key.DisplayName);
            box.Click += (_, _) => { set(record, box.IsChecked == true); render(); };
            panel.Children.Add(box);
        }
        return panel;
    }

    private Task ScanRepositoriesAsync() =>
        _repo.ScanAsync(() =>
        {
            if (!_repo.IsScanning && StepTitles[_step] != RepositoriesStepTitle) return;
            _repoRender?.Invoke();
        });

    /// <summary>
    /// Watches the chosen folders, tracks the ticked clones and records the
    /// unticked ones as untracked, then clones the ticked catalog repositories
    /// one at a time in the background.
    /// </summary>
    private void SaveRepositories()
    {
        if (_repo.Save() is { } error)
        {
            MessageBox.Show(this, error, $"{AppName} Setup", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        var dispatcher = Application.Current.Dispatcher;
        _ = _repo.CloneSelectedAsync(notify => _ = dispatcher.BeginInvoke(notify));
    }
}
