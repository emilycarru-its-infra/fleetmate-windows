using FleetMate.Core.Config;
using FleetMate.Core.Services.Agent;
using FleetMate.Core.Services.Agents;
using FleetMate.Core.Services.Terminal;
using FleetMate.WinUI.Pages.Development.Repos;
using FleetMate.WinUI.Shell;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;

namespace FleetMate.WinUI.Pages.Settings;

/// <summary>
/// Settings › Terminal: the agent command (a picker of the CLIs installed on
/// this PC, or a custom command), starting a session when the app opens,
/// restoring the last sessions, the tracked repositories with a reset to the
/// organization's defaults, and Agent CLIs: each CLI's version, when it was
/// checked, the switch for keeping them current and an Update Now button. The
/// wording and the save rule are <see cref="AgentCliUpdateText"/>'s, shared
/// with WPF. Extra folders are this edition's own folders for agent
/// sessions, each allowed by the agent folder policy when it is added.
/// </summary>
public sealed partial class SettingsPage
{
    private AgentCliUpdateModel? _updater;
    private StackPanel _cliRows = null!;
    private TextBlock _cliStatus = null!;
    private Button _updateNow = null!;
    private CheckBox _keepCurrent = null!;
    private bool _loadingKeepCurrent;
    private StackPanel _extraFolderRows = null!;

    private void InitializeTerminalCards()
    {
        BuildAgentCard();
        BuildRepoDefaultsRow();
        BuildExtraFoldersCard();
        BuildCliUpdatesCard();
    }

    private void BuildAgentCard()
    {
        var card = new Border { Style = (Style)Resources["SettingsCardStyle"] };
        var stack = new StackPanel { Spacing = 10 };
        stack.Children.Add(new TextBlock { Text = "Agent", Style = (Style)Application.Current.Resources["BodyStrongTextBlockStyle"] });

        var picker = new ComboBox { Header = "Agent command", MinWidth = 240, DisplayMemberPath = nameof(AgentChoice.Label), SelectedValuePath = nameof(AgentChoice.Key) };
        AutomationProperties.SetAutomationId(picker, "SettingsAgentCommandPicker");
        picker.ItemsSource = Edit.AgentChoices;
        picker.SelectedValue = Edit.AgentChoice;
        stack.Children.Add(picker);

        var custom = new TextBox
        {
            Header = "Custom command", PlaceholderText = "the command a new session runs", Text = Edit.AgentCustom,
            Visibility = Show(Edit.IsCustomAgent),
        };
        AutomationProperties.SetAutomationId(custom, "SettingsAgentCommand");
        custom.TextChanged += (_, _) => Edit.AgentCustom = custom.Text;
        picker.SelectionChanged += (_, _) =>
        {
            if (picker.SelectedValue is string key) Edit.AgentChoice = key;
            custom.Visibility = Show(Edit.IsCustomAgent);
        };
        stack.Children.Add(custom);
        if (Edit.HasAgentCommandNote) stack.Children.Add(Secondary(Edit.AgentCommandNote));

        var autoStart = new CheckBox { Content = "Start a session when the app opens", IsChecked = Edit.AgentAutoStart };
        AutomationProperties.SetAutomationId(autoStart, "SettingsAgentAutoStart");
        autoStart.Click += (_, _) => Edit.AgentAutoStart = autoStart.IsChecked == true;
        stack.Children.Add(autoStart);
        if (Edit.HasAgentAutoStartNote) stack.Children.Add(Secondary(Edit.AgentAutoStartNote));

        var restore = new CheckBox { Content = "Restore the last sessions when the app opens", IsChecked = Edit.RestoreSessions };
        AutomationProperties.SetAutomationId(restore, "SettingsTerminalRestoreSessions");
        restore.Click += (_, _) => Edit.RestoreSessions = restore.IsChecked == true;
        stack.Children.Add(restore);

        card.Child = stack;
        TerminalAgentPanel.Children.Add(card);
    }

    /// <summary>"Reset to defaults" under the repositories list, when the organization supplies defaults.</summary>
    private void BuildRepoDefaultsRow()
    {
        if (Edit.RepoDefaults.Count == 0) return;
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12 };
        var reset = new Button { Content = "Reset repositories to defaults" };
        AutomationProperties.SetAutomationId(reset, "SettingsResetRepos");
        reset.Click += (_, _) =>
        {
            var repos = Edit.Terminal.SelectMany(c => c.Fields).FirstOrDefault(f => f.Key == "Repos");
            if (repos != null) repos.Value = string.Join(Environment.NewLine, Edit.RepoDefaults);
        };
        row.Children.Add(reset);
        row.Children.Add(new TextBlock
        {
            VerticalAlignment = VerticalAlignment.Center, Style = (Style)Resources["SecondaryCaption"],
            Text = $"Your organization's defaults: {Edit.RepoDefaults.Count} repo(s).",
        });
        TerminalExtrasPanel.Children.Add(row);
    }

    /// <summary>
    /// Extra folders: listed, added with the folder picker and removed, saved at
    /// once. A folder the policy refuses is not added, and the reason is shown.
    /// </summary>
    private void BuildExtraFoldersCard()
    {
        var card = new Border { Style = (Style)Resources["SettingsCardStyle"] };
        AutomationProperties.SetAutomationId(card, "SettingsAgentExtraFolders");
        var stack = new StackPanel { Spacing = 8 };
        stack.Children.Add(new TextBlock { Text = "Extra folders", Style = (Style)Application.Current.Resources["BodyStrongTextBlockStyle"] });
        _extraFolderRows = new StackPanel { Spacing = 4 };
        AutomationProperties.SetName(_extraFolderRows, "Extra folders");
        stack.Children.Add(_extraFolderRows);
        var add = new Button { Content = "Add Folder…", IsEnabled = !Services.DemoMode };
        AutomationProperties.SetAutomationId(add, "SettingsAgentExtraFolderAdd");
        add.Click += async (_, _) => await AddExtraFolderAsync();
        stack.Children.Add(add);
        stack.Children.Add(Secondary(
            $"Folders {AppEdition.Current.Name} offers for new agent sessions besides its repository list, under New session ▸ Open in extra folder. " +
            "A folder is added only where the agent folder policy allows it, and is checked again whenever a session starts or resumes there."));
        card.Child = stack;
        TerminalExtrasPanel.Children.Add(card);
        RenderExtraFolders();
    }

    private IReadOnlyList<string> ExtraFolders => Services.DemoMode ? AgentRegistryDemo.ExtraFolders : Services.Config.Terminal.ExtraFolders;

    private void RenderExtraFolders()
    {
        _extraFolderRows.Children.Clear();
        var folders = ExtraFolders;
        if (folders.Count == 0) _extraFolderRows.Children.Add(Secondary("No extra folders."));
        for (var i = 0; i < folders.Count; i++)
        {
            var folder = folders[i];
            var row = new Grid { ColumnSpacing = 8 };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.Children.Add(new TextBlock { Text = folder, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center, IsTextSelectionEnabled = true });
            var remove = new Button { Content = "Remove", IsEnabled = !Services.DemoMode };
            AutomationProperties.SetAutomationId(remove, $"SettingsAgentExtraFolderRemove{i}");
            AutomationProperties.SetName(remove, $"Remove {folder}");
            remove.Click += (_, _) => SaveExtraFolders(ExtraFolders.Where(f => !string.Equals(f, folder, StringComparison.OrdinalIgnoreCase)).ToList());
            Grid.SetColumn(remove, 1);
            row.Children.Add(remove);
            _extraFolderRows.Children.Add(row);
        }
    }

    private async Task AddExtraFolderAsync()
    {
        if (Services.DemoMode) return;
        if (RepoFolderPicker.Pick("Choose a folder for agent sessions", multiple: false).FirstOrDefault() is not { } folder) return;
        if (ExtraFolders.Contains(folder, StringComparer.OrdinalIgnoreCase)) return;
        if (AgentRegistryHost.Refusal(folder) is { } reason)
        {
            await new ContentDialog
            {
                XamlRoot = XamlRoot,
                Title = "Folder Not Added",
                Content = $"{folder} was not added. {reason}",
                CloseButtonText = "OK",
            }.ShowAsync();
            return;
        }
        SaveExtraFolders(ExtraFolders.Append(folder).ToList());
    }

    /// <summary>Saved at once to this edition's own settings key.</summary>
    private void SaveExtraFolders(List<string> folders)
    {
        if (Services.DemoMode) return;
        using (var sink = new RegistrySettingsSink())
        {
            if (folders.Count == 0) sink.Delete("AgentExtraFolders");
            else sink.SetList("AgentExtraFolders", folders);
        }
        Services.Config.Terminal.ExtraFolders = folders;
        RenderExtraFolders();
    }

    private void BuildCliUpdatesCard()
    {
        var card = new Border { Style = (Style)Resources["SettingsCardStyle"] };
        AutomationProperties.SetAutomationId(card, "SettingsAgentClis");
        var stack = new StackPanel { Spacing = 8 };
        stack.Children.Add(new TextBlock { Text = AgentCliUpdateText.Title, Style = (Style)Application.Current.Resources["BodyStrongTextBlockStyle"] });

        _keepCurrent = new CheckBox { Content = AgentCliUpdateText.KeepCurrentLabel };
        AutomationProperties.SetAutomationId(_keepCurrent, "AgentKeepClisCurrentCheckBox");
        _keepCurrent.Click += (_, _) =>
        {
            if (_loadingKeepCurrent) return;
            SaveKeepCurrent(_keepCurrent.IsChecked == true);
        };
        stack.Children.Add(_keepCurrent);

        _cliRows = new StackPanel { Spacing = 6 };
        stack.Children.Add(_cliRows);

        var actions = new Grid { ColumnSpacing = 12 };
        actions.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        actions.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        _cliStatus = new TextBlock { VerticalAlignment = VerticalAlignment.Center, Style = (Style)Resources["SecondaryCaption"] };
        _updateNow = new Button { Content = "Update Now" };
        AutomationProperties.SetAutomationId(_updateNow, "AgentCliUpdateNowButton");
        _updateNow.Click += async (_, _) =>
        {
            if (_updater != null && !Services.DemoMode) await _updater.RunAsync(checkOnly: false);
        };
        Grid.SetColumn(_updateNow, 1);
        actions.Children.Add(_cliStatus);
        actions.Children.Add(_updateNow);
        stack.Children.Add(actions);
        stack.Children.Add(Secondary(AgentCliUpdateText.Footer));

        card.Child = stack;
        TerminalExtrasPanel.Children.Add(card);
    }

    /// <summary>Saved at once, like the Mac's switch; the operator's value wins over policy.</summary>
    private void SaveKeepCurrent(bool on)
    {
        if (Services.DemoMode) return;
        using (var sink = new RegistrySettingsSink())
            AgentCliUpdateText.SaveKeepCurrent(Services.Config.Terminal, on, sink);
        if (on) _updater?.UpdateIfStale();
    }

    private void AttachCliUpdates()
    {
        DetachCliUpdates();
        _updater = Services.AgentHost?.Updater;
        _loadingKeepCurrent = true;
        _keepCurrent.IsChecked = Services.Config.Terminal.KeepClisCurrent;
        _loadingKeepCurrent = false;
        if (_updater == null)
        {
            RenderCliRows();
            return;
        }
        _updater.PropertyChanged += OnUpdaterChanged;
        RenderCliRows();
        // Fill in versions the first time Settings is opened.
        if (!Services.DemoMode && _updater.State.Statuses.Count == 0 && !_updater.IsRunning) _ = _updater.RunAsync(checkOnly: true);
    }

    private void DetachCliUpdates()
    {
        if (_updater != null) _updater.PropertyChanged -= OnUpdaterChanged;
        _updater = null;
    }

    private void OnUpdaterChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e) =>
        DispatcherQueue.TryEnqueue(RenderCliRows);

    private void RenderCliRows()
    {
        _cliRows.Children.Clear();
        var statuses = _updater?.State.Statuses ?? new List<AgentCliStatus>();
        foreach (var cli in Enum.GetValues<AgentCli>())
            _cliRows.Children.Add(CliRow(cli, statuses.FirstOrDefault(s => s.Cli == cli)));
        _updateNow.IsEnabled = _updater != null && !_updater.IsRunning && !Services.DemoMode;
        _cliStatus.Text = _updater == null ? "" : AgentCliUpdateText.Status(_updater.IsRunning, _updater.State.LastChecked);
    }

    private FrameworkElement CliRow(AgentCli cli, AgentCliStatus? status)
    {
        var row = new StackPanel { Spacing = 2 };
        var top = new Grid();
        top.Children.Add(new TextBlock { Text = cli.DisplayName() });
        top.Children.Add(new TextBlock
        {
            Text = AgentCliUpdateText.Version(status), FontFamily = new Microsoft.UI.Xaml.Media.FontFamily("Cascadia Mono, Consolas"),
            HorizontalAlignment = HorizontalAlignment.Right, Foreground = (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources["TextFillColorSecondaryBrush"],
        });
        row.Children.Add(top);
        if (AgentCliUpdateText.Detail(status) is { Length: > 0 } detail) row.Children.Add(Secondary(detail));
        if (AgentCliUpdateText.ShowsInstallHelp(cli, status))
        {
            row.Children.Add(new TextBlock { Text = AgentCliUpdateText.CodexInstallHelp, TextWrapping = TextWrapping.Wrap, FontSize = 12, Margin = new Thickness(0, 4, 0, 4) });
            var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
            var copy = new Button { Content = "Copy Install Command" };
            AutomationProperties.SetAutomationId(copy, "CodexCopyInstallCommandButton");
            copy.Click += (_, _) =>
            {
                var package = new Windows.ApplicationModel.DataTransfer.DataPackage();
                package.SetText(AgentCliUpdateText.CodexInstallCommand);
                Windows.ApplicationModel.DataTransfer.Clipboard.SetContent(package);
                copy.Content = "Copied";
            };
            var guide = new HyperlinkButton { Content = "Installation Guide", NavigateUri = new Uri(AgentCliUpdateText.CodexGuideUrl) };
            AutomationProperties.SetAutomationId(guide, "CodexInstallationGuideButton");
            actions.Children.Add(copy);
            actions.Children.Add(guide);
            row.Children.Add(actions);
        }
        return row;
    }
}
