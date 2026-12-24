using Microsoft.Win32;
using YamlDotNet.Serialization;
using YamlDotNet.Serialization.NamingConventions;
using Serilog;
using FleetMate.Core.Models;
using FleetMate.Core.Models.Devices;
using FleetMate.Core.Models.Identity;
using FleetMate.Core.Config;
using FleetMate.Core.Services;
using FleetMate.Core.Models.Tickets;
using FleetMate.Core.Models.Projects;

namespace FleetMate.Core.Config;

/// <summary>
/// Configuration for FleetMate
///
/// Credentials are loaded in order of precedence:
/// 1. Environment variables (highest priority, for CI/CD)
/// 2. Windows Registry (HKCU\SOFTWARE\FleetMate) - for developer workstations
/// 3. .env files (legacy fallback)
/// 4. Config YAML files (default values)
///
/// Required Environment Variables:
/// - REPORTMATE_URL: ReportMate API base URL
/// - REPORTMATE_PASSPHRASE: ReportMate API passphrase
/// - SNIPE_URL: Snipe-IT instance URL
/// - SNIPE_API_KEY: Snipe-IT API key
/// - GRAPH_TENANT_ID: Azure AD tenant ID for Microsoft Graph
/// - GRAPH_CLIENT_ID: Azure AD application client ID
/// - GRAPH_CLIENT_SECRET: Azure AD application client secret (optional, uses Azure CLI SSO if not set)
/// - AZDEVOPS_URL: Azure DevOps host (defaults to a neutral placeholder)
/// - DEVOPS_ORGANIZATION: Azure DevOps organization name
/// - DEVOPS_PROJECT: Azure DevOps project name
/// - DEVOPS_CLIENT_ID: Azure AD app client ID for OAuth2 SSO (optional)
/// - DEVOPS_TENANT_ID: Azure AD tenant ID for OAuth2 SSO (optional)
/// NOTE: NO PAT (Personal Access Token) — Azure DevOps uses SSO only.
/// - TDX_BASE_URL: TeamDynamix Web API base URL
/// - TDX_APP_ID: TeamDynamix application ID
/// - TDX_USERNAME: TeamDynamix username (for regular auth)
/// - TDX_PASSWORD: TeamDynamix password (for regular auth)
/// - TDX_BEID: TeamDynamix BEID (for admin auth)
/// - TDX_WEB_SERVICES_KEY: TeamDynamix web services key (for admin auth)
/// - SSH_HOST: SSH host for remote operations
/// - SSH_USER: SSH username
/// - SSH_KEY_PATH: Path to SSH private key
/// </summary>
public class FleetMateConfig
{
    // Registry path for FleetMate credentials (OMA-URI style CSP path)
    private static string RegistryPath => AppEdition.Current.UserRegistryPath;
    
    // ReportMate API settings
    public string? ReportMateUrl { get; set; }

    /// <summary>
    /// Legacy shared-secret auth. Deprecated: ReportMate authenticates with an
    /// Entra bearer minted off the operator's own sign-in
    /// (<see cref="ReportMateOidcAudience"/>). Kept only so an unmigrated config
    /// keeps working, and ignored whenever an audience is set.
    /// </summary>
    [Obsolete("ReportMate uses Entra SSO (reportmate_oidc_audience). Shared passphrases are being retired.")]
    public string? ReportMatePassphrase { get; set; }

    // Snipe-IT API settings
    public string? SnipeUrl { get; set; }

    // Knowledge sources FleetMate keeps its own up-to-date copy of (macOS parity).
    /// <summary>Clone URL of the Handbook repository (a Hugo site). Unset hides every Handbook feature.</summary>
    public string? HandbookRepoUrl { get; set; }

    /// <summary>Where staff read the published Handbook, for opening a page on the site.</summary>
    public string? HandbookSiteUrl { get; set; }

    /// <summary>Clone URL of the agents hub repository, whose <c>agents/</c> folder is the Development › Skills segment.</summary>
    public string? AgentsHubRepoUrl { get; set; }

    /// <summary>
    /// Legacy shared-secret auth. Deprecated in favour of Entra SSO — see
    /// <see cref="SnipeOidcAudience"/>. Ignored whenever an audience is set.
    /// </summary>
    [Obsolete("Snipe-IT uses Entra SSO (snipe_oidc_audience). API keys are being retired.")]
    public string? SnipeApiKey { get; set; }

    // --- Entra SSO (secretless) ---------------------------------------------
    //
    // Every resource API FleetMate talks to authenticates as the operator, with a
    // short-lived Entra token brokered from their Windows sign-in. The audience
    // identifies the target API; the operator's role assignment on that API is
    // what grants access, so nothing here is a secret.

    /// <summary>Entra audience for the ReportMate API.</summary>
    public string? ReportMateOidcAudience { get; set; }

    /// <summary>Entra audience for the Snipe-IT API.</summary>
    public string? SnipeOidcAudience { get; set; }

    /// <summary>
    /// Client ID FleetMate presents to the broker. Defaults to the Azure CLI's
    /// public client so tenants that already consented keep working.
    /// </summary>
    public string? EntraClientId { get; set; }

    // --- Inventory backend ------------------------------------------------------

    /// <summary>
    /// Which inventory system <c>fleetmate inventory</c> talks to: <c>snipe</c>
    /// (default) or <c>cellarum</c>. One switch moves every inventory operation
    /// across; the operation names stay the same. config.yaml
    /// <c>inventory_backend</c>, registry or policy <c>InventoryBackend</c>, or
    /// <c>FLEETMATE_INVENTORY_BACKEND</c>.
    /// </summary>
    public string? InventoryBackend { get; set; }

    /// <summary>Cellarum deployment root (with or without <c>/api/v1</c>).</summary>
    public string? CellarumUrl { get; set; }

    /// <summary>Where Ledgine's web app is served, for "Open in Ledgine" links.</summary>
    public string? LedgineWebUrl { get; set; }

    /// <summary>Entra audience for a Cellarum bearer token minted off the operator's sign-in.</summary>
    public string? CellarumOidcAudience { get; set; }

    /// <summary>Scoped Cellarum API key, sent as X-API-Key when no audience is set. A secret.</summary>
    public string? CellarumApiKey { get; set; }

    [YamlMember(Alias = "inventory_backend", ApplyNamingConventions = false)]
    public string? InventoryBackendSetting
    {
        get => null;
        set { if (!string.IsNullOrWhiteSpace(value)) InventoryBackend = value; }
    }

    [YamlMember(Alias = "cellarum_url", ApplyNamingConventions = false)]
    public string? CellarumUrlSetting
    {
        get => null;
        set { if (!string.IsNullOrWhiteSpace(value)) CellarumUrl = value; }
    }

    /// <summary><c>ledgine_url</c>, the name <c>cellarum_url</c> has now.</summary>
    [YamlMember(Alias = "ledgine_url", ApplyNamingConventions = false)]
    public string? LedgineUrlSetting
    {
        get => null;
        set { if (!string.IsNullOrWhiteSpace(value)) CellarumUrl = value; }
    }

    [YamlMember(Alias = "ledgine_web_url", ApplyNamingConventions = false)]
    public string? LedgineWebUrlSetting
    {
        get => null;
        set { if (!string.IsNullOrWhiteSpace(value)) LedgineWebUrl = value; }
    }

    [YamlMember(Alias = "cellarum_oidc_audience", ApplyNamingConventions = false)]
    public string? CellarumOidcAudienceSetting
    {
        get => null;
        set { if (!string.IsNullOrWhiteSpace(value)) CellarumOidcAudience = value; }
    }

    /// <summary><c>ledgine_oidc_audience</c>, the name <c>cellarum_oidc_audience</c> has now.</summary>
    [YamlMember(Alias = "ledgine_oidc_audience", ApplyNamingConventions = false)]
    public string? LedgineOidcAudienceSetting
    {
        get => null;
        set { if (!string.IsNullOrWhiteSpace(value)) CellarumOidcAudience = value; }
    }

    /// <summary><c>ledgine_api_key</c>, the name <c>cellarum_api_key</c> has now.</summary>
    [YamlMember(Alias = "ledgine_api_key", ApplyNamingConventions = false)]
    public string? LedgineApiKeySetting
    {
        get => null;
        set { if (!string.IsNullOrWhiteSpace(value)) CellarumApiKey = value; }
    }

    [YamlMember(Alias = "cellarum_api_key", ApplyNamingConventions = false)]
    public string? CellarumApiKeySetting
    {
        get => null;
        set { if (!string.IsNullOrWhiteSpace(value)) CellarumApiKey = value; }
    }

    /// <summary>True when Snipe-IT is set up to authenticate via Entra SSO.</summary>
    public bool SnipeUsesOidc => !string.IsNullOrWhiteSpace(SnipeOidcAudience);

    /// <summary>
    /// The inventory system the apps, the CLI and agents use. Snipe-IT when
    /// <c>inventory_backend</c> is unset; an unreadable value also keeps
    /// Snipe-IT, as before the setting existed (<c>fleetmate inventory</c> reports it).
    /// </summary>
    public FleetMate.Core.Services.Inventory.InventoryBackend SelectedInventoryBackend =>
        FleetMate.Core.Services.Inventory.InventoryBackends.Parse(InventoryBackend)
        ?? FleetMate.Core.Services.Inventory.InventoryBackend.Snipe;

    /// <summary>True while Snipe-IT is the selected inventory backend.</summary>
    public bool UsesSnipeInventory => SelectedInventoryBackend == FleetMate.Core.Services.Inventory.InventoryBackend.Snipe;

    /// <summary>
    /// Ledgine is reachable: a URL and the operator's Entra audience (or a
    /// scoped key). The audience reuses the operator's own sign-in.
    /// </summary>
    public bool IsLedgineConfigured =>
        !string.IsNullOrWhiteSpace(CellarumUrl)
        && (!string.IsNullOrWhiteSpace(CellarumOidcAudience) || !string.IsNullOrWhiteSpace(CellarumApiKey));

    /// <summary>
    /// Snipe-IT has an address and is the selected backend. False whenever
    /// another inventory backend is selected, so nothing that checks it
    /// reaches Snipe-IT or asks for its sign-in.
    /// </summary>
    public bool IsSnipeConfigured => UsesSnipeInventory && !string.IsNullOrWhiteSpace(SnipeUrl);

    /// <summary>The selected inventory backend has the address it needs.</summary>
    public bool IsInventoryConfigured => UsesSnipeInventory ? IsSnipeConfigured : IsLedgineConfigured;

    /// <summary>True when ReportMate is set up to authenticate via Entra SSO.</summary>
    public bool ReportMateUsesOidc => !string.IsNullOrWhiteSpace(ReportMateOidcAudience);

    // --- Teams channel-message search ----------------------------------------

    /// <summary>
    /// Base URL of the Teams channel-message search API (<c>fleetmate teams</c>).
    /// Unset turns Teams search off. config.yaml <c>teams_api_url</c>, registry or
    /// policy <c>TeamsApiUrl</c>, or <c>FLEETMATE_TEAMS_API_URL</c>.
    /// </summary>
    public string? TeamsApiUrl { get; set; }

    /// <summary>
    /// Scope (or audience) the operator's Entra token is minted for when calling
    /// that API, such as <c>&lt;application id URI&gt;/.default</c>. config.yaml
    /// <c>teams_api_scope</c>, registry or policy <c>TeamsApiScope</c>, or
    /// <c>FLEETMATE_TEAMS_API_SCOPE</c>.
    /// </summary>
    public string? TeamsApiScope { get; set; }

    /// <summary>
    /// Declared purpose sent with every Teams search request as
    /// <c>X-Vantage-Purpose</c>. config.yaml <c>teams_api_purpose</c>, registry or
    /// policy <c>TeamsApiPurpose</c>, or <c>FLEETMATE_TEAMS_API_PURPOSE</c>; unset
    /// uses the service's default.
    /// </summary>
    public string? TeamsApiPurpose { get; set; }

    /// <summary>
    /// Extra hosts whose links in Teams search results may be opened or printed, beside the
    /// Microsoft Teams and SharePoint hosts allowed by default; comma separated, a leading
    /// <c>*.</c> or a bare domain also allows its subdomains. config.yaml
    /// <c>teams_link_hosts</c>, registry or policy <c>TeamsLinkHosts</c>, or
    /// <c>FLEETMATE_TEAMS_LINK_HOSTS</c>.
    /// </summary>
    public string? TeamsLinkHosts { get; set; }

    /// <summary>The team ID selected when Teams first opens; unset searches all indexed teams.</summary>
    public string? TeamsDefaultTeam { get; set; }

    /// <summary>Channel IDs pinned above the full channel list, comma or newline separated.</summary>
    public string? TeamsDefaultChannels { get; set; }

    [YamlMember(Alias = "teams_default_team", ApplyNamingConventions = false)]
    public string? TeamsDefaultTeamSetting
    {
        get => TeamsDefaultTeam;
        set => TeamsDefaultTeam = value;
    }

    [YamlMember(Alias = "teams_default_channels", ApplyNamingConventions = false)]
    public string? TeamsDefaultChannelsSetting
    {
        get => TeamsDefaultChannels;
        set => TeamsDefaultChannels = value;
    }

    [YamlMember(Alias = "teams_link_hosts", ApplyNamingConventions = false)]
    public string? TeamsLinkHostsSetting
    {
        get => null;
        set { if (!string.IsNullOrWhiteSpace(value)) TeamsLinkHosts = value; }
    }

    [YamlMember(Alias = "teams_api_purpose", ApplyNamingConventions = false)]
    public string? TeamsApiPurposeSetting
    {
        get => null;
        set { if (!string.IsNullOrWhiteSpace(value)) TeamsApiPurpose = value; }
    }

    [YamlMember(Alias = "teams_api_url", ApplyNamingConventions = false)]
    public string? TeamsApiUrlSetting
    {
        get => null;
        set { if (!string.IsNullOrWhiteSpace(value)) TeamsApiUrl = value; }
    }

    [YamlMember(Alias = "teams_api_scope", ApplyNamingConventions = false)]
    public string? TeamsApiScopeSetting
    {
        get => null;
        set { if (!string.IsNullOrWhiteSpace(value)) TeamsApiScope = value; }
    }


    // Deployment repo paths (relative to repo root or absolute)
    public string DeploymentPath { get; set; } = "deployment";
    public string PkgsinfoPath { get; set; } = "deployment/pkgsinfo";
    public string PkgsPath { get; set; } = "deployment/pkgs";
    public string ManifestsPath { get; set; } = "deployment/manifests";
    public string CatalogsPath { get; set; } = "deployment/catalogs";
    
    // Quality control paths
    public string QualityPath { get; set; } = "quality";
    public string PackagesPath { get; set; } = "packages";
    public string InstallersPath { get; set; } = "installers";

    // Cimian tooling. cimipkg builds .msi by default (.pkg/.nupkg are fallbacks);
    // sbin-installer installs .pkg/.nupkg, msiexec installs .msi.
    public string SbinInstallerPath { get; set; } = @"C:\Program Files\sbin\installer.exe";
    
    // Logging. Every managed tool writes to %ProgramData%\Managed<Tool>\logs, so
    // FleetMate's own diagnostics sit under ManagedFleet with the rest of them and
    // are collected the same way. Earlier builds wrote to Cimian's log directory,
    // where they read as Cimian output, and then to a FleetMate root of their own,
    // which was nobody's convention; DefaultLogPath is resolved from ProgramData
    // rather than hardcoding a drive, which group policy can relocate.
    public static readonly string DefaultLogPath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
        "ManagedFleet", "logs");

    /// <summary>
    /// Roots earlier builds logged to. The first run after an upgrade moves any files
    /// found here into <see cref="DefaultLogPath"/> so history is not stranded in a
    /// directory nothing writes to any more.
    /// </summary>
    public static readonly string[] LegacyLogPaths =
    {
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "FleetMate", "logs"),
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "Cimian", "Logs")
    };

    // TicketsMate never logs under ManagedFleet; its logs stay in its own folder.
    public string LogPath { get; set; } = AppEdition.Current.LogFolder is null ? DefaultLogPath : AppEdition.Current.LogDirectory;

    /// <summary>
    /// One-time move of any log left in a previous root into <paramref name="destination"/>,
    /// returning how many files were moved. A name already taken at the destination is left
    /// alone, so this is safe to call on every start, and it never throws: a diagnostic log
    /// that cannot be moved must not stop the tool running.
    /// </summary>
    public static int MigrateLegacyLogs(string destination, IEnumerable<string>? legacyRoots = null)
    {
        var moved = 0;
        try
        {
            Directory.CreateDirectory(destination);
            foreach (var root in legacyRoots ?? LegacyLogPaths)
            {
                if (!Directory.Exists(root) ||
                    string.Equals(Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar),
                                  Path.GetFullPath(destination).TrimEnd(Path.DirectorySeparatorChar),
                                  StringComparison.OrdinalIgnoreCase))
                    continue;

                foreach (var file in Directory.GetFiles(root, "fleetmate-*.log"))
                {
                    try
                    {
                        var target = Path.Combine(destination, Path.GetFileName(file));
                        if (File.Exists(target)) continue;
                        File.Move(file, target);
                        moved++;
                    }
                    catch
                    {
                        // A log held open by another instance stays where it is.
                    }
                }
            }
        }
        catch
        {
            // Keeping history is nice to have; never block startup on it.
        }
        return moved;
    }
    public string LogLevel { get; set; } = "Information";
    
    // Cache settings
    public int CacheMinutes { get; set; } = 5;

    // SecureShell Configuration
    public SecureShellConfig? SecureShell { get; set; }

    // Manage tab (roster, command library, SSH and RDP session settings)
    public ManageConfig Manage { get; set; } = new();

    /// <summary>The agent terminal panel: AgentCommand, AgentAutoStart, Repos and the managed RepoDefaults.</summary>
    public TerminalSettings Terminal { get; set; } = new();

    // Azure DevOps Configuration
    public AzureDevOpsConfig? AzureDevOps { get; set; }

    // Microsoft Graph Configuration
    public GraphConfig? Graph { get; set; }

    // aze secretless elevation infrastructure (env/org-specific; no hardcoded defaults)
    public ElevationConfig? Elevation { get; set; }

    // The flat config.yaml spellings the macOS client reads (elevation_image
    // and the rest), folded into Elevation after the file is read so either
    // spelling works. Write-only: they exist for the YAML reader.
    private string? _flatElevationImage, _flatElevationResourceGroup, _flatElevationIdentityResourceGroup,
        _flatElevationTranscriptAccount, _flatElevationIdentityPrefix;

    [YamlMember(Alias = "elevation_image", ApplyNamingConventions = false)]
    public string? ElevationImageSetting { get => null; set => _flatElevationImage = value; }

    [YamlMember(Alias = "elevation_resource_group", ApplyNamingConventions = false)]
    public string? ElevationResourceGroupSetting { get => null; set => _flatElevationResourceGroup = value; }

    [YamlMember(Alias = "elevation_identity_resource_group", ApplyNamingConventions = false)]
    public string? ElevationIdentityResourceGroupSetting { get => null; set => _flatElevationIdentityResourceGroup = value; }

    [YamlMember(Alias = "elevation_transcript_account", ApplyNamingConventions = false)]
    public string? ElevationTranscriptAccountSetting { get => null; set => _flatElevationTranscriptAccount = value; }

    [YamlMember(Alias = "elevation_identity_prefix", ApplyNamingConventions = false)]
    public string? ElevationIdentityPrefixSetting { get => null; set => _flatElevationIdentityPrefix = value; }

    /// <summary>Apply the flat elevation keys read from config.yaml on top of the nested block.</summary>
    internal void FoldFlatElevationKeys()
    {
        if (_flatElevationImage == null && _flatElevationResourceGroup == null && _flatElevationIdentityResourceGroup == null
            && _flatElevationTranscriptAccount == null && _flatElevationIdentityPrefix == null) return;
        Elevation ??= new ElevationConfig();
        Elevation.Apply(_flatElevationImage, _flatElevationResourceGroup, _flatElevationIdentityResourceGroup,
            _flatElevationTranscriptAccount, _flatElevationIdentityPrefix);
    }

    // TeamDynamix Configuration
    public TdxConfig? Tdx { get; set; }
    public bool TicketsBadgesEnabled { get; set; } = AppEdition.Current.TicketsBadgesDefault;
    public string? TicketInboxLegacyServiceKey { get; set; }

    // Tasks Configuration (multi-provider task management)
    public TasksConfig? Tasks { get; set; }

    /// <summary>
    /// The GitHub provider, or defaults when none is configured. Every GitHub
    /// token source (gh CLI first) needs no config at all, so a missing
    /// <c>github:</c> block must not hide the operator's own PRs and inbox;
    /// only the owner-scoped searches need Owner/Organization.
    /// </summary>
    public GitHubProviderConfig GitHubProviderOrDefault() =>
        Tasks?.Providers?.GitHub ?? new GitHubProviderConfig();

    /// <summary>
    /// Get the repo root path (where .git folder is)
    /// </summary>
    public string? RepoRoot { get; set; }
    
    // Each edition reads its own files, and a machine-wide file only if it has one.
    private static readonly string[] ConfigLocations = new[]
        {
            Path.Combine(AppEdition.Current.UserDirectory, "config.yaml"),
            Path.Combine(AppEdition.Current.LocalAppDataDirectory, "config.yaml"),
            AppEdition.Current.MachineConfigPath,
        }
        .OfType<string>().ToArray();

    /// <summary>The configuration files this edition reads, so a running app can watch them.</summary>
    public static IReadOnlyList<string> ConfigFilePaths => ConfigLocations;

    private static readonly string EnvFile = Path.Combine(AppEdition.Current.UserDirectory, ".env");
    
    public static FleetMateConfig Load()
    {
        var config = new FleetMateConfig();
        
        // Try to find and load config file
        foreach (var location in ConfigLocations)
        {
            if (File.Exists(location))
            {
                try
                {
                    var yaml = File.ReadAllText(location);
                    var deserializer = new DeserializerBuilder()
                        .WithNamingConvention(CamelCaseNamingConvention.Instance)
                        .IgnoreUnmatchedProperties()
                        .Build();
                    
                    config = deserializer.Deserialize<FleetMateConfig>(yaml) ?? config;
                    config.FoldFlatElevationKeys();
                    Log.Debug("Loaded config from {Path}", location);
                    break;
                }
                catch (Exception ex)
                {
                    Log.Warning(ex, "Failed to load config from {Path}", location);
                }
            }
        }
        
        // Load .env file for secrets
        if (File.Exists(EnvFile))
        {
            LoadEnvFile(EnvFile, config);
        }
        
        // Also check for .env in current directory or repo root. Whoever controls that folder
        // must not decide which tenant or client a token comes from, or which host receives the
        // operator's bearer token, so those keys are ignored there.
        var localEnv = Path.Combine(Directory.GetCurrentDirectory(), ".env");
        if (File.Exists(localEnv))
        {
            LoadEnvFile(localEnv, config, fromWorkingDirectory: true);
        }
        
        // Load from Windows Registry (CSP OMA-URI style credentials store)
        // This is the preferred method for developer workstations
        LoadFromRegistry(config);
        
        // Environment variables override everything (for CI/CD and temporary overrides)
        var envUrl = Environment.GetEnvironmentVariable("REPORTMATE_URL");
        if (!string.IsNullOrEmpty(envUrl))
            config.ReportMateUrl = envUrl;
        
#pragma warning disable CS0618 // legacy secrets still load so unmigrated configs keep working
        var envPassphrase = Environment.GetEnvironmentVariable("REPORTMATE_PASSPHRASE");
        if (!string.IsNullOrEmpty(envPassphrase))
            config.ReportMatePassphrase = envPassphrase;

        // Snipe-IT environment variables
        var snipeUrl = Environment.GetEnvironmentVariable("SNIPE_URL");
        if (!string.IsNullOrEmpty(snipeUrl))
            config.SnipeUrl = snipeUrl;

        var snipeApiKey = Environment.GetEnvironmentVariable("SNIPE_API_KEY");
        if (!string.IsNullOrEmpty(snipeApiKey))
            config.SnipeApiKey = snipeApiKey;
#pragma warning restore CS0618

        // Entra SSO audiences
        var rmAudience = Environment.GetEnvironmentVariable("REPORTMATE_OIDC_AUDIENCE");
        if (!string.IsNullOrEmpty(rmAudience))
            config.ReportMateOidcAudience = rmAudience;

        var snipeAudience = Environment.GetEnvironmentVariable("SNIPE_OIDC_AUDIENCE");
        if (!string.IsNullOrEmpty(snipeAudience))
            config.SnipeOidcAudience = snipeAudience;

        var inventoryBackend = Environment.GetEnvironmentVariable("FLEETMATE_INVENTORY_BACKEND");
        if (!string.IsNullOrWhiteSpace(inventoryBackend))
            config.InventoryBackend = inventoryBackend;

        var cellarumUrl = Environment.GetEnvironmentVariable("LEDGINE_API_URL") ?? Environment.GetEnvironmentVariable("CELLARUM_API_URL");
        if (!string.IsNullOrWhiteSpace(cellarumUrl))
            config.CellarumUrl = cellarumUrl;

        var ledgineWebUrl = Environment.GetEnvironmentVariable("LEDGINE_WEB_URL");
        if (!string.IsNullOrWhiteSpace(ledgineWebUrl))
            config.LedgineWebUrl = ledgineWebUrl;

        var cellarumApiKey = Environment.GetEnvironmentVariable("LEDGINE_API_KEY") ?? Environment.GetEnvironmentVariable("CELLARUM_API_KEY");
        if (!string.IsNullOrWhiteSpace(cellarumApiKey))
            config.CellarumApiKey = cellarumApiKey;

        var teamsApiUrl = Environment.GetEnvironmentVariable("FLEETMATE_TEAMS_API_URL");
        if (!string.IsNullOrWhiteSpace(teamsApiUrl))
            config.TeamsApiUrl = teamsApiUrl;

        var teamsApiScope = Environment.GetEnvironmentVariable("FLEETMATE_TEAMS_API_SCOPE");
        if (!string.IsNullOrWhiteSpace(teamsApiScope))
            config.TeamsApiScope = teamsApiScope;

        var teamsApiPurpose = Environment.GetEnvironmentVariable("FLEETMATE_TEAMS_API_PURPOSE");
        if (!string.IsNullOrWhiteSpace(teamsApiPurpose))
            config.TeamsApiPurpose = teamsApiPurpose;

        var teamsDefaultTeam = Environment.GetEnvironmentVariable("FLEETMATE_TEAMS_DEFAULT_TEAM");
        if (teamsDefaultTeam != null) config.TeamsDefaultTeam = teamsDefaultTeam;
        var teamsDefaultChannels = Environment.GetEnvironmentVariable("FLEETMATE_TEAMS_DEFAULT_CHANNELS");
        if (teamsDefaultChannels != null) config.TeamsDefaultChannels = teamsDefaultChannels;

        var teamsLinkHosts = Environment.GetEnvironmentVariable("FLEETMATE_TEAMS_LINK_HOSTS");
        if (!string.IsNullOrWhiteSpace(teamsLinkHosts))
            config.TeamsLinkHosts = teamsLinkHosts;

        var devOpsBaseUrlEnv = Environment.GetEnvironmentVariable("AZDEVOPS_URL");
        if (!string.IsNullOrWhiteSpace(devOpsBaseUrlEnv))
        {
            config.AzureDevOps ??= new AzureDevOpsConfig();
            config.AzureDevOps.HostUrl = devOpsBaseUrlEnv;
        }

        var entraClientId = Environment.GetEnvironmentVariable("ENTRA_CLIENT_ID");
        if (!string.IsNullOrEmpty(entraClientId))
            config.EntraClientId = entraClientId;

        // Elevation sessions: FLEETMATE_ELEVATION_IMAGE and the rest.
        config.Elevation ??= new ElevationConfig();
        config.Elevation.ApplyEnvironment(Environment.GetEnvironmentVariable);

        // An edition that keeps only some modules runs those alone, whatever
        // the files, registry, policy or environment configure for the rest.
        if (AppEdition.Current.Modules is { } keep) config.KeepModules(keep);

        ApplySsoDefaults(config);

        // Try to find repo root
        config.RepoRoot = FindRepoRoot();

        return config;
    }

    /// <summary>
    /// Loads non-secret endpoints and public application identifiers for a
    /// desktop operator session, while explicitly discarding every legacy
    /// credential that may have come from yaml, .env, environment variables,
    /// or the registry. Desktop authentication is always brokered SSO.
    /// </summary>
    public static FleetMateConfig LoadDesktop()
    {
        var config = Load();
#pragma warning disable CS0618
        config.SnipeApiKey = null;
        config.ReportMatePassphrase = null;
#pragma warning restore CS0618
        config.CellarumApiKey = null;
        if (config.Tasks?.Providers?.GitHub is { } github)
            github.Token = null;
        if (config.Tasks?.Providers?.Gitea is { } gitea)
            gitea.Token = null;
        return config;
    }
    
    /// <summary>
    /// Clears the settings of every module not in <paramref name="keep"/>, so
    /// an edition never loads, signs in to or lists them: Graph, Intune and
    /// Entra, Snipe-IT, Azure DevOps, GitHub and Gitea, ReportMate, Manage and
    /// SSH, elevation sessions, the Teams index, and the Handbook and skills
    /// repositories. TeamDynamix and the settings every edition shares
    /// (logging, cache, the broker client) always stay.
    /// </summary>
    public void KeepModules(IReadOnlyCollection<string> keep)
    {
        bool Keeps(params string[] modules) => modules.Any(keep.Contains);

        if (!Keeps("Devices", "Identity", AppModules.Enrollment)) Graph = null;
        if (!Keeps("Devices", "Identity", AppModules.Enrollment, "Manage")) Elevation = null;
        if (!Keeps("Inventory"))
        {
            SnipeUrl = null;
            SnipeOidcAudience = null;
            InventoryBackend = null;
            CellarumUrl = null;
            LedgineWebUrl = null;
            CellarumOidcAudience = null;
            CellarumApiKey = null;
#pragma warning disable CS0618 // the retired secrets go too
            SnipeApiKey = null;
#pragma warning restore CS0618
        }
        if (!Keeps("Reporting"))
        {
            ReportMateUrl = null;
            ReportMateOidcAudience = null;
#pragma warning disable CS0618
            ReportMatePassphrase = null;
#pragma warning restore CS0618
        }
        if (!Keeps("Teams"))
        {
            TeamsApiUrl = null;
            TeamsApiScope = null;
            TeamsApiPurpose = null;
            TeamsLinkHosts = null;
            TeamsDefaultTeam = null;
            TeamsDefaultChannels = null;
        }
        if (!Keeps("Projects", "Development")) AzureDevOps = null;
        if (!Keeps("Development"))
        {
            Tasks = null;
            HandbookRepoUrl = null;
            HandbookSiteUrl = null;
            AgentsHubRepoUrl = null;
        }
        if (!Keeps("Manage"))
        {
            Manage = new ManageConfig();
            SecureShell = null;
        }
    }

    /// <summary>
    /// Flag a stored credential that FleetMate no longer honours.
    ///
    /// Silence would be worse than a warning here: a secret nobody reads is
    /// still a secret sitting in the registry of every admin workstation, and
    /// whoever provisioned it needs to know to go revoke it.
    /// </summary>
    private static void WarnOnRetiredSecret(RegistryKey key, string valueName)
    {
        if (key.GetValue(valueName) is string value && !string.IsNullOrEmpty(value))
        {
            Log.Warning("[auth] Ignoring HKCU\\{Path}\\{Value} — FleetMate authenticates with SSO " +
                        "(or managed identity for elevation) and never uses this. " +
                        "Delete the value, and revoke the credential if it is still live.",
                        RegistryPath, valueName);
        }
    }

    /// <summary>
    /// Fill in the defaults that hold for any estate, and hand the tenant to
    /// the token broker.
    ///
    /// The tenant, the API audiences, the ReportMate address and the elevation
    /// resources belong to whoever deploys FleetMate, so none of them is built
    /// in: they come from the operator's config or registry key, or from
    /// managed settings under <see cref="PolicyRegistryPath"/>. Setting an
    /// audience is what turns on SSO for that API; a legacy secret is only
    /// consulted when no audience is set.
    /// </summary>
    private static void ApplySsoDefaults(FleetMateConfig config)
    {
        config.Graph ??= new GraphConfig();

        config.Tdx ??= new TdxConfig();
        if (config.Tdx.AppId <= 0)
            config.Tdx.AppId = 116;
        config.Tdx.TicketingAppId ??= 115;
        config.Tdx.AssetsAppId ??= 116;

        config.Elevation ??= new ElevationConfig();

        EntraTokenSource.Configure(config.Graph?.TenantId, config.EntraClientId);
    }

    /// <summary>
    /// Load credentials from Windows Registry (HKCU\SOFTWARE\FleetMate)
    /// This is the CSP OMA-URI style approach for persistent credential storage
    /// </summary>
    private static void LoadFromRegistry(FleetMateConfig config)
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RegistryPath);
            if (key == null)
            {
                Log.Debug("Registry key not found: HKCU\\{Path}", RegistryPath);
            }
            else
            {
                // Retired credentials: warn rather than silently ignore, so anyone
                // still provisioning them finds out they are dead weight (and a
                // live secret to revoke).
                foreach (var retired in new[] { "GraphClientSecret", "TdxUsername", "TdxPassword", "TdxBeid", "TdxWebServicesKey" })
                    WarnOnRetiredSecret(key, retired);
                ApplyRegistryValues(name => key.GetValue(name), config, fromPolicy: false);
                Log.Debug("Loaded credentials from registry: HKCU\\{Path}", RegistryPath);
            }
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "Failed to load credentials from registry");
        }

        // Managed settings go on top of the operator's own, so Intune can set
        // them uniformly: machine policy, then user policy.
        LoadPolicy(Registry.LocalMachine, "HKLM", config);
        LoadPolicy(Registry.CurrentUser, "HKCU", config);
    }

    /// <summary>Where Intune (or Group Policy) writes managed FleetMate settings.</summary>
    public static string PolicyRegistryPath => AppEdition.Current.PolicyRegistryPath;

    private static void LoadPolicy(RegistryKey hive, string hiveName, FleetMateConfig config)
    {
        try
        {
            using var key = hive.OpenSubKey(PolicyRegistryPath);
            if (key == null) return;
            // Policy values may be REG_DWORD as easily as REG_SZ; read both as text.
            // A REG_MULTI_SZ list (RepoDefaults) stays a list.
            ApplyRegistryValues(name => key.GetValue(name) is string[] list ? list : key.GetValue(name)?.ToString(),
                config, fromPolicy: true);
            Log.Debug("Applied managed settings from {Hive}\\{Path}", hiveName, PolicyRegistryPath);
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "Failed to read managed settings from {Hive}\\{Path}", hiveName, PolicyRegistryPath);
        }
    }

    /// <summary>
    /// Apply FleetMate's registry value names to <paramref name="config"/>.
    /// The same names serve the operator's own key and the policy keys. A
    /// policy source never supplies a secret: managed settings are readable by
    /// every user on the machine, so a credential there would be a leak, and
    /// the secret-bearing names are skipped outright.
    /// </summary>
    internal static void ApplyRegistryValues(Func<string, object?> read, FleetMateConfig config, bool fromPolicy)
    {
        var key = new RegistryValueReader(read, fromPolicy);
        if (key.GetValue("TicketInboxLegacyServiceKey") is string legacyServiceKey)
            config.TicketInboxLegacyServiceKey = legacyServiceKey;
        config.TicketsBadgesEnabled = key.GetValue("TicketsBadgesEnabled")?.ToString()?.ToLowerInvariant() switch
        {
            "true" or "1" => true,
            "false" or "0" => false,
            _ => config.TicketsBadgesEnabled
        };
        {
            // ReportMate
            var reportMateUrl = key.GetValue("ReportMateUrl") as string;
            if (!string.IsNullOrEmpty(reportMateUrl))
                config.ReportMateUrl = reportMateUrl;

#pragma warning disable CS0618 // legacy secrets still load so unmigrated machines keep working
            var reportMatePassphrase = key.GetValue("ReportMatePassphrase") as string;
            if (!string.IsNullOrEmpty(reportMatePassphrase))
                config.ReportMatePassphrase = reportMatePassphrase;
#pragma warning restore CS0618

            // Snipe-IT
            var snipeUrl = key.GetValue("SnipeUrl") as string;
            if (!string.IsNullOrEmpty(snipeUrl))
                config.SnipeUrl = snipeUrl;

            // Handbook: addresses, not secrets, so policy may set them.
            var handbookRepoUrl = key.GetValue("HandbookRepoUrl") as string;
            if (!string.IsNullOrEmpty(handbookRepoUrl))
                config.HandbookRepoUrl = handbookRepoUrl;

            var handbookSiteUrl = key.GetValue("HandbookSiteUrl") as string;
            if (!string.IsNullOrEmpty(handbookSiteUrl))
                config.HandbookSiteUrl = handbookSiteUrl;

            var agentsHubRepoUrl = key.GetValue("AgentsHubRepoUrl") as string;
            if (!string.IsNullOrEmpty(agentsHubRepoUrl))
                config.AgentsHubRepoUrl = agentsHubRepoUrl;

#pragma warning disable CS0618
            var snipeApiKey = key.GetValue("SnipeApiKey") as string;
            if (!string.IsNullOrEmpty(snipeApiKey))
                config.SnipeApiKey = snipeApiKey;
#pragma warning restore CS0618

            // Entra SSO audiences — the secretless path
            var reportMateAudience = key.GetValue("ReportMateOidcAudience") as string;
            if (!string.IsNullOrEmpty(reportMateAudience))
                config.ReportMateOidcAudience = reportMateAudience;

            var snipeAudience = key.GetValue("SnipeOidcAudience") as string;
            if (!string.IsNullOrEmpty(snipeAudience))
                config.SnipeOidcAudience = snipeAudience;

            // Inventory backend: a choice, an address and an audience, so policy may set them.
            var inventoryBackend = key.GetValue("InventoryBackend") as string;
            if (!string.IsNullOrEmpty(inventoryBackend))
                config.InventoryBackend = inventoryBackend;

            var cellarumUrl = (key.GetValue("LedgineUrl") ?? key.GetValue("CellarumUrl")) as string;
            if (!string.IsNullOrEmpty(cellarumUrl))
                config.CellarumUrl = cellarumUrl;

            var ledgineWebUrl = key.GetValue("LedgineWebUrl") as string;
            if (!string.IsNullOrEmpty(ledgineWebUrl))
                config.LedgineWebUrl = ledgineWebUrl;

            var cellarumAudience = (key.GetValue("LedgineOidcAudience") ?? key.GetValue("CellarumOidcAudience")) as string;
            if (!string.IsNullOrEmpty(cellarumAudience))
                config.CellarumOidcAudience = cellarumAudience;

            var cellarumApiKey = (key.GetValue("LedgineApiKey") ?? key.GetValue("CellarumApiKey")) as string;
            if (!string.IsNullOrEmpty(cellarumApiKey))
                config.CellarumApiKey = cellarumApiKey;

            // Teams search: an address and a scope, not secrets, so policy may set them.
            var teamsApiUrl = key.GetValue("TeamsApiUrl") as string;
            if (!string.IsNullOrEmpty(teamsApiUrl))
                config.TeamsApiUrl = teamsApiUrl;

            var teamsApiScope = key.GetValue("TeamsApiScope") as string;
            if (!string.IsNullOrEmpty(teamsApiScope))
                config.TeamsApiScope = teamsApiScope;

            var teamsApiPurpose = key.GetValue("TeamsApiPurpose") as string;
            if (!string.IsNullOrEmpty(teamsApiPurpose))
                config.TeamsApiPurpose = teamsApiPurpose;

            if (key.GetValue("TeamsDefaultTeam") is string teamsDefaultTeam)
                config.TeamsDefaultTeam = teamsDefaultTeam;
            if (key.GetValue("TeamsDefaultChannels") is string teamsDefaultChannels)
                config.TeamsDefaultChannels = teamsDefaultChannels;

            var teamsLinkHosts = key.GetValue("TeamsLinkHosts") as string;
            if (!string.IsNullOrEmpty(teamsLinkHosts))
                config.TeamsLinkHosts = teamsLinkHosts;

            var entraClientId = key.GetValue("EntraClientId") as string;
            if (!string.IsNullOrEmpty(entraClientId))
                config.EntraClientId = entraClientId;

            // Graph/Entra ID. Tenant and client ID only — Graph authenticates
            // through the broker or through a managed-identity elevation session,
            // so there is no secret to read here.
            config.Graph ??= new GraphConfig();
            var graphTenantId = key.GetValue("GraphTenantId") as string;
            if (!string.IsNullOrEmpty(graphTenantId))
                config.Graph.TenantId = graphTenantId;

            var graphClientId = key.GetValue("GraphClientId") as string;
            if (!string.IsNullOrEmpty(graphClientId))
                config.Graph.ClientId = graphClientId;



            // TeamDynamix credentials
            config.Tdx ??= new TdxConfig();
            var tdxBaseUrl = key.GetValue("TdxBaseUrl") as string;
            if (!string.IsNullOrEmpty(tdxBaseUrl))
                config.Tdx.BaseUrl = tdxBaseUrl;
            
            var tdxAppId = key.GetValue("TdxAppId") as string;
            if (!string.IsNullOrEmpty(tdxAppId) && int.TryParse(tdxAppId, out var appId))
                config.Tdx.AppId = appId;

            var tdxTicketingAppId = key.GetValue("TdxTicketingAppId") as string;
            if (!string.IsNullOrEmpty(tdxTicketingAppId) && int.TryParse(tdxTicketingAppId, out var ticketingAppId))
                config.Tdx.TicketingAppId = ticketingAppId;

            var tdxAssetsAppId = key.GetValue("TdxAssetsAppId") as string;
            if (!string.IsNullOrEmpty(tdxAssetsAppId) && int.TryParse(tdxAssetsAppId, out var assetsAppId))
                config.Tdx.AssetsAppId = assetsAppId;
            
            // Azure DevOps credentials
            config.AzureDevOps ??= new AzureDevOpsConfig();
            var devOpsBaseUrl = key.GetValue("DevOpsBaseUrl") as string;
            if (!string.IsNullOrWhiteSpace(devOpsBaseUrl))
                config.AzureDevOps.HostUrl = devOpsBaseUrl;
            var devOpsOrganization = key.GetValue("DevOpsOrganization") as string;
            if (!string.IsNullOrEmpty(devOpsOrganization))
                config.AzureDevOps.Organization = devOpsOrganization;
            
            var devOpsProject = key.GetValue("DevOpsProject") as string;
            if (!string.IsNullOrEmpty(devOpsProject))
                config.AzureDevOps.Project = devOpsProject;

            var devOpsClientId = key.GetValue("DevOpsClientId") as string;
            if (!string.IsNullOrEmpty(devOpsClientId))
                config.AzureDevOps.ClientId = devOpsClientId;

            var devOpsTenantId = key.GetValue("DevOpsTenantId") as string;
            if (!string.IsNullOrEmpty(devOpsTenantId))
                config.AzureDevOps.TenantId = devOpsTenantId;

            // aze secretless elevation infrastructure (org-specific). Without these
            // keys, elevation is unconfigured and every Graph call fails as a masked
            // BadGateway — so managed boxes provisioned via the registry get them here,
            // the same way the Mac gets them from ~/.fleetmate/config.yaml.
            // ElevationImage is the name the macOS client and its docs use;
            // ElevationAcrImage is the older one and still read.
            var elevationResourceGroup = key.GetValue("ElevationResourceGroup") as string;
            var elevationIdentityResourceGroup = key.GetValue("ElevationIdentityResourceGroup") as string;
            var elevationImage = key.GetValue("ElevationImage") as string;
            if (string.IsNullOrWhiteSpace(elevationImage)) elevationImage = key.GetValue("ElevationAcrImage") as string;
            var elevationTranscriptAccount = key.GetValue("ElevationTranscriptAccount") as string;
            var elevationIdentityPrefix = key.GetValue("ElevationIdentityPrefix") as string;
            if (!string.IsNullOrEmpty(elevationResourceGroup) || !string.IsNullOrEmpty(elevationImage) ||
                !string.IsNullOrEmpty(elevationIdentityResourceGroup) ||
                !string.IsNullOrEmpty(elevationTranscriptAccount) || !string.IsNullOrEmpty(elevationIdentityPrefix))
            {
                config.Elevation ??= new ElevationConfig();
                config.Elevation.Apply(elevationImage, elevationResourceGroup, elevationIdentityResourceGroup,
                    elevationTranscriptAccount, elevationIdentityPrefix);
                if (key.GetValue("ElevationDefaultTtlHours") is string ttlRaw && int.TryParse(ttlRaw, out var ttl))
                    config.Elevation.DefaultTtlHours = ttl;
                if (key.GetValue("ElevationPrewarmOnLaunch") is string prewarmRaw && bool.TryParse(prewarmRaw, out var prewarm))
                    config.Elevation.PrewarmOnLaunch = prewarm;
            }

            // Manage tab settings. The SSH key path and user also feed the
            // shared SecureShell configuration so the CLI connects the same way.
            config.Manage ??= new ManageConfig();
            // Agent terminal. RepoDefaults is the managed seed list, so only
            // policy sets it; the operator's own list is Repos.
            // AgentCommand and AgentAutoStart are defaults the operator can
            // change: policy and the operator's key are kept apart, and the
            // operator's value wins (see TerminalSettings). An empty
            // AgentCommand is a choice of the shell.
            if (key.GetValue("AgentCommand") is string agentCommand)
            {
                if (fromPolicy) config.Terminal.PolicyAgentCommand = agentCommand.Trim();
                else config.Terminal.UserAgentCommand = agentCommand.Trim();
            }
            if (TerminalSettings.ParseBool(key.GetValue("AgentAutoStart")) is { } agentAutoStart)
            {
                if (fromPolicy) config.Terminal.PolicyAgentAutoStart = agentAutoStart;
                else config.Terminal.UserAgentAutoStart = agentAutoStart;
            }
            if (TerminalSettings.ParseBool(key.GetValue("AgentKeepClisCurrent")) is { } keepClisCurrent)
            {
                if (fromPolicy) config.Terminal.PolicyKeepClisCurrent = keepClisCurrent;
                else config.Terminal.UserKeepClisCurrent = keepClisCurrent;
            }
            if (!fromPolicy && key.GetValue("Repos") is { } repos)
                config.Terminal.Repos = TerminalSettings.ParseList(repos);
            if (fromPolicy && key.GetValue("RepoDefaults") is { } repoDefaults)
                config.Terminal.RepoDefaults = TerminalSettings.ParseList(repoDefaults);

            if (key.GetValue("ManageRosterPath") is string rosterPath && !string.IsNullOrWhiteSpace(rosterPath))
                config.Manage.RosterPath = rosterPath;
            if (key.GetValue("ManageRosterRepoProject") is string rosterRepoProject && !string.IsNullOrWhiteSpace(rosterRepoProject))
                config.Manage.RosterRepoProject = rosterRepoProject;
            if (key.GetValue("ManageRosterRepo") is string rosterRepo && !string.IsNullOrWhiteSpace(rosterRepo))
                config.Manage.RosterRepo = rosterRepo;
            if (key.GetValue("ManageRosterRepoPath") is string rosterRepoPath && !string.IsNullOrWhiteSpace(rosterRepoPath))
                config.Manage.RosterRepoPath = rosterRepoPath;
            if (key.GetValue("ManageCommandsPath") is string commandsPath && !string.IsNullOrWhiteSpace(commandsPath))
                config.Manage.CommandsPath = commandsPath;
            if (key.GetValue("ManageTerminalProfile") is string terminalProfile && !string.IsNullOrWhiteSpace(terminalProfile))
                config.Manage.TerminalProfile = terminalProfile;
            if (key.GetValue("ManageRdpUser") is string rdpUser && !string.IsNullOrWhiteSpace(rdpUser))
                config.Manage.RdpUser = rdpUser;
            if (key.GetValue("ManageIncludeRetired") is string includeRetired)
                config.Manage.IncludeRetired = includeRetired is "1" || includeRetired.Equals("true", StringComparison.OrdinalIgnoreCase);
            if (key.GetValue("ManageIncludeProvisioning") is string includeProvisioning)
                config.Manage.IncludeProvisioning = includeProvisioning is "1" || includeProvisioning.Equals("true", StringComparison.OrdinalIgnoreCase);

            var sshKeyPath = key.GetValue("SecureShellKeyPath") as string;
            var sshUser = key.GetValue("SecureShellUser") as string;
            if (!string.IsNullOrWhiteSpace(sshKeyPath) || !string.IsNullOrWhiteSpace(sshUser))
            {
                config.SecureShell ??= new SecureShellConfig();
                if (!string.IsNullOrWhiteSpace(sshKeyPath))
                {
                    config.Manage.SshKeyPath = sshKeyPath;
                    config.SecureShell.PrivateKeyPath = sshKeyPath;
                }
                if (!string.IsNullOrWhiteSpace(sshUser))
                {
                    config.Manage.SshUser = sshUser;
                    config.SecureShell.DefaultUsername = sshUser;
                }
            }

        }
    }

    /// <summary>
    /// Reads registry values for <see cref="ApplyRegistryValues"/>, returning
    /// nothing for a secret-bearing name when the source is policy.
    /// </summary>
    private sealed class RegistryValueReader
    {
        private static readonly HashSet<string> SecretNames = new(StringComparer.OrdinalIgnoreCase)
        {
            "ReportMatePassphrase", "SnipeApiKey", "LedgineApiKey", "CellarumApiKey", "GraphClientSecret",
            "TdxUsername", "TdxPassword", "TdxBeid", "TdxWebServicesKey",
        };

        private readonly Func<string, object?> _read;
        private readonly bool _fromPolicy;

        public RegistryValueReader(Func<string, object?> read, bool fromPolicy)
        {
            _read = read;
            _fromPolicy = fromPolicy;
        }

        public object? GetValue(string name)
        {
            if (_fromPolicy && SecretNames.Contains(name))
            {
                if (_read(name) is not null)
                    Log.Warning("[auth] Ignoring managed setting {Name}: secrets are never read from policy", name);
                return null;
            }
            return _read(name);
        }
    }

    /// <summary>
    /// Save credentials to Windows Registry
    /// Called by 'fleetmate configure' command
    /// </summary>
    /// <summary>
    /// Persists desktop endpoints and public application identifiers. Credential
    /// names are deliberately not accepted; the desktop always authenticates via
    /// the Windows broker/browser session.
    /// </summary>
    public static void SaveDesktopSettings(IReadOnlyDictionary<string, string?> values)
    {
        var allowed = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "GraphTenantId", "GraphClientId", "SnipeUrl", "SnipeOidcAudience",
            "InventoryBackend", "CellarumUrl", "CellarumOidcAudience", "LedgineUrl", "LedgineWebUrl", "LedgineOidcAudience",
            "TdxBaseUrl", "TdxTicketingAppId", "DevOpsBaseUrl", "DevOpsOrganization", "DevOpsProject",
            "ReportMateUrl", "HandbookRepoUrl", "HandbookSiteUrl", "AgentsHubRepoUrl",
            "TeamsApiUrl", "TeamsApiScope", "TeamsApiPurpose", "TeamsLinkHosts", "TeamsDefaultTeam", "TeamsDefaultChannels",
            "ManageRosterPath", "ManageRosterRepoProject", "ManageRosterRepo", "ManageRosterRepoPath",
            "ManageCommandsPath", "ManageTerminalProfile", "ManageRdpUser",
            "ManageIncludeRetired", "ManageIncludeProvisioning", "SecureShellKeyPath", "SecureShellUser"
        };

        using var key = Registry.CurrentUser.CreateSubKey(RegistryPath)
            ?? throw new InvalidOperationException($"Could not create HKCU\\{RegistryPath}");
        foreach (var (name, value) in values)
        {
            if (!allowed.Contains(name))
                throw new ArgumentException($"'{name}' is not a desktop setting.", nameof(values));
            if (string.IsNullOrWhiteSpace(value)) key.DeleteValue(name, false);
            else key.SetValue(name, value.Trim());
        }

        foreach (var retired in new[]
        {
            "GraphClientSecret", "SnipeApiKey", "ReportMatePassphrase",
            "TdxUsername", "TdxPassword", "TdxBeid", "TdxWebServicesKey"
        })
            key.DeleteValue(retired, false);
    }

    public static void SaveToRegistry(string? reportMateUrl, string? reportMatePassphrase,
        string? snipeUrl = null, string? snipeApiKey = null)
    {
        try
        {
            using var key = Registry.CurrentUser.CreateSubKey(RegistryPath);
            if (key == null)
            {
                Log.Error("Failed to create registry key: HKCU\\{Path}", RegistryPath);
                return;
            }
            
            if (!string.IsNullOrEmpty(reportMateUrl))
                key.SetValue("ReportMateUrl", reportMateUrl);
            
            if (!string.IsNullOrEmpty(reportMatePassphrase))
                key.SetValue("ReportMatePassphrase", reportMatePassphrase);
            
            if (!string.IsNullOrEmpty(snipeUrl))
                key.SetValue("SnipeUrl", snipeUrl);
            
            if (!string.IsNullOrEmpty(snipeApiKey))
                key.SetValue("SnipeApiKey", snipeApiKey);
            
            Log.Information("Saved credentials to registry: HKCU\\{Path}", RegistryPath);
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Failed to save credentials to registry");
            throw;
        }
    }
    
    /// <summary>
    /// Check if registry credentials are configured
    /// </summary>
    public static bool HasRegistryCredentials()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RegistryPath);
            if (key == null) return false;
            
            var passphrase = key.GetValue("ReportMatePassphrase") as string;
            return !string.IsNullOrEmpty(passphrase);
        }
        catch
        {
            return false;
        }
    }
    
    /// <summary>
    /// Clear all FleetMate credentials from registry
    /// </summary>
    public static void ClearRegistry()
    {
        try
        {
            Registry.CurrentUser.DeleteSubKeyTree(RegistryPath, false);
            Log.Information("Cleared registry credentials: HKCU\\{Path}", RegistryPath);
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "Failed to clear registry credentials");
        }
    }
    
    /// <summary>
    /// The only keys a .env in the working directory may set, compared after normalizing.
    /// Everything that decides which tenant or client a token is minted for, or which host
    /// receives the operator's token (GRAPH_TENANT_ID, GRAPH_CLIENT_ID, REPORTMATE_URL,
    /// SNIPE_URL, TDX_BASE_URL), is left out, so whoever controls that folder cannot set it.
    /// </summary>
    internal static readonly IReadOnlySet<string> WorkingDirectoryKeys = new HashSet<string>(StringComparer.Ordinal)
    {
        "REPORTMATE_PASSPHRASE", "SNIPE_API_KEY", "LEDGINE_API_KEY", "CELLARUM_API_KEY", "GRAPH_CLIENT_SECRET", "GRAPH_USE_AZURE_CLI",
        "TDX_APP_ID", "TDX_USERNAME", "TDX_PASSWORD", "TDX_BEID", "TDX_WEB_SERVICES_KEY",
        "TDX_BEID_SECRET", "TDX_KEY_VAULT_NAME", "SECURE_SHELL_PRIVATE_KEY",
    };

    /// <summary>
    /// A .env key in the one form every check uses: trimmed and upper-cased, or null when it
    /// holds anything but ASCII letters, digits and underscores, so no casing or look-alike
    /// character can reach the switch in a form the allowlist did not see.
    /// </summary>
    internal static string? NormalizeEnvKey(string raw)
    {
        var key = raw.Trim();
        if (key.Length == 0) return null;
        foreach (var c in key)
            if (c > 0x7F || !(char.IsAsciiLetterOrDigit(c) || c == '_')) return null;
        return key.ToUpperInvariant();
    }

    internal static void LoadEnvFile(string path, FleetMateConfig config, bool fromWorkingDirectory = false)
    {
        try
        {
            foreach (var line in File.ReadAllLines(path))
            {
                var trimmed = line.Trim();
                if (string.IsNullOrEmpty(trimmed) || trimmed.StartsWith('#'))
                    continue;
                
                var parts = trimmed.Split('=', 2);
                if (parts.Length != 2)
                    continue;
                
                var key = NormalizeEnvKey(parts[0]);
                var value = parts[1].Trim().Trim('"', '\'');
                if (key is null)
                {
                    Log.Warning("Ignoring a .env key that is not plain ASCII in {Path}", path);
                    continue;
                }
                if (fromWorkingDirectory && !WorkingDirectoryKeys.Contains(key))
                {
                    Log.Warning("Ignoring {Key} from the .env in the working directory", key);
                    continue;
                }

                switch (key)
                {
                    case "REPORTMATE_URL":
                        config.ReportMateUrl = value;
                        break;
                    case "REPORTMATE_PASSPHRASE":
#pragma warning disable CS0618 // Legacy CLI compatibility; LoadDesktop always clears this secret.
                        config.ReportMatePassphrase = value;
#pragma warning restore CS0618
                        break;
                    case "SNIPE_URL":
                        config.SnipeUrl = value;
                        break;
                    case "SNIPE_API_KEY":
#pragma warning disable CS0618 // Legacy CLI compatibility; LoadDesktop always clears this secret.
                        config.SnipeApiKey = value;
#pragma warning restore CS0618
                        break;
                    case "LEDGINE_API_URL":
                    case "CELLARUM_API_URL":
                        config.CellarumUrl = value;
                        break;
                    case "LEDGINE_WEB_URL":
                        config.LedgineWebUrl = value;
                        break;
                    case "LEDGINE_API_KEY":
                    case "CELLARUM_API_KEY":
                        config.CellarumApiKey = value;
                        break;
                    case "GRAPH_TENANT_ID":
                        config.Graph ??= new GraphConfig();
                        config.Graph.TenantId = value;
                        break;
                    case "GRAPH_CLIENT_ID":
                        config.Graph ??= new GraphConfig();
                        config.Graph.ClientId = value;
                        break;
                    case "GRAPH_CLIENT_SECRET":
                        Log.Warning("[auth] Ignoring GRAPH_CLIENT_SECRET — Graph is secretless now " +
                                    "(Entra SSO, or managed identity for elevation).");
                        break;
                    case "GRAPH_USE_AZURE_CLI":
                        // Graph no longer shells out to az; the broker is the only
                        // local token path. Accepted and ignored so existing .env
                        // files don't fail to load.
                        break;
                    case "TDX_BASE_URL":
                        config.Tdx ??= new TdxConfig();
                        config.Tdx.BaseUrl = value;
                        break;
                    case "TDX_APP_ID":
                        config.Tdx ??= new TdxConfig();
                        if (int.TryParse(value, out var appId))
                        {
                            config.Tdx.AppId = appId;
                        }
                        break;
                    // TDX service-account credentials. Accepted and ignored so an
                    // existing .env still loads, but never used — TDX is SSO only.
                    case "TDX_USERNAME":
                    case "TDX_PASSWORD":
                    case "TDX_BEID":
                    case "TDX_WEB_SERVICES_KEY":
                    case "TDX_BEID_SECRET":
                    case "TDX_KEY_VAULT_NAME":
                        Log.Warning("[auth] Ignoring {Key} — TeamDynamix authenticates as the signed-in " +
                                    "operator via SSO. Remove it, and revoke the credential if still live.", key);
                        break;
                    case "SECURE_SHELL_PRIVATE_KEY":
                        config.SecureShell ??= new SecureShellConfig();
                        config.SecureShell.PrivateKeyEnvVar = "SECURE_SHELL_PRIVATE_KEY";
                        Environment.SetEnvironmentVariable("SECURE_SHELL_PRIVATE_KEY", value);
                        break;
                }
            }
            Log.Debug("Loaded secrets from {Path}", path);
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "Failed to load .env from {Path}", path);
        }
    }
    
    private static string? FindRepoRoot()
    {
        var current = Directory.GetCurrentDirectory();
        while (!string.IsNullOrEmpty(current))
        {
            if (Directory.Exists(Path.Combine(current, ".git")))
            {
                return current;
            }
            var parent = Directory.GetParent(current);
            if (parent == null) break;
            current = parent.FullName;
        }
        return null;
    }
    
    /// <summary>
    /// Get absolute path for a config-relative path
    /// </summary>
    public string ResolvePath(string relativePath)
    {
        if (Path.IsPathRooted(relativePath))
            return relativePath;

        if (RepoRoot != null)
            return Path.Combine(RepoRoot, relativePath);

        return Path.Combine(Directory.GetCurrentDirectory(), relativePath);
    }
}

/// <summary>
/// Azure DevOps configuration for work item management
/// </summary>
public class AzureDevOpsConfig
{
    /// <summary>
    /// Azure DevOps organization name (e.g., "contoso")
    /// </summary>
    public string? Organization { get; set; }

    /// <summary>
    /// Azure DevOps project name (e.g., "Devices")
    /// </summary>
    public string? Project { get; set; }

    /// <summary>
    /// Default work item type for created items
    /// </summary>
    public string DefaultWorkItemType { get; set; } = "Bug";

    /// <summary>
    /// Default iteration path (empty = current sprint)
    /// </summary>
    public string? DefaultIterationPath { get; set; }

    /// <summary>
    /// Cache duration for boards/sprints in minutes
    /// </summary>
    public int CacheMinutes { get; set; } = 30;

    /// <summary>
    /// Azure AD client ID for OAuth2 PKCE SSO authentication (optional)
    /// </summary>
    public string? ClientId { get; set; }

    /// <summary>
    /// Azure AD tenant ID for OAuth2 PKCE SSO authentication (optional)
    /// </summary>
    public string? TenantId { get; set; }

    /// <summary>
    /// Azure DevOps host. The public build ships a neutral placeholder; the real
    /// host comes from the DevOpsBaseUrl registry value or AZDEVOPS_URL, never code.
    /// </summary>
    // dev.azure.com is Microsoft's public Azure DevOps endpoint, not an
    // org-specific value — it is the correct generic default.
    public const string DefaultHostUrl = "https://dev.azure.com";
    public string HostUrl { get; set; } = DefaultHostUrl;

    /// <summary>
    /// Base URL for Azure DevOps API: the configured host plus the organization
    /// </summary>
    public string BaseUrl => $"{HostUrl.TrimEnd('/')}/{Organization}";

    /// <summary>
    /// Package-readiness board sync (fleetmate test/qa -> DevOps work items).
    /// </summary>
    public PackageReadinessConfig PackageReadiness { get; set; } = new();
}

/// <summary>
/// Configuration for syncing QA results to an Azure DevOps board as work items.
/// One upserted work item per package; its State reflects the latest QA outcome.
/// Everything is config-driven (no hardcoded board/type/state) so it ports to any
/// process. Sync is a no-op unless AzureDevOps.Organization and .Project are set.
/// </summary>
public class PackageReadinessConfig
{
    /// <summary>Master switch. When false, test/qa never touch the board.</summary>
    public bool Enabled { get; set; } = true;

    /// <summary>Work item type to create/update (e.g. "Issue", "Task", "Bug").</summary>
    public string WorkItemType { get; set; } = "Issue";

    /// <summary>Title prefix; the package name is appended to form the (unique) title.</summary>
    public string TitlePrefix { get; set; } = "[Package Readiness]";

    /// <summary>Tag applied to every readiness item (used to find them again).</summary>
    public string Tag { get; set; } = "PackageReadiness";

    /// <summary>Optional area path for created items (e.g. "Devices\\Windows"). Null = project default.</summary>
    public string? AreaPath { get; set; }

    /// <summary>Optional iteration path for created items (e.g. "Devices\\Fall '26 Term"). Null = default.</summary>
    public string? IterationPath { get; set; }

    /// <summary>Board State for a passing package.</summary>
    public string StatePassed { get; set; } = "Done";

    /// <summary>Board State for a package with warnings.</summary>
    public string StateWarning { get; set; } = "Doing";

    /// <summary>Board State for a failing package.</summary>
    public string StateFailed { get; set; } = "Planned";

    /// <summary>Board State for an untested/unknown package.</summary>
    public string StateUntested { get; set; } = "Planned";
}

/// <summary>
/// Configuration for multi-provider task management
/// </summary>
public class TasksConfig
{
    /// <summary>
    /// Task provider configurations
    /// </summary>
    public TaskProvidersConfig Providers { get; set; } = new();

    /// <summary>
    /// Microsoft Planner sync configuration (one-way push)
    /// </summary>
    public PlannerSyncConfig? Planner { get; set; }

    /// <summary>
    /// Markdown file sync configuration
    /// </summary>
    public MarkdownSyncConfig? Markdown { get; set; }

    /// <summary>
    /// Default provider for task creation when not specified
    /// </summary>
    public string DefaultProvider { get; set; } = "azdevops";

    /// <summary>
    /// Alias for Planner sync configuration
    /// </summary>
    public PlannerSyncConfig? PlannerSync { get => Planner; set => Planner = value; }

    /// <summary>
    /// Alias for Markdown sync configuration
    /// </summary>
    public MarkdownSyncConfig? MarkdownSync { get => Markdown; set => Markdown = value; }
}

/// <summary>
/// Configuration for individual task providers
/// </summary>
public class TaskProvidersConfig
{
    /// <summary>
    /// Azure DevOps task provider configuration
    /// </summary>
    public AzureDevOpsProviderConfig? AzDevOps { get; set; }

    /// <summary>
    /// GitHub task provider configuration
    /// </summary>
    public GitHubProviderConfig? GitHub { get; set; }

    /// <summary>
    /// Gitea task provider configuration
    /// </summary>
    public GiteaProviderConfig? Gitea { get; set; }
}

/// <summary>
/// Azure DevOps provider configuration for tasks
/// </summary>
public class AzureDevOpsProviderConfig
{
    /// <summary>Whether this provider is enabled</summary>
    public bool Enabled { get; set; } = true;

    /// <summary>Override organization (uses AzureDevOps.Organization if not set)</summary>
    public string? Organization { get; set; }

    /// <summary>Override project (uses AzureDevOps.Project if not set)</summary>
    public string? Project { get; set; }

    /// <summary>Default work item type for created tasks</summary>
    public string DefaultWorkItemType { get; set; } = "Bug";

    /// <summary>Area path for created tasks</summary>
    public string? AreaPath { get; set; }

    /// <summary>Iteration path for created tasks (empty = current sprint)</summary>
    public string? IterationPath { get; set; }
}

/// <summary>
/// GitHub provider configuration for tasks
/// </summary>
public class GitHubProviderConfig
{
    /// <summary>Whether this provider is enabled</summary>
    public bool Enabled { get; set; } = false;

    /// <summary>Repository owner (user or organization)</summary>
    public string? Owner { get; set; }

    /// <summary>Repository name</summary>
    public string? Repo { get; set; }

    /// <summary>
    /// Deprecated static personal access token. Prefer `gh auth login` or the
    /// OAuth Device Flow, which sign in the operator individually; this is
    /// consulted last and logs a warning when used.
    /// </summary>
    public string? Token { get; set; }

    /// <summary>Default labels to apply to created issues</summary>
    public List<string> DefaultLabels { get; set; } = new();

    /// <summary>Use GitHub CLI for authentication if token not provided</summary>
    public bool UseGhCli { get; set; } = true;

    /// <summary>GitHub OAuth App client ID for Device Flow authentication.
    /// Register at github.com/settings/applications/new with "Device" grant type enabled.</summary>
    public string? OauthClientId { get; set; }

    /// <summary>Organization name for org-level Projects v2 queries</summary>
    public string? Organization { get; set; }

    /// <summary>Default project number to use</summary>
    public int? ProjectNumber { get; set; }

    /// <summary>Default scope for project queries (organization, user, repository)</summary>
    public string ProjectScope { get; set; } = "organization";
}

/// <summary>
/// Gitea provider configuration for tasks
/// </summary>
public class GiteaProviderConfig
{
    /// <summary>Whether this provider is enabled</summary>
    public bool Enabled { get; set; } = false;

    /// <summary>Gitea server URL (e.g., "https://git.example.com")</summary>
    public string? Url { get; set; }

    /// <summary>Repository owner</summary>
    public string? Owner { get; set; }

    /// <summary>Repository name</summary>
    public string? Repo { get; set; }

    /// <summary>API token</summary>
    public string? Token { get; set; }

    /// <summary>Default labels to apply to created issues</summary>
    public List<string> DefaultLabels { get; set; } = new();
}

/// <summary>
/// Microsoft Planner sync configuration (one-way push)
/// </summary>
public class PlannerSyncConfig
{
    /// <summary>Whether Planner sync is enabled (deprecated — use GitHub Projects v2 instead)</summary>
    [Obsolete("Planner sync is deprecated. Use GitHub Projects v2 via the 'projects' command.")]
    public bool Enabled { get; set; } = false;

    /// <summary>Planner plan ID to sync tasks to</summary>
    public string? PlanId { get; set; }

    /// <summary>Default bucket ID for new tasks (null = first available)</summary>
    public string? DefaultBucketId { get; set; }

    /// <summary>Path to store sync state mapping file</summary>
    public string StatePath { get; set; } = "~/.fleetmate/planner-sync-state.json";
}

/// <summary>
/// Markdown file sync configuration
/// </summary>
public class MarkdownSyncConfig
{
    /// <summary>Whether markdown sync is enabled</summary>
    public bool Enabled { get; set; } = false;

    /// <summary>Path to the planning repo/directory</summary>
    public string? RepoPath { get; set; }

    /// <summary>Subdirectory for board markdown files</summary>
    public string BoardsPath { get; set; } = "boards";

    /// <summary>Subdirectory for individual task markdown files</summary>
    public string TasksPath { get; set; } = "tasks";

    /// <summary>Watch for file changes and auto-sync</summary>
    public bool WatchForChanges { get; set; } = true;

    /// <summary>Path to the markdown file (single file mode)</summary>
    public string? FilePath { get; set; }
}

/// <summary>
/// aze secretless elevation infrastructure. All values are environment/org-specific
/// and come from app settings — there are no hardcoded defaults. Elevation fails
/// fast, naming what is missing, when these are unset. Each can be set as:
/// <list type="bullet">
/// <item>config.yaml, flat (<c>elevation_image</c>, <c>elevation_resource_group</c>,
/// <c>elevation_identity_resource_group</c>, <c>elevation_transcript_account</c>,
/// <c>elevation_identity_prefix</c>) or nested under <c>elevation:</c>
/// (<c>acrImage</c>, <c>resourceGroup</c>, …);</item>
/// <item>the registry or managed settings (<c>ElevationImage</c> or <c>ElevationAcrImage</c>,
/// <c>ElevationResourceGroup</c>, <c>ElevationIdentityResourceGroup</c>,
/// <c>ElevationTranscriptAccount</c>, <c>ElevationIdentityPrefix</c>);</item>
/// <item>the environment (<c>FLEETMATE_ELEVATION_IMAGE</c>, <c>FLEETMATE_ELEVATION_RESOURCE_GROUP</c>,
/// <c>FLEETMATE_ELEVATION_IDENTITY_RESOURCE_GROUP</c>, <c>FLEETMATE_ELEVATION_TRANSCRIPT_ACCOUNT</c>,
/// <c>FLEETMATE_ELEVATION_IDENTITY_PREFIX</c>).</item>
/// </list>
/// </summary>
public class ElevationConfig
{
    /// <summary>Resource group holding the elevation session containers (and the identities, unless <see cref="IdentityResourceGroup"/> is set).</summary>
    public string? ResourceGroup { get; set; }

    /// <summary>Resource group holding the per-domain managed identities, when it differs from <see cref="ResourceGroup"/>.</summary>
    public string? IdentityResourceGroup { get; set; }

    /// <summary>Fully qualified container image for the elevation session, e.g. <c>&lt;registry&gt;/elevation-session:latest</c>.</summary>
    public string? AcrImage { get; set; }

    /// <summary>Storage account for elevation transcripts, passed into the container when set.</summary>
    public string? TranscriptAccount { get; set; }

    /// <summary>Managed-identity name prefix; the per-domain identity is {Prefix}{Domain} (e.g. prefix "Ops-" → "Ops-Devices").</summary>
    public string? IdentityPrefix { get; set; }

    /// <summary>Default elevation session TTL in hours.</summary>
    public int DefaultTtlHours { get; set; } = 8;

    /// <summary>
    /// Start the desktop app's elevation sessions in the background at launch,
    /// so the first elevated action of the day does not wait on a container
    /// boot. A running session is left alone; only a missing or expired one is
    /// created.
    /// </summary>
    public bool PrewarmOnLaunch { get; set; } = true;

    /// <summary>The resource group the identities are looked up in.</summary>
    public string? EffectiveIdentityResourceGroup =>
        string.IsNullOrWhiteSpace(IdentityResourceGroup) ? ResourceGroup : IdentityResourceGroup;

    /// <summary>True only when every required field is set — elevation refuses to run otherwise.</summary>
    public bool IsConfigured => Missing.Count == 0;

    /// <summary>The required settings that are not set, by their config.yaml names.</summary>
    public IReadOnlyList<string> Missing
    {
        get
        {
            var missing = new List<string>();
            if (string.IsNullOrWhiteSpace(AcrImage)) missing.Add("elevation_image");
            if (string.IsNullOrWhiteSpace(ResourceGroup)) missing.Add("elevation_resource_group");
            if (string.IsNullOrWhiteSpace(IdentityPrefix)) missing.Add("elevation_identity_prefix");
            return missing;
        }
    }

    /// <summary>Why elevation cannot run, naming every place the missing settings can come from.</summary>
    public string NotConfiguredMessage
    {
        get
        {
            var missing = Missing;
            if (missing.Count == 0) return "";
            var what = missing.Count == 1 && missing[0] == "elevation_image"
                ? "no elevation session image is configured"
                : $"{string.Join(", ", missing)} {(missing.Count == 1 ? "is" : "are")} not set";
            var env = string.Join(", ", missing.Select(m => "FLEETMATE_" + m.ToUpperInvariant()));
            var reg = string.Join(", ", missing.Select(RegistryName));
            return $"Elevation is not set up: {what}. Set {string.Join(", ", missing)} in config.yaml, "
                 + $"{reg} in the registry or managed settings, or {env}.";
        }
    }

    private static string RegistryName(string setting) => setting switch
    {
        "elevation_image" => "ElevationImage",
        "elevation_resource_group" => "ElevationResourceGroup",
        "elevation_identity_prefix" => "ElevationIdentityPrefix",
        _ => setting,
    };

    /// <summary>
    /// Overlay any non-blank values, trimmed. Used by every source, so each
    /// one only replaces what it actually sets.
    /// </summary>
    public void Apply(string? image = null, string? resourceGroup = null, string? identityResourceGroup = null,
        string? transcriptAccount = null, string? identityPrefix = null)
    {
        static string? Clean(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();
        AcrImage = Clean(image) ?? AcrImage;
        ResourceGroup = Clean(resourceGroup) ?? ResourceGroup;
        IdentityResourceGroup = Clean(identityResourceGroup) ?? IdentityResourceGroup;
        TranscriptAccount = Clean(transcriptAccount) ?? TranscriptAccount;
        IdentityPrefix = Clean(identityPrefix) ?? IdentityPrefix;
    }

    /// <summary>The <c>FLEETMATE_ELEVATION_*</c> variables, read through <paramref name="env"/>.</summary>
    public void ApplyEnvironment(Func<string, string?> env) => Apply(
        env("FLEETMATE_ELEVATION_IMAGE"),
        env("FLEETMATE_ELEVATION_RESOURCE_GROUP"),
        env("FLEETMATE_ELEVATION_IDENTITY_RESOURCE_GROUP"),
        env("FLEETMATE_ELEVATION_TRANSCRIPT_ACCOUNT"),
        env("FLEETMATE_ELEVATION_IDENTITY_PREFIX"));
}
