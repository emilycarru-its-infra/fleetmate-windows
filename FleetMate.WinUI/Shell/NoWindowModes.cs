using FleetMate.Core.Config;
using FleetMate.Core.Models.Tickets;
using FleetMate.Core.Services;
using FleetMate.Core.Services.SignIn;
using FleetMate.Core.Services.Tickets;
using FleetMate.SignIn;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Serilog;

namespace FleetMate.WinUI.Shell;

/// <summary>The ways the exe runs with no window, chosen from its arguments and its own name.</summary>
internal enum NoWindowMode
{
    /// <summary>A normal launch.</summary>
    None,

    /// <summary>The Run entry's <c>--inbox-agent</c>, or the exe copied as the helper's name: keeps the worker running.</summary>
    InboxSupervisor,

    /// <summary>The supervisor's child, <c>--inbox-agent-worker</c>: keeps the ticket inbox current.</summary>
    InboxWorker,

    /// <summary><c>--headless-tdx-sso</c>: sign in once, print a JSON line, exit.</summary>
    HeadlessTdxSso,
}

/// <summary>
/// The exe's no-window modes, ported from the WPF app: the inbox helper
/// (<see cref="InboxAgent"/> and <see cref="InboxAgentSupervisor"/>, in
/// FleetMate.Core) and the desktop smoke's headless TeamDynamix sign-in. The
/// decision is made before any window is created. None of these takes the
/// single-instance lock, so opening the app beside a running helper opens a
/// normal window, and none ever shows a sign-in window: the sign-in is the
/// silent chain (saved or peer session, HTTP Negotiate, hidden WebView2) and
/// nothing else.
/// </summary>
internal static class NoWindowModes
{
    // Never activated, so never shown; it only keeps the XAML dispatcher
    // running once a hidden sign-in browser's own window has closed.
    private static Window? _keepAlive;
    private static HelperServices? _services;

    public static NoWindowMode FromArgs(IReadOnlyCollection<string> args, string? executablePath)
    {
        if (InboxAgent.IsRequested(args)) return NoWindowMode.InboxWorker;
        if (InboxAgentSupervisor.IsRequested(args, executablePath)) return NoWindowMode.InboxSupervisor;
        if (TdxHeadlessSmoke.IsRequested(args)) return NoWindowMode.HeadlessTdxSso;
        return NoWindowMode.None;
    }

    /// <summary>
    /// The supervisor needs no configuration, services or XAML: only the loop
    /// that keeps the worker running. Returns the process exit code.
    /// </summary>
    public static int RunSupervisor()
    {
        var exitCode = 0;
        InboxAgentSupervisor.RunForAppAsync(code => exitCode = code).GetAwaiter().GetResult();
        return exitCode;
    }

    /// <summary>
    /// Start the worker or the smoke on the XAML dispatcher thread, which the
    /// hidden sign-in browser needs. Called from <c>OnLaunched</c> in place of
    /// the window.
    /// </summary>
    public static void Launch(NoWindowMode mode)
    {
        var queue = DispatcherQueue.GetForCurrentThread();
        _keepAlive = new Window();
        _services = new HelperServices(queue);
        _ = RunAsync(mode, _services);
    }

    public static void Dispose()
    {
        _services?.Dispose();
        _services = null;
    }

    private static async Task RunAsync(NoWindowMode mode, HelperServices services)
    {
        try
        {
            if (mode == NoWindowMode.InboxWorker)
            {
                services.StartSessionKeeper();
                await new InboxAgent(services).RunAsync();
            }
            else
            {
                var (exitCode, json) = await TdxHeadlessSmoke.RunAsync(services.Tdx, services.Config.Tdx?.BaseUrl,
                    baseUrl => TdxBrowserSignIn.SignInAsync(baseUrl, async () => await HiddenSignInBrowser.CreateAsync()));
                Console.WriteLine(json);
                services.Shutdown(exitCode);
            }
        }
        catch (Exception ex)
        {
            // A helper that faulted and stayed up would do nothing; leaving
            // lets the supervisor start a new one.
            Log.Fatal(ex, "[inbox-agent] {Mode} stopped on an unhandled error", mode);
            services.Shutdown(1);
        }
    }

    /// <summary>
    /// The few services the no-window modes read, built the way the window's
    /// are (<see cref="ShellServices"/>) without the Inventory, Development,
    /// Identity and Devices services a helper never uses.
    /// </summary>
    private sealed class HelperServices : IInboxAgentHost, IDisposable
    {
        private readonly DispatcherQueue _queue;
        private TdxSessionCoordinator? _session;

        public HelperServices(DispatcherQueue queue)
        {
            _queue = queue;
            Config = FleetMateConfig.LoadDesktop();
            Auth = new AuthManager(Config);
            if (Config.Tdx is { } tdx && !string.IsNullOrEmpty(tdx.BaseUrl))
            {
                Tdx = new TdxService(tdx);
                Log.Information("TdxService initialized");
            }
            TicketCache = new TicketBoardCache(() => Tdx, () => Config.Tdx, () => _session?.Settled ?? Task.CompletedTask,
                () => TimeSpan.FromMinutes(Config.CacheMinutes));
        }

        public FleetMateConfig Config { get; }
        public AuthManager Auth { get; }
        public TdxService? Tdx { get; }
        public TicketBoardCache TicketCache { get; }

        public string? TdxBaseUrl => Config.Tdx?.BaseUrl;
        public string? LegacyServiceKey => Config.TicketInboxLegacyServiceKey;

        /// <summary>Renew the TeamDynamix sign-in in the background, as the window does, with nothing to report to and no window to open.</summary>
        public void StartSessionKeeper()
        {
            if (_session != null || Tdx == null || Config.Tdx is not { SsoEnabled: true }) return;
            var session = new TdxSessionCoordinator(Config.Tdx, Tdx, Auth,
                (baseUrl, step, ct) => TdxBrowserSignIn.SignInAsync(baseUrl,
                    async () => await HiddenSignInBrowser.CreateAsync(), step, ct))
            {
                ReportsStatus = false,
                InteractiveSignIn = null,
            };
            session.SignInChanged += () =>
            {
                if (TicketCache.IdentityChanged) TicketCache.Reset();
                else TicketCache.Invalidate();
            };
            _session = session;
            session.Start();
        }

        public Task SignInSilentAsync() => _session?.AttemptSilentAsync() ?? Task.CompletedTask;

        public Task LoadBoardAsync() => TicketCache.LoadAsync();

        public void Shutdown(int exitCode)
        {
            Environment.ExitCode = exitCode;
            _queue.TryEnqueue(() => Application.Current.Exit());
        }

        public void Dispose()
        {
            _session?.Dispose();
            TicketCache.Dispose();
            Tdx?.Dispose();
        }
    }
}
