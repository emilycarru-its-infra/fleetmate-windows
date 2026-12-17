using System.CommandLine;
using FleetMate.Commands.Devices;
using FleetMate.Commands.Inventory;
using FleetMate.Commands.Tickets;
using FleetMate.Commands.Projects;
using FleetMate.Commands.Identity;
using FleetMate.Commands.Shared;
using FleetMate.Core.Config;
using FleetMate.Core.Services;
using FleetMate.Core.Services.Devices;
using FleetMate.Core.Services.Inventory;
using FleetMate.Core.Services.Tickets;
using FleetMate.Core.Services.Projects;
using FleetMate.Core.Services.Reporting;
using FleetMate.Commands.Reporting;
using FleetMate.Commands.Repos;
using Serilog;
using Serilog.Events;

namespace FleetMate;

class Program
{
    static async Task<int> Main(string[] args)
    {
        // Print UTF-8 so separators such as "·" are not garbled in the console.
        Console.OutputEncoding = System.Text.Encoding.UTF8;

        // Load configuration
        var config = FleetMateConfig.Load();

        // The command line, unlike the desktop app, may sign in: when no silent token exists it
        // falls back to the operator's az session, which signs in at this console if az needs
        // it -- the same way the Mac CLI gets its tokens.
        var azTokens = new AzCliTokenSource();
        EntraTokenSource.CommandLineFallback = (scope, tenant, ct) => azTokens.AcquireAsync(scope, tenant, ct);
        
        // Setup logging
        var logPath = Path.Combine(config.LogPath, "fleetmate-.log");
        Directory.CreateDirectory(config.LogPath);
        FleetMateConfig.MigrateLegacyLogs(config.LogPath);
        
        var logLevel = Enum.TryParse<LogEventLevel>(config.LogLevel, true, out var level) 
            ? level : LogEventLevel.Information;
        
        Log.Logger = new LoggerConfiguration()
            .MinimumLevel.Is(logLevel)
            .WriteTo.File(logPath, 
                rollingInterval: RollingInterval.Day,
                retainedFileCountLimit: 7,
                outputTemplate: "{Timestamp:yyyy-MM-dd HH:mm:ss} [{Level:u3}] {Message:lj}{NewLine}{Exception}")
            .CreateLogger();
        
        try
        {
            // Create services - use default URL if not configured
            config.ReportMateUrl ??= "https://reportmate.example.com";
            using var reportMate = ReportMateService.FromConfig(config);

            var pkgInfoService = new PkgInfoService(config);

            // Create Snipe-IT service if configured. A URL is enough now: auth is
            // the operator's Entra session, so there is no key to wait for. Only
            // while Snipe-IT is the selected inventory: with Ledgine selected
            // nothing here reaches Snipe-IT.
            SnipeService? snipeService = null;
            if (config.IsSnipeConfigured)
            {
                snipeService = SnipeService.FromConfig(config);
            }

            // The selected inventory backend's asset reads, for the commands
            // that follow inventory_backend (wipe's --location and --model).
            IInventoryAssetSource? inventorySource = config.IsInventoryConfigured
                ? InventoryAssetSources.Create(config, snipeService)
                : null;

            // Create SecureShell service if configured
            SecureShellService? secureShellService = null;
            if (config.SecureShell != null)
            {
                var keyPath = config.SecureShell.ResolvedKeyPath;
                if (File.Exists(keyPath) || !string.IsNullOrEmpty(config.SecureShell.GetPrivateKeyFromEnv()))
                {
                    try
                    {
                        secureShellService = new SecureShellService(config.SecureShell, reportMate);
                    }
                    catch (Exception ex)
                    {
                        Log.Warning(ex, "Failed to initialize SecureShell service");
                    }
                }
            }

            // Create Azure DevOps service if configured
            AzureDevOpsService? adoService = null;
            if (!string.IsNullOrEmpty(config.AzureDevOps?.Organization) &&
                !string.IsNullOrEmpty(config.AzureDevOps?.Project))
            {
                adoService = new AzureDevOpsService(config.AzureDevOps);
            }

            // Create Microsoft Graph service. In elevation mode (the default) no
            // local Graph credentials are needed — the in-session identity handles
            // auth — so construct it regardless. FLEETMATE_GRAPH_TRANSPORT=direct
            // falls back to a locally-minted token and requires config.
            var useElevation = !string.Equals(
                Environment.GetEnvironmentVariable("FLEETMATE_GRAPH_TRANSPORT"), "direct",
                StringComparison.OrdinalIgnoreCase);
            // Direct transport needs no credentials to be configured any more —
            // the broker resolves the operator's own token — so Graph is
            // available whenever elevation is on or a tenant is known.
            GraphService? graphService = null;
            if (useElevation || !string.IsNullOrWhiteSpace(config.Graph?.TenantId))
            {
                graphService = new GraphService(config.Graph ?? new GraphConfig(), config.Elevation);
            }

            // Create TeamDynamix service if configured
            // IsConfigured tests BaseUrl, which is what actually says TDX is set
            // up — the same guard the GUI and WinUI hosts use. Gating on AppId
            // alone did not work: defaults give every machine an AppId, so an
            // unconfigured host built a TdxService with a null BaseUrl and
            // crashed startup before argument parsing — including on `--help`
            // and on `configure`, the command that would have fixed it.
            TdxService? tdxService = null;
            if (config.Tdx?.IsConfigured == true)
            {
                // Ticket commands reuse the sign-in FleetMate saved for this
                // Windows user, and fall back to silent SSO without it.
                tdxService = new TdxService(config.Tdx) { SharedSession = new TdxSessionCache() };
            }

            // Build command tree
            var rootCommand = new RootCommand("FleetMate - Fleet orchestration, inventory, deployment monitoring, and troubleshooting")
            {
                Name = "fleetmate"
            };
            
            // Add global options
            var verboseOption = new Option<bool>(
                aliases: new[] { "-v", "--verbose" },
                description: "Enable verbose output");
            rootCommand.AddGlobalOption(verboseOption);
            
            var jsonOption = new Option<bool>(
                aliases: new[] { "--json" },
                description: "Output in JSON format");
            rootCommand.AddGlobalOption(jsonOption);
            
            // Fleet monitoring commands (from aautil)
            rootCommand.AddCommand(ErrorsCommand.Create(reportMate, pkgInfoService));
            rootCommand.AddCommand(TroubleshootCommand.Create(reportMate, pkgInfoService, config));
            rootCommand.AddCommand(DeviceCommand.Create(reportMate));
            
            // Local QA commands (will wrap PowerShell)
            rootCommand.AddCommand(TestCommand.Create(config));
            rootCommand.AddCommand(LintCommand.Create(config, pkgInfoService));
            rootCommand.AddCommand(ValidateCommand.Create(config, pkgInfoService));
            
            // Quality control (port of quality/control.ps1)
            rootCommand.AddCommand(QaCommand.Create(config));
            
            // Projects — my pull request queue across DevOps and GitHub
            rootCommand.AddCommand(FleetMate.Commands.Projects.PullRequestsCommand.Create(config));

            // Utility commands
            rootCommand.AddCommand(LoginCommand.Create(config));
            rootCommand.AddCommand(StatusCommand.Create(config, reportMate, snipeService));
            rootCommand.AddCommand(ConfigureCommand.Create(config));
            
            // Snipe-IT asset management
            rootCommand.AddCommand(SnipeCommand.Create(snipeService, config));

            // Backend-neutral inventory operations (Snipe-IT now, Cellarum after the switch)
            rootCommand.AddCommand(InventoryCommand.Create(config));

            // SecureShell remote execution
            rootCommand.AddCommand(SshCommand.Create(secureShellService, reportMate));

            // Lab operations: rooms, scans and fleet command runs from the roster
            rootCommand.AddCommand(ManageCommand.Create(config, reportMate));

            // Deadline render farm auditing
            rootCommand.AddCommand(DeadlineCommand.Create(secureShellService));

            // Azure DevOps integration
            rootCommand.AddCommand(DevOpsCommand.Create(adoService, reportMate, config.AzureDevOps));

            // Cimian deployment management
            var cimianService = new CimianService(config, secureShellService);
            rootCommand.AddCommand(CimianCommand.Create(graphService, secureShellService, cimianService));

            // Intune device management
            rootCommand.AddCommand(IntuneCommand.Create(graphService, reportMate));
            rootCommand.AddCommand(AutopilotCommand.Create(graphService));
            // Fleet reset — reset devices and clean the records that block re-enrollment
            rootCommand.AddCommand(WipeCommand.Create(graphService, inventorySource));
            // Reversible Windows lock — membership of the lock group, which an Intune remediation enforces
            var lockGroup = config.Graph?.LockGroup ?? new GraphConfig().LockGroup;
            rootCommand.AddCommand(LockCommand.CreateLock(graphService, lockGroup));
            rootCommand.AddCommand(LockCommand.CreateUnlock(graphService, lockGroup));
            // Entra ID (Azure AD) user/group management
            rootCommand.AddCommand(EntraCommand.Create(graphService, reportMate));

            // PIM — the security elevation domain. Runs as the signed-in operator
            // rather than a managed identity: a role activation is a statement about
            // a user, so a service principal cannot make it on their behalf.
            var pimService = EntraTokenSource.Shared is { } tokenSource
                ? new PimService(tokenSource)
                : null;
            rootCommand.AddCommand(PimCommand.Create(pimService));

            // Explicit-domain elevation: every domain, including security, runs as
            // its DevOps-<Domain> managed identity inside an elevation session.
            rootCommand.AddCommand(ElevateCommand.Create(config.Elevation));

            // TeamDynamix (Ticketing)
            rootCommand.AddCommand(TdxCommand.Create(tdxService, reportMate, config.Tdx));

            // Unified task management (FleetMate Boards)
            rootCommand.AddCommand(TasksCommand.Create(config));

            // GitHub Projects v2 board and management
            rootCommand.AddCommand(ProjectsCommand.Create(config));

            // Core repositories across Azure DevOps and GitHub: catalog, checkouts and git
            rootCommand.AddCommand(ReposCommand.Create(config));

            // ReportMate fleet reporting
            rootCommand.AddCommand(ReportMateCommand.Create(reportMate));

            // Teams channel-message search
            rootCommand.AddCommand(FleetMate.Commands.Teams.TeamsCommand.Create(config));

            // Agent CLIs FleetMate's terminal runs
            rootCommand.AddCommand(AgentCommand.Create());

            // The command tree as JSON, which the GUI turns into the agent brief.
            if (args.Length == 1 && args[0] == HelpDump.Flag)
            {
                Console.Out.Write(HelpDump.Serialize(rootCommand));
                return 0;
            }

            var result = await rootCommand.InvokeAsync(args);
            
            // Dispose services
            snipeService?.Dispose();
            (inventorySource as IDisposable)?.Dispose();
            secureShellService?.Dispose();
            adoService?.Dispose();
            graphService?.Dispose();
            tdxService?.Dispose();

            // Handlers report failure through Environment.ExitCode; InvokeAsync
            // returns 0 for a handler that completed, so without this every failed
            // command exited successfully.
            return result != 0 ? result : Environment.ExitCode;
        }
        catch (Exception ex)
        {
            Log.Fatal(ex, "FleetMate crashed");
            Console.ForegroundColor = ConsoleColor.Red;
            Console.WriteLine($"Fatal error: {ex.Message}");
            Console.ResetColor();
            return 1;
        }
        finally
        {
            await Log.CloseAndFlushAsync();
        }
    }
}
