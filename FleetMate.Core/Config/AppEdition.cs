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

/// <summary>
/// Which app this build is, as data. FleetMate shows every tab; each focused
/// edition (TicketsMate today) is the same source built with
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
        Tabs = new[] { "Tickets" },
        LaunchTab = "Tickets",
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

    /// <summary>Every edition this source builds, FleetMate first.</summary>
    public static readonly IReadOnlyList<AppEdition> All = new[] { FleetMate, TicketsMate };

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

    /// <summary>The tabs this edition carries at all, or null for every tab (the operator can hide some).</summary>
    public IReadOnlyList<string>? Tabs { get; private init; }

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

    /// <summary>The background inbox helper's exe name.</summary>
    public string InboxHelperExecutable { get; private init; } = "";

    /// <summary>The setup wizard's welcome text and its one-line note.</summary>
    public string WelcomeBody { get; private init; } = "";
    public string WelcomeNote { get; private init; } = "";

    public bool HasTab(string tag) => Tabs?.Contains(tag) ?? true;

    public bool KeepsModule(string tag) => Modules?.Contains(tag) ?? true;

    public bool HasSettingsSection(string section) =>
        SettingsSections is null || !SettingsSection.Optional.Contains(section) || SettingsSections.Contains(section);

    /// <summary>True when the edition has one tab, so no tab bar, scope chip or module switches.</summary>
    public bool HasSingleTab => Tabs is { Count: 1 };

    /// <summary>The operator can choose which tabs show (the edition does not fix them).</summary>
    public bool OperatorChoosesTabs => Tabs is null;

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

    /// <summary>The tabs of <paramref name="order"/> this edition carries at all.</summary>
    public IReadOnlyList<string> TabsIn(IReadOnlyList<string> order) =>
        Tabs is null ? order : order.Where(Tabs.Contains).ToList();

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
