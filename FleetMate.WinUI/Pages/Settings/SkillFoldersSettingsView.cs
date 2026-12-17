using FleetMate.Core.Config;
using FleetMate.Core.Knowledge;
using FleetMate.WinUI.Pages.Development.Repos;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace FleetMate.WinUI.Pages.Settings;

/// <summary>
/// Settings › Skills: folders of skills, hooks and standards the Skills list reads besides the shared
/// agents and this PC's own, as on macOS. Add folders with the folder picker, name the heading each is
/// listed under, remove them. The rules are <see cref="SkillFolderEditing"/>'s. In demo mode the list is
/// kept in memory only, so nothing is written to the registry and no folder on disk is read.
/// </summary>
internal sealed class SkillFoldersSettingsView : UserControl
{
    private readonly bool _demo;
    private readonly StackPanel _rows = new() { Spacing = 8 };
    private readonly TextBlock _empty = new()
    {
        Text = "No extra folders. Choose Add Folder to list the skills, hooks and standards in one.",
        TextWrapping = TextWrapping.Wrap,
    };
    private readonly Button _remove = new() { Content = "Remove" };
    private IReadOnlyList<SkillFolder> _folders = Array.Empty<SkillFolder>();
    private readonly HashSet<string> _selected = new(StringComparer.OrdinalIgnoreCase);

    public SkillFoldersSettingsView(bool demo)
    {
        _demo = demo;
        var root = new StackPanel { Spacing = 10 };
        root.Children.Add(new TextBlock
        {
            Text = "Skill folders",
            Style = (Style)Application.Current.Resources["BodyStrongTextBlockStyle"],
        });
        root.Children.Add(_rows);
        root.Children.Add(_empty);

        var add = new Button { Content = "Add Folder…" };
        AutomationProperties.SetAutomationId(add, "SettingsSkillFoldersAdd");
        AutomationProperties.SetName(add, "Add a skills folder");
        add.Click += (_, _) => AddFolders();
        AutomationProperties.SetAutomationId(_remove, "SettingsSkillFoldersRemove");
        AutomationProperties.SetName(_remove, "Remove the checked skills folders");
        _remove.Click += (_, _) => Update(SkillFolderEditing.Removing(_selected.ToList(), _folders), clearSelection: true);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        buttons.Children.Add(add);
        buttons.Children.Add(_remove);
        root.Children.Add(buttons);

        root.Children.Add(new TextBlock
        {
            Text = "Skills lists the skills, hooks and standards in each folder, besides those in the shared agents and on this PC. "
                + "A folder's skills are read from its skills folder, hooks from githooks, and standards from AGENTS.shared.md and scopes.",
            TextWrapping = TextWrapping.Wrap,
            Style = (Style)Application.Current.Resources["CaptionTextBlockStyle"],
            Foreground = (Brush)Application.Current.Resources["TextFillColorSecondaryBrush"],
        });
        Content = root;
        AutomationProperties.SetAutomationId(this, "SettingsSkillFolders");
    }

    public void Load()
    {
        _folders = _demo ? DemoFolders : UserPreferences.SkillFolders;
        _selected.Clear();
        Render();
    }

    /// <summary>Fictional folders for demo mode and the QA capture.</summary>
    private static readonly IReadOnlyList<SkillFolder> DemoFolders = new[]
    {
        new SkillFolder("Team setup", @"C:\DEMO\agents-shared"),
        new SkillFolder("", @"C:\DEMO\notes\skills"),
    };

    private void AddFolders()
    {
        if (_demo) return;
        var picked = RepoFolderPicker.Pick("Choose folders whose skills, hooks and standards Skills should list", multiple: true);
        if (picked.Count > 0) Update(SkillFolderEditing.Adding(picked, _folders));
    }

    private void Update(IReadOnlyList<SkillFolder> next, bool clearSelection = false)
    {
        _folders = next;
        if (clearSelection) _selected.Clear();
        if (!_demo)
        {
            UserPreferences.SetSkillFolders(next);
            // The Skills list reads again at once.
            if (App.Services.Skills is { } store) _ = store.ReloadLocalAsync();
        }
        Render();
    }

    private void Render()
    {
        _rows.Children.Clear();
        foreach (var folder in _folders)
        {
            var path = folder.Path;
            var check = new CheckBox { IsChecked = _selected.Contains(path), MinWidth = 0, VerticalAlignment = VerticalAlignment.Center };
            AutomationProperties.SetName(check, $"Select {SkillFolderEditing.NameOf(path)}");
            AutomationProperties.SetAutomationId(check, "SettingsSkillFolderSelect");
            check.Click += (_, _) =>
            {
                if (check.IsChecked == true) _selected.Add(path); else _selected.Remove(path);
                _remove.IsEnabled = _selected.Count > 0;
            };

            var heading = new TextBox { Text = folder.Source, PlaceholderText = SkillFolderEditing.NameOf(path) };
            AutomationProperties.SetName(heading, $"Heading for {SkillFolderEditing.NameOf(path)}");
            AutomationProperties.SetAutomationId(heading, "SettingsSkillFolderHeading");
            heading.LostFocus += (_, _) =>
            {
                if (heading.Text.Trim() != folder.Source)
                    Update(SkillFolderEditing.Renaming(path, heading.Text, _folders));
            };

            var location = new TextBlock
            {
                Text = path,
                TextTrimming = TextTrimming.CharacterEllipsis,
                Style = (Style)Application.Current.Resources["CaptionTextBlockStyle"],
                Foreground = (Brush)Application.Current.Resources["TextFillColorSecondaryBrush"],
            };
            ToolTipService.SetToolTip(location, path);

            var text = new StackPanel { Spacing = 2 };
            text.Children.Add(heading);
            text.Children.Add(location);
            var row = new Grid { ColumnSpacing = 8 };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.Children.Add(check);
            Grid.SetColumn(text, 1);
            row.Children.Add(text);
            _rows.Children.Add(row);
        }
        _empty.Visibility = _folders.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        _remove.IsEnabled = _selected.Count > 0;
    }
}
