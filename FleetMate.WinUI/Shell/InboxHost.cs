using FleetMate.Core.Config;
using FleetMate.Core.Models.Tickets;
using FleetMate.WinUI.Pages.Tickets;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Serilog;

namespace FleetMate.WinUI.Shell;

/// <summary>
/// Owns the app's one Inbox, so the taskbar count is right from launch and
/// never from two scanners. The Tickets page shows <see cref="Model"/> and
/// keeps only its own state.
///
/// It starts when <see cref="TicketInboxLaunch.ShouldRun"/> says so: a person
/// confirmed signed in (single sign-on is waited for, never prompted), not in
/// demo mode (the page fills the model with fixtures itself), TeamDynamix
/// configured, and the Tickets tab on for this edition and configuration. The
/// model shows the saved inbox the background helper keeps at once, scans on its
/// own interval, and the scanner's lock keeps it from scanning beside the helper.
///
/// It stops, clearing the count, when any of that stops being true: signed
/// out, the module switched off, or services replaced by ones without
/// TeamDynamix. A configuration reload replaces <c>App.Services</c>; the host
/// then drops its subscription to the old session and binds the new one. Use on the UI thread.
/// </summary>
internal static class InboxHost
{
    private static TicketInboxViewModel? _model;
    private static ShellServices? _bound;
    private static DispatcherQueue? _queue;
    private static bool _attached;
    private static bool _running;
    private static int _serial;

    public static TicketInboxViewModel Model => _model ??= new TicketInboxViewModel();

    public static void Attach(Window window)
    {
        if (_attached || CaptureHarness.DirectoryFromArgs(Environment.GetCommandLineArgs()) != null) return;
        _attached = true;
        _queue = window.DispatcherQueue;
        Bind();
        App.Current.ServicesReloaded += () => _queue.TryEnqueue(() =>
        {
            _running = false;
            Bind();
            Evaluate();
        });
        Pages.Settings.SettingsViewModel.ModulesChanged += () => _queue.TryEnqueue(Evaluate);
        window.Closed += (_, _) =>
        {
            _attached = false;
            Unbind();
            _model?.Stop();
        };
        Evaluate();
    }

    /// <summary>
    /// The page found the signed-in person. In demo mode that fills the model with
    /// fixtures; otherwise it starts the Inbox if the app could not find the person itself.
    /// </summary>
    public static void OfferPerson(TdxPerson? me)
    {
        if (App.Services.DemoMode) { Model.SetPerson(me); return; }
        if (me == null || !ShouldRun()) return;
        Run(me);
    }

    /// <summary>Start for <paramref name="me"/>, or move a running Inbox to them; the model ignores the person it already has.</summary>
    private static void Run(TdxPerson me)
    {
        if (_running) { Model.SetPerson(me); return; }
        _running = true;
        Model.Rebind(me);
    }

    private static void Bind()
    {
        Unbind();
        _bound = App.Services;
        _bound.TdxSession.SignInChanged += OnSignInChanged;
    }

    private static void Unbind()
    {
        if (_bound != null) _bound.TdxSession.SignInChanged -= OnSignInChanged;
        _bound = null;
    }

    private static void OnSignInChanged() => _queue?.TryEnqueue(Evaluate);

    private static bool TicketsModuleOn()
    {
        var services = App.Services;
        var hidden = services.DemoMode ? new HashSet<string>() : UserPreferences.HiddenModules;
        return AppTabs.Visible(AppEdition.Current, hidden).Contains(TicketInboxLaunch.TicketsTab);
    }

    private static bool ShouldRun()
    {
        var services = App.Services;
        return TicketInboxLaunch.ShouldRun(services.DemoMode, services.Tdx != null, TicketsModuleOn(),
            services.TdxSession.IsEnabled, services.TdxSession.IsSignedIn);
    }

    private static void Evaluate()
    {
        var services = App.Services;
        if (services.DemoMode) return;
        var serial = ++_serial;
        if (!ShouldRun())
        {
            if (_running || _model != null) Model.Stop();
            _running = false;
            return;
        }
        // Also while running: the sign-in may have changed to someone else. The
        // lookup is remembered per account, so the same person costs no request.
        _ = StartAsync(services, serial);
    }

    private static async Task StartAsync(ShellServices services, int serial)
    {
        TdxPerson? me = null;
        try
        {
            me = await services.Tdx!.GetMeAsync();
        }
        catch (Exception ex)
        {
            Log.Debug(ex, "[inbox] Could not resolve the signed-in TDX person");
        }
        // Signed out, switched off or replaced while that read ran: the newer decision stands.
        if (serial != _serial || !ReferenceEquals(services, App.Services)) return;
        if (me != null) { Run(me); return; }
        if (!_running) return;
        // Someone else signed in and could not be looked up: never leave the last person's Inbox showing.
        _running = false;
        Model.Stop();
    }
}
