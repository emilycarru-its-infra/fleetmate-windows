using System.Reflection;
using FleetMate.Core.Models;

namespace FleetMate.Core.Config;

/// <summary>
/// The names of the Settings sections an edition can leave out. General,
/// Authentication, Connections, Appearance and About are not listed: every
/// edition shows them.
/// </summary>
public static class SettingsSection
{
    public const string Modules = "Modules";
    public const string Manage = "Manage";
    public const string Enrollment = "Enrollment";
    public const string Terminal = "Terminal";
    public const string Repositories = "Repositories";
    public const string Graph = "Graph";
    public const string DevOps = "DevOps";
    public const string Snipe = "Snipe";
    public const string ReportMate = "ReportMate";
    public const string Handbook = "Handbook";
    public const string Teams = "Teams";

    /// <summary>The sections an edition may leave out; any other section is always shown.</summary>
    public static readonly IReadOnlyList<string> Optional =
        new[] { Modules, Manage, Enrollment, Terminal, Repositories, Graph, DevOps, Snipe, ReportMate, Handbook, Teams };
}

/// <summary>What a <c>&lt;scheme&gt;:</c> link can open in an edition.</summary>
public enum EditionLinkRoutes
{
    /// <summary>Every FleetMate route (pull, commit, pipeline, workitem, issue, device, asset, ticket, user, group, reporting, open).</summary>
    Every,

    /// <summary><c>&lt;scheme&gt;://ticket/&lt;id&gt;</c> and nothing else.</summary>
    TicketOnly,

    /// <summary>
    /// <c>&lt;scheme&gt;://&lt;tab&gt;</c> opens a tab, and the FleetMate routes
    /// open where the edition has a working tab for them. The app's own links
    /// (search results, Recent Activity) are written as <c>fleetmate:</c>, so
    /// that form is read too.
    /// </summary>
    Tabs,
}

/// <summary>
/// Which app this build is, as data. FleetMate shows every tab; each focused
/// edition (TicketsMate, InfraMate, ArchMate) is the same source built with
/// <c>-p:Edition=&lt;name&gt;</c>, which names the exe and stamps
/// <c>[AssemblyMetadata("FleetMateEdition", "&lt;name&gt;")]</c> on it. Each
/// edition keeps its own settings, policy key, link scheme and single-instance
/// lock, so they install and run side by side.
///
/// Code never asks "is this TicketsMate"; it asks the definition: does the
/// edition have a tab, keep a module, show a Settings section. A new edition
/// is one more definition in <see cref="All"/> and its name in
/// <c>Editions.props</c> (see the README).
/// </summary>
public sealed class AppEdition
{
    /// <summary>The AssemblyMetadata key the GUI exe declares its edition under.</summary>
    public const string MetadataKey = "FleetMateEdition";

    public static readonly AppEdition FleetMate = new()
    {
        Name = "FleetMate",
        LinkScheme = "fleetmate",
        UserFolderName = ".fleetmate",
        Tagline = "Unified fleet management for Windows",
        InboxHelperExecutable = "fleetmate-inbox.exe",
        MachineConfigPath = @"C:\ProgramData\Cimian\fleetmate.yaml",
        WelcomeBody = "FleetMate brings devices, inventory, projects, tickets and reporting together. This takes a minute: choose the tabs you want, point them at your services, and sign in to az and gh.",
        WelcomeNote = "FleetMate never stores a password or client secret. Services sign in with your Windows account, az or gh.",
    };

    public static readonly AppEdition TicketsMate = new()
    {
        Name = "TicketsMate",
        LinkScheme = "ticketsmate",
        UserFolderName = ".ticketsmate",
        LogFolder = "Logs",
        Tagline = "Service desk tickets for Windows",
        TabList = new[] { EditionTab.Module("Tickets") },
        LaunchTab = "Tickets",
        LinkRoutes = EditionLinkRoutes.TicketOnly,
        Modules = new[] { "Tickets" },
        SignInSystems = new[] { AuthSystemId.Tdx },
        ProbesCliAccounts = false,
        SetupSteps = new[] { SetupWizardPlan.Welcome, SetupWizardPlan.Connections, SetupWizardPlan.Summary },
        SettingsSections = Array.Empty<string>(),
        TicketsBadgesDefault = true,
        InboxHelperExecutable = "TicketsMate-inbox.exe",
        WelcomeBody = "TicketsMate is your TeamDynamix service desk. This takes a minute: point it at your TeamDynamix site.",
        WelcomeNote = "TicketsMate never stores a password. It signs in with your Windows account.",
    };

    /// <summary>
    /// The infrastructure edition: Development and Projects, and read-only
    /// tabs for what runs underneath, each a placeholder until it is connected.
    /// </summary>
    public static readonly AppEdition InfraMate = new()
    {
        Name = "InfraMate",
        LinkScheme = "inframate",
        UserFolderName = ".inframate",
        LogFolder = "Logs",
        Tagline = "Infrastructure at a glance for Windows",
        TabList = new[]
        {
            EditionTab.Module("Development"),
            EditionTab.Module("Projects"),
            EditionTab.Placeholder("Inventory", "Inventory", "\uE7B8",
                "Assets, read from the inventory service.",
                "Search and filter assets, and open one for its history.", "Not connected yet."),
            EditionTab.Placeholder("Identity", "Identity", "\uE716",
                "Users, groups and app registrations.",
                "Read through a short-lived elevated session, never a stored secret.", "Not connected yet."),
            EditionTab.Placeholder("Tenant", "Tenant", "\uE753",
                "The cloud tenant: mail, files and collaboration, plus the security and compliance services.",
                "Service health, policies and alerts in one read-only place.", "Not connected yet."),
            EditionTab.Placeholder("Servers", "Servers", "\uEDA2",
                "Hypervisors, storage, hosted sites and configuration management.",
                "What is running, where, and whether it is healthy.", "Not connected yet."),
            EditionTab.Placeholder("Network", "Network", "\uE968",
                "Network controllers and DNS and IP address management.",
                "Controllers, address space and name records.", "Not connected yet."),
        },
        LinkRoutes = EditionLinkRoutes.Tabs,
        Modules = new[] { "Development", "Projects" },
        SignInSystems = new[] { AuthSystemId.DevOps, AuthSystemId.GitHub },
        SetupSteps = new[] { SetupWizardPlan.Welcome, SetupWizardPlan.Connections, "Development", SetupWizardPlan.Repositories, SetupWizardPlan.Summary },
        SettingsSections = new[] { SettingsSection.Terminal, SettingsSection.Repositories, SettingsSection.DevOps, SettingsSection.Handbook },
        SharesTdxSession = false,
        FollowsRegistrySurfaces = true,
        WelcomeBody = "InfraMate brings development, projects and a read-only view of the infrastructure together. This takes a minute: point it at your project boards, and sign in to az and gh.",
        WelcomeNote = "InfraMate never stores a password or client secret. Services sign in with your Windows account, az or gh.",
    };

    /// <summary>
    /// The architecture edition: Development and Projects, and placeholder
    /// tabs for the applications, the architecture and the data work.
    /// </summary>
    public static readonly AppEdition ArchMate = new()
    {
        Name = "ArchMate",
        LinkScheme = "archmate",
        UserFolderName = ".archmate",
        LogFolder = "Logs",
        Tagline = "Solutions architecture for Windows",
        TabList = new[]
        {
            EditionTab.Module("Development"),
            EditionTab.Module("Projects"),
            EditionTab.Placeholder("Applications", "Applications", "\uE71D",
                "The enterprise applications.", "Not built yet."),
            EditionTab.Placeholder("Architecture", "Architecture", "\uE825",
                "Solutions architecture.", "Not built yet."),
            EditionTab.Placeholder("DataIR", "Data & IR", "\uE9D2",
                "Data and institutional research.", "Not built yet."),
        },
        LinkRoutes = EditionLinkRoutes.Tabs,
        Modules = new[] { "Development", "Projects" },
        SignInSystems = new[] { AuthSystemId.DevOps, AuthSystemId.GitHub },
        SetupSteps = new[] { SetupWizardPlan.Welcome, SetupWizardPlan.Connections, "Development", SetupWizardPlan.Repositories, SetupWizardPlan.Summary },
        SettingsSections = new[] { SettingsSection.Terminal, SettingsSection.Repositories, SettingsSection.DevOps, SettingsSection.Handbook },
        SharesTdxSession = false,
        FollowsRegistrySurfaces = true,
        WelcomeBody = "ArchMate brings development, projects and the architecture work together. This takes a minute: point it at your project boards, and sign in to az and gh.",
        WelcomeNote = "ArchMate never stores a password or client secret. Services sign in with your Windows account, az or gh.",
    };

    /// <summary>Every edition this source builds, FleetMate first.</summary>
    public static readonly IReadOnlyList<AppEdition> All = new[] { FleetMate, TicketsMate, InfraMate, ArchMate };

    /// <summary>
    /// The edition of the running exe. The CLI, the tests and any exe without
    /// the metadata are FleetMate.
    /// </summary>
    public static AppEdition Current { get; } = FromMetadata(ReadEntryMetadata());

    private AppEdition() { }

    /// <summary>The app's name, shown in titles and used for its settings, folders and registry keys. A focused edition builds as <c>&lt;Name&gt;.exe</c>.</summary>
    public string Name { get; private init; } = "";

    /// <summary>The icon file under Assets, which the exe and its window carry.</summary>
    public string IconFile => Name + ".ico";

    /// <summary>Each edition owns its protocol; the apps never compete for links.</summary>
    public string LinkScheme { get; private init; } = "";

    /// <summary>The per-user folder name under the profile, for config.yaml and .env.</summary>
    public string UserFolderName { get; private init; } = "";

    /// <summary>
    /// A folder under <see cref="LocalAppDataDirectory"/> that holds the logs,
    /// or null when the logs live in <see cref="UserDirectory"/>.
    /// </summary>
    public string? LogFolder { get; private init; }

    /// <summary>The line under the app name in About.</summary>
    public string Tagline { get; private init; } = "";

    /// <summary>The machine-wide config file this edition also reads, or null for none.</summary>
    public string? MachineConfigPath { get; private init; }

    /// <summary>
    /// The tabs this edition carries, in tab-bar order, or null for every
    /// module's tab in <see cref="AppTabs.Order"/> (the operator can hide
    /// some). Placeholders among them are shown but are not modules.
    /// </summary>
    public IReadOnlyList<EditionTab>? TabList
    {
        get => _tabList;
        private init
        {
            _tabList = value;
            _tabs = value?.Select(t => t.Tag).ToList();
        }
    }

    private readonly IReadOnlyList<EditionTab>? _tabList;
    private readonly IReadOnlyList<string>? _tabs;

    /// <summary>The tags of <see cref="TabList"/>, or null for every tab.</summary>
    public IReadOnlyList<string>? Tabs => _tabs;

    /// <summary>What this edition's links open.</summary>
    public EditionLinkRoutes LinkRoutes { get; private init; } = EditionLinkRoutes.Every;

    /// <summary>The tab the app opens on when it is showing.</summary>
    public string LaunchTab { get; private init; } = "Development";

    /// <summary>The modules this edition keeps configured, or null for all. Everything else is cleared from its config.</summary>
    public IReadOnlyList<string>? Modules { get; private init; }

    /// <summary>The sign-in systems the auth panel always lists, or null for the full set. Only these are probed.</summary>
    public IReadOnlyList<AuthSystemId>? SignInSystems { get; private init; }

    /// <summary>Whether the az and gh accounts are read.</summary>
    public bool ProbesCliAccounts { get; private init; } = true;

    /// <summary>The setup wizard's fixed steps, or null to compute them from the chosen modules.</summary>
    public IReadOnlyList<string>? SetupSteps { get; private init; }

    /// <summary>The optional <see cref="SettingsSection"/>s this edition shows, or null for all of them.</summary>
    public IReadOnlyList<string>? SettingsSections { get; private init; }

    /// <summary>Whether Tickets badges are on until the operator says otherwise.</summary>
    public bool TicketsBadgesDefault { get; private init; }

    /// <summary>Whether the edition reads and writes the TeamDynamix session the other editions share.</summary>
    public bool SharesTdxSession { get; private init; } = true;

    /// <summary>
    /// Whether Development and Projects list only what the edition's agent
    /// registry marks for them (its <c>surfaces</c>), as the Mac edition does.
    /// FleetMate shows everything it is configured for.
    /// </summary>
    public bool FollowsRegistrySurfaces { get; private init; }

    /// <summary>The background inbox helper's exe name, or null when the edition has none (its supervisor then does nothing).</summary>
    public string? InboxHelperExecutable { get; private init; }

    /// <summary>The setup wizard's welcome text and its one-line note.</summary>
    public string WelcomeBody { get; private init; } = "";
    public string WelcomeNote { get; private init; } = "";

    /// <summary>
    /// Whether the edition carries <paramref name="tag"/> as a working tab: a
    /// module's page, not a placeholder. Search, Recent Activity and links ask this.
    /// </summary>
    public bool HasTab(string tag) => TabList?.Any(t => t.Tag == tag && !t.IsPlaceholder) ?? true;

    /// <summary>The edition's own tab <paramref name="tag"/>, placeholder or not, or null.</summary>
    public EditionTab? TabFor(string tag) => TabList?.FirstOrDefault(t => t.Tag == tag);

    public bool KeepsModule(string tag) => Modules?.Contains(tag) ?? true;

    public bool HasSettingsSection(string section) =>
        SettingsSections is null || !SettingsSection.Optional.Contains(section) || SettingsSections.Contains(section);

    /// <summary>True when the edition has one tab, so no tab bar, scope chip or module switches.</summary>
    public bool HasSingleTab => TabList is { Count: 1 };

    /// <summary>The operator can choose which tabs show (the edition does not fix them).</summary>
    public bool OperatorChoosesTabs => TabList is null;

    /// <summary>The coding-agent terminal exists wherever the Development tab does.</summary>
    public bool HasAgentTerminal => HasTab("Development");

    /// <summary>The sign-in panel lists every system, not a fixed few.</summary>
    public bool ListsEverySignIn => SignInSystems is null;

    /// <summary>
    /// <paramref name="hidden"/> plus every module this edition does not keep,
    /// which is what its setup wizard and Settings treat as switched off.
    /// </summary>
    public IReadOnlySet<string> EffectiveHidden(IReadOnlySet<string> hidden) =>
        Modules is null
            ? hidden
            : new HashSet<string>(AppModules.All.Select(m => m.Tag).Where(t => !Modules.Contains(t)), StringComparer.OrdinalIgnoreCase);

    /// <summary>The operator's own settings and endpoints, under HKCU.</summary>
    public string UserRegistryPath => $@"SOFTWARE\{Name}";

    /// <summary>Where Intune or Group Policy writes managed settings, under HKLM or HKCU.</summary>
    public string PolicyRegistryPath => $@"SOFTWARE\Policies\{Name}";

    /// <summary>The per-user folder for config.yaml and .env, and FleetMate's debug.log.</summary>
    public string UserDirectory => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), UserFolderName);

    /// <summary>The per-user local application data folder.</summary>
    public string LocalAppDataDirectory => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), Name);

    /// <summary>
    /// Where the desktop app writes its logs, debug.log included: the
    /// <see cref="LogFolder"/> under local app data when the edition has one,
    /// apart from every FleetMate and Managed* log folder, otherwise
    /// <see cref="UserDirectory"/>.
    /// </summary>
    public string LogDirectory => LogFolder is null
        ? UserDirectory
        : Path.Combine(LocalAppDataDirectory, LogFolder);

    /// <summary>The tabs of <paramref name="order"/> this edition carries as working tabs.</summary>
    public IReadOnlyList<string> TabsIn(IReadOnlyList<string> order) =>
        TabList is null ? order : order.Where(HasTab).ToList();

    /// <summary>The other editions that share the TeamDynamix session with this one.</summary>
    public IReadOnlyList<AppEdition> TdxPeers =>
        SharesTdxSession ? All.Where(e => e.SharesTdxSession && !ReferenceEquals(e, this)).ToList() : Array.Empty<AppEdition>();

    /// <summary>An unknown or missing value is FleetMate, so an exe built before the key keeps working.</summary>
    public static AppEdition FromMetadata(string? value) =>
        All.FirstOrDefault(e => string.Equals(value, e.Name, StringComparison.OrdinalIgnoreCase)) ?? FleetMate;

    private static string? ReadEntryMetadata()
    {
        try
        {
            return Assembly.GetEntryAssembly()?
                .GetCustomAttributes<AssemblyMetadataAttribute>()
                .FirstOrDefault(a => a.Key == MetadataKey)?.Value;
        }
        catch
        {
            return null;
        }
    }

    public override string ToString() => Name;
}
