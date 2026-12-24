using FleetMate.Core.Config;
using FleetMate.WinUI.Pages.Development.Repos;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace FleetMate.WinUI.Pages.Settings;

/// <summary>
/// Settings: General (enabled modules, configuration store), Authentication
/// (sign-in cards), Connections, Manage, Enrollment, Terminal, Repositories,
/// Appearance and About. The logic is <see cref="SettingsViewModel"/>'s and
/// <see cref="SettingsEditViewModel"/>'s; this page only switches sections.
/// </summary>
public sealed partial class SettingsPage : Page, Shell.ICaptureViews
{
    private RepositoriesSettingsView? _repositories;
    private SkillFoldersSettingsView? _skillFolders;
    private string _section = "General";

    public SettingsPage()
    {
        ViewModel = new SettingsViewModel(App.Services);
        Edit = new SettingsEditViewModel(App.Services);
        InitializeComponent();
        // An edition without a section leaves its tab out (TicketsMate: no Manage, no agent sessions).
        foreach (var item in Sections.Items.Where(i => i.Tag is string tag && !AppEdition.Current.HasSettingsSection(tag)).ToList())
            Sections.Items.Remove(item);
        // Skills lists what Development shows, so an edition without Development has no tab for it.
        if (!AppEdition.Current.HasTab("Development") && Sections.Items.FirstOrDefault(i => i.Tag as string == "Skills") is { } skills)
            Sections.Items.Remove(skills);
        InitializeEnrollment();
        InitializeTerminalCards();
        InitializeManageCards();
        Loaded += (_, _) =>
        {
            AttachAuthUpdates();
            App.Current.ServicesReloaded += OnServicesReloaded;
            // Follow Ctrl+Plus and Ctrl+Minus while the page is open.
            Shell.TextScaleState.Changed += OnTextScaleChanged;
            ViewModel.SyncTextScale();
        };
        Unloaded += (_, _) =>
        {
            DetachAuthUpdates();
            DetachCliUpdates();
            App.Current.ServicesReloaded -= OnServicesReloaded;
            Shell.TextScaleState.Changed -= OnTextScaleChanged;
        };
    }

    private void OnTextScaleChanged(double scale) => DispatcherQueue.TryEnqueue(ViewModel.SyncTextScale);

    public SettingsViewModel ViewModel { get; }

    /// <summary>Connections, Manage and Terminal.</summary>
    public SettingsEditViewModel Edit { get; }

    /// <summary>The services were rebuilt (a save, or the config file changed): follow the new ones.</summary>
    private void OnServicesReloaded()
    {
        DispatcherQueue.TryEnqueue(() =>
        {
            DetachAuthUpdates();
            AttachAuthUpdates();
            if (_section == "Authentication") BuildAuthCards();
            if (_section == "Terminal") AttachCliUpdates();
        });
    }

    private void Sections_SelectionChanged(SelectorBar sender, SelectorBarSelectionChangedEventArgs args)
    {
        var section = sender.SelectedItem?.Tag as string ?? "General";
        _section = section;
        WizardPreviewHost.Visibility = Visibility.Collapsed;
        GeneralPanel.Visibility = Show(section == "General");
        AuthenticationPanel.Visibility = Show(section == "Authentication");
        EnrollmentPanel.Visibility = Show(section == "Enrollment");
        RepositoriesHost.Visibility = Show(section == "Repositories");
        SkillsHost.Visibility = Show(section == "Skills");
        AppearancePanel.Visibility = Show(section == "Appearance");
        AboutPanel.Visibility = Show(section == "About");
        var cards = section switch
        {
            "Connections" => Edit.Connections,
            "Manage" => Edit.Manage,
            "Terminal" => Edit.Terminal,
            _ => null,
        };
        EditPanel.Visibility = Show(cards != null);
        EditCards.ItemsSource = cards;
        SshKeyStatusText.Visibility = Show(section == "Manage");
        TerminalAgentPanel.Visibility = Show(section == "Terminal");
        TerminalExtrasPanel.Visibility = Show(section == "Terminal");
        ManageExtrasPanel.Visibility = Show(section == "Manage");
        if (section == "Authentication") _ = RefreshAuthCardsAsync();
        if (section == "Enrollment") RefreshAppleProfiles();
        if (section == "Repositories") ShowRepositories();
        if (section == "Skills") ShowSkillFolders();
        if (section == "Terminal") AttachCliUpdates(); else DetachCliUpdates();
        if (section == "Manage") RefreshRdpCredentialStatus();
    }

    /// <summary>Show a section by name, for the QA capture and for "Configure…" links.</summary>
    internal void ShowSection(string section)
    {
        foreach (var item in Sections.Items)
            if (Equals(item.Tag, section)) Sections.SelectedItem = item;
    }

    private void ConfigureModule_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: string section } && section.Length > 0) ShowSection(section);
    }

    /// <summary>Settings › Repositories: the folders scanned, where clones go and the catalog, on the same registry as the Repos tab.</summary>
    private void ShowRepositories()
    {
        if (_repositories == null)
        {
            var manager = Services.DemoMode
                ? new Core.Services.Repos.RepoManager(new Core.Services.Repos.RepoRegistryStore(
                    Path.Combine(Core.Services.Repos.RepoDemoFixture.DefaultFolder, "Registry", "repos.json")))
                : new Core.Services.Repos.RepoManager();
            _repositories = new RepositoriesSettingsView(manager);
            RepositoriesHost.Content = _repositories;
        }
        _repositories.Load();
    }

    /// <summary>Settings › Skills: the extra folders the Skills list reads.</summary>
    private void ShowSkillFolders()
    {
        if (_skillFolders == null)
        {
            _skillFolders = new SkillFoldersSettingsView(Services.DemoMode);
            SkillsHost.Content = _skillFolders;
        }
        _skillFolders.Load();
    }

    private const string WizardPrefix = "wizard-";

    private static IEnumerable<string> WizardSteps() =>
        SetupWizardPlan.Steps(AppEdition.Current, new HashSet<string>(), includeRepositories: true);

    private static string WizardView(string step) => WizardPrefix + step.ToLowerInvariant().Replace(' ', '-');

    private const string LedgineSignedIn = "ledgine-authentication", LedgineRefused = "ledgine-refused", LedgineConnections = "ledgine-connections";

    /// <summary>The sections after General, then each setup wizard step, then what changes when the
    /// inventory is Ledgine, for the QA capture.</summary>
    public IReadOnlyList<string> CaptureViews =>
        Sections.Items.Skip(1).Select(i => ((string)i.Tag).ToLowerInvariant())
            .Concat(WizardSteps().Select(WizardView))
            .Concat(AppEdition.Current.HasTab("Inventory") ? new[] { LedgineConnections, LedgineSignedIn, LedgineRefused } : Array.Empty<string>())
            .ToList();

    public async Task ShowCaptureViewAsync(string view)
    {
        _capturedSignIn = null;
        if (view is LedgineSignedIn or LedgineRefused)
        {
            ShowLedgineSignInForCapture(refused: view == LedgineRefused);
            return;
        }
        if (view != LedgineConnections && !view.StartsWith(WizardPrefix, StringComparison.Ordinal))
        {
            ShowSection(char.ToUpperInvariant(view[0]) + view[1..]);
            return;
        }
        var step = view == LedgineConnections ? SetupWizardPlan.Connections : WizardSteps().First(s => WizardView(s) == view);
        foreach (var panel in new UIElement[] { GeneralPanel, AuthenticationPanel, EnrollmentPanel, RepositoriesHost, SkillsHost, AppearancePanel, AboutPanel, EditPanel })
            panel.Visibility = Visibility.Collapsed;
        var wizard = new SetupWizardDialog(view == LedgineConnections ? LedgineCaptureConfig : Services.Config, demo: true);
        WizardPreviewHost.Content = await wizard.PreviewStepAsync(step);
        WizardPreviewHost.Visibility = Visibility.Visible;
    }

    private async void SetupWizardButton_Click(object sender, RoutedEventArgs e) =>
        await ViewModel.RunSetupWizardCommand.ExecuteAsync(XamlRoot);

    private async void BrowseField_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { Tag: SettingsFieldViewModel field }) return;
        var extensions = field.BrowseKind switch
        {
            "csv" => new[] { ".csv" },
            "yaml" => new[] { ".yaml", ".yml" },
            _ => Array.Empty<string>(),
        };
        if (await Shell.FilePickers.PickFileAsync(extensions) is { } path) field.Value = path;
    }

    private static Visibility Show(bool on) => on ? Visibility.Visible : Visibility.Collapsed;
}
