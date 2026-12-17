using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using FleetMate.Core.Config;
using FleetMate.Core.Models;
using FleetMate.WinUI.Shell;

namespace FleetMate.WinUI.Pages.Settings;

/// <summary>
/// Settings › General, Authentication, Appearance and About. The rules are
/// FleetMate.Core's (<see cref="ModuleRows"/>, <see cref="UserPreferences"/>,
/// <see cref="AppAbout"/>), shared with the WPF Settings page.
///
/// In demo mode nothing is written: switches and the theme change this window
/// only, so a capture never touches the operator's settings.
/// </summary>
public sealed partial class SettingsViewModel : ObservableObject
{
    private readonly ShellServices _services;
    private readonly HashSet<string> _demoHidden = new(StringComparer.OrdinalIgnoreCase);

    public SettingsViewModel(ShellServices services)
    {
        _services = services;
        _themeIndex = UserPreferences.UiTheme switch { "Light" => 1, "Dark" => 2, _ => 0 };
        _ticketBadges = UserPreferences.TicketsBadgesEnabled(managedDefault: true);
        _loadExternalImages = UserPreferences.TicketsLoadExternalImages;
        RefreshModules();
    }

    /// <summary>Raised after a module is switched on or off, so the tab bar can rebuild.</summary>
    public static event Action? ModulesChanged;

    /// <summary>Tell the tab bar the modules changed, as the setup wizard does after saving.</summary>
    internal static void RaiseModulesChanged() => ModulesChanged?.Invoke();

    /// <summary>Raised with Light, Dark or System when the theme changes.</summary>
    public static event Action<string>? ThemeChanged;

    public bool IsDemo => _services.DemoMode;

    /// <summary>An edition that fixes its tabs (TicketsMate has one) has no module switches.</summary>
    public bool ShowsModules => AppEdition.Current.HasSettingsSection(SettingsSection.Modules);

    // MARK: - General

    public ObservableCollection<ModuleRowViewModel> Modules { get; } = new();

    private IReadOnlySet<string> Hidden => IsDemo ? _demoHidden : UserPreferences.HiddenModules;

    internal void SetModuleShown(string tag, bool shown)
    {
        if (IsDemo)
        {
            if (shown) _demoHidden.Remove(tag);
            else if (!AppModules.Tabs.Where(t => t.Tag != tag).All(t => _demoHidden.Contains(t.Tag))) _demoHidden.Add(tag);
        }
        else
        {
            UserPreferences.SetModuleShown(tag, shown);
        }
        RefreshModules();
        ModulesChanged?.Invoke();
    }

    private void RefreshModules()
    {
        var rows = ModuleRows.Build(_services.Config, Hidden, HasEnrollmentOrganizations());
        Modules.Clear();
        foreach (var row in rows) Modules.Add(new ModuleRowViewModel(this, row));
    }

    /// <summary>Whether an Apple School or Business Manager profile is stored, so Enrollment counts as set up.</summary>
    private bool HasEnrollmentOrganizations()
    {
        if (IsDemo) return false;
        try { return new Core.Services.Devices.AppleOrgCredentialStore().Profiles().Count > 0; }
        catch (Exception) { return false; }
    }

    /// <summary>Where the configuration is read from.</summary>
    public string ConfigurationStore => $@"HKCU\{AppEdition.Current.UserRegistryPath}";

    // MARK: - Setup wizard

    /// <summary>Open the setup wizard over the window.</summary>
    [RelayCommand]
    private async Task RunSetupWizardAsync(Microsoft.UI.Xaml.XamlRoot root)
    {
        await new SetupWizardDialog(_services.Config, _services.DemoMode) { XamlRoot = root }.ShowAsync();
        RefreshModules();
    }

    // MARK: - Appearance

    [ObservableProperty]
    private int _themeIndex;

    partial void OnThemeIndexChanged(int value)
    {
        var theme = value switch { 1 => "Light", 2 => "Dark", _ => "System" };
        if (!IsDemo) UserPreferences.SetUiTheme(theme);
        ThemeChanged?.Invoke(theme);
    }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(TextScaleLabel))]
    [NotifyPropertyChangedFor(nameof(CanResetTextScale))]
    private double _textScale = TextScaleState.Current;

    partial void OnTextScaleChanged(double value) => TextScaleState.Set(value);

    /// <summary>Readout beside the slider, for example "115%".</summary>
    public string TextScaleLabel => AppTextScale.Label(TextScale);

    public bool CanResetTextScale => !AppTextScale.IsDefault(TextScale);

    /// <summary>Follow Ctrl+Plus and Ctrl+Minus, which change the same setting from anywhere.</summary>
    internal void SyncTextScale() => TextScale = TextScaleState.Current;

    [RelayCommand]
    private void ResetTextScale() => TextScale = AppTextScale.Default;

    [ObservableProperty]
    private bool _ticketBadges;

    partial void OnTicketBadgesChanged(bool value)
    {
        if (!IsDemo) UserPreferences.SetTicketsBadgesEnabled(value);
    }

    [ObservableProperty]
    private bool _loadExternalImages;

    partial void OnLoadExternalImagesChanged(bool value)
    {
        if (!IsDemo) UserPreferences.SetTicketsLoadExternalImages(value);
    }

    // MARK: - About

    public string AppName => AppEdition.Current.Name;
    public string Tagline => AppAbout.Tagline(AppEdition.Current);
    public string Repository => AppAbout.Repository;
    public Uri RepositoryUri => new("https://" + AppAbout.Repository);
    public string Version => AppAbout.Version(typeof(App).Assembly);
    public string Platform => AppAbout.Platform;
    public string Runtime => AppAbout.Runtime;
    public IReadOnlyList<RelatedProject> RelatedProjects { get; } =
        AppAbout.RelatedProjects.Select(p => new RelatedProject(p.Name, p.Description, new Uri(p.Url))).ToList();
    public string AuthorName => AppAbout.AuthorName;
    public string AuthorDetails => string.Join(Environment.NewLine, AppAbout.AuthorLines);
    public IReadOnlyList<RelatedProject> AuthorLinks { get; } =
        AppAbout.AuthorLinks.Select(l => new RelatedProject(l.Label, l.Display, new Uri(l.Url))).ToList();

    [RelayCommand]
    private void CopyVersionInfo()
    {
        var package = new Windows.ApplicationModel.DataTransfer.DataPackage();
        package.SetText(AppAbout.VersionInfo(AppEdition.Current, typeof(App).Assembly));
        Windows.ApplicationModel.DataTransfer.Clipboard.SetContent(package);
    }
}

/// <summary>One module switch.</summary>
public sealed partial class ModuleRowViewModel : ObservableObject
{
    private readonly SettingsViewModel _owner;

    public ModuleRowViewModel(SettingsViewModel owner, ModuleRow row)
    {
        _owner = owner;
        Row = row;
        _shown = row.Shown;
    }

    public ModuleRow Row { get; }
    public string Title => Row.Title;
    public string Subtitle => Row.Subtitle;
    public string Glyph => Row.Glyph;
    public string ToggleTip => Row.ToggleTip;

    /// <summary>The Settings section that sets this module up, when it is on but not set up.</summary>
    public string ConfigureSection => Row.ConfigurePane switch
    {
        null => "",
        // The WPF page keeps connection fields under Authentication; here they are their own section.
        "Authentication" => "Connections",
        var pane => pane,
    };

    public bool CanConfigure => ConfigureSection.Length > 0;
    public string ConfigureAutomationId => $"SettingsModule{Row.Tag}Configure";
    public string AutomationId => $"SettingsModule{Row.Tag}";

    [ObservableProperty]
    private bool _shown;

    partial void OnShownChanged(bool value)
    {
        if (value != Row.Shown) _owner.SetModuleShown(Row.Tag, value);
    }
}

/// <summary>A linked project or profile in About.</summary>
public sealed record RelatedProject(string Name, string Description, Uri Url);
