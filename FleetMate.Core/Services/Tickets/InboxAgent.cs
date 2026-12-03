using FleetMate.Core.Config;
using FleetMate.Core.Models.Tickets;
using Serilog;

namespace FleetMate.Core.Services.Tickets;

/// <summary>
/// What the inbox helper needs from the app hosting it: the services it
/// reads, the silent sign-in and board read the app already has, and a way to
/// end the process. Each app (WPF, WinUI) supplies its own; the helper never
/// reaches for either framework.
/// </summary>
public interface IInboxAgentHost
{
    /// <summary>The TeamDynamix service, or null when it is not configured.</summary>
    TdxService? Tdx { get; }

    /// <summary>The configured TeamDynamix address; empty when not configured.</summary>
    string? TdxBaseUrl { get; }

    /// <summary>The older ticket-inbox service key, when one is configured.</summary>
    string? LegacyServiceKey { get; }

    /// <summary>Sign in to TeamDynamix with nothing on screen (the first sign-in; renewal is the session keeper's).</summary>
    Task SignInSilentAsync();

    /// <summary>Read the ticket board so the app's snapshot is warm.</summary>
    Task LoadBoardAsync();

    /// <summary>End the process with this exit code.</summary>
    void Shutdown(int exitCode);
}

/// <summary>
/// Keeps the ticket inbox current while the app is closed. The same exe,
/// started with <c>--inbox-agent-worker</c> by <see cref="InboxAgentSupervisor"/>,
/// which the installer's Run entry starts at sign-in and which starts this
/// again whenever it exits.
///
/// It has no window or tray icon and never takes the single-instance lock, so
/// opening the app while it runs opens a normal window. It signs in the way
/// the app does, silently and never with a sign-in window, finds the signed-in
/// person, and runs the inbox scan on the app's schedule. Its sign-in is kept
/// alive exactly as the window's is, by the session keeper and
/// <see cref="TdxSessionPolicy"/>: renewed two hours before expiry, retried
/// after 1, 5 and 15 minutes, then every 15, and replaced by a fresher session
/// the window or the other edition saved. The renewal lock keeps it from
/// signing in at the same moment as either. With TeamDynamix not configured
/// it waits an hour and exits, so the next start reads the configuration again.
/// </summary>
public sealed class InboxAgent
{
    public const string Argument = "--inbox-agent-worker";

    /// <summary>The exit code when another helper already runs; the supervisor waits longer after it.</summary>
    public const int AnotherRunningExitCode = 3;

    private static readonly TimeSpan PassInterval = TimeSpan.FromMinutes(5);
    private static readonly TimeSpan SignInRetry = TimeSpan.FromHours(1);
    private static readonly TimeSpan NotConfiguredWait = TimeSpan.FromHours(1);

    private readonly IInboxAgentHost _host;
    private readonly Func<TimeSpan, Task> _delay;
    private readonly string _mutexName;
    private TicketInboxStore _store = new();
    private Task? _boardWarmTask;
    private DateTime _lastBoardWarmUtc = DateTime.MinValue;
    private DateTime _boardWarmRetryUtc = DateTime.MinValue;

    /// <param name="delay">Waits between passes; <see cref="Task.Delay(TimeSpan)"/> unless a test replaces it.</param>
    /// <param name="mutexName">The one-helper-per-person lock; this edition's unless a test replaces it.</param>
    public InboxAgent(IInboxAgentHost host, Func<TimeSpan, Task>? delay = null, string? mutexName = null)
    {
        _host = host;
        _delay = delay ?? (wait => Task.Delay(wait));
        _mutexName = mutexName ?? $@"Local\{AppEdition.Current.Name}.InboxAgent";
    }

    public static bool IsRequested(IEnumerable<string> args) =>
        args.Contains(Argument, StringComparer.OrdinalIgnoreCase);

    public async Task RunAsync()
    {
        if (_host.Tdx is not { } tdx || string.IsNullOrWhiteSpace(_host.TdxBaseUrl))
        {
            // Exiting at once would only be restarted a minute later; wait,
            // then let the next start read the configuration again.
            Log.Information("[inbox-agent] TeamDynamix is not configured; checking again in an hour");
            await _delay(NotConfiguredWait);
            _host.Shutdown(0);
            return;
        }

        // One helper per person and edition; a second start (a repeated Run
        // entry, a manual launch) leaves at once.
        using var single = new Mutex(true, _mutexName, out var first);
        if (!first)
        {
            Log.Information("[inbox-agent] Exiting: another helper is already running");
            _host.Shutdown(AnotherRunningExitCode);
            return;
        }

        Log.Information("[inbox-agent] Started (pid {Pid})", Environment.ProcessId);
        try
        {
            // The first sign-in may reuse the window's saved session. Renewal
            // after that is the session keeper's, on the window's schedule.
            await _host.SignInSilentAsync();
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "[inbox-agent] Sign-in failed");
        }

        _store = new TicketInboxStore(serviceUrl: tdx.InboxServiceUrl, legacyServiceKey: _host.LegacyServiceKey);
        TicketInboxPerson? person = null;
        while (true)
        {
            if (person == null)
            {
                var me = await ResolveMeAsync(tdx);
                if (me?.Uid is not { } uid || uid == Guid.Empty)
                {
                    // The keeper goes on renewing on its backoff meanwhile.
                    Log.Warning("[inbox-agent] Could not sign in or find the signed-in person; trying again in an hour");
                    await _delay(SignInRetry);
                    continue;
                }
                person = new TicketInboxPerson(uid, me.FullName ?? me.DisplayName, me.PrimaryEmail);
            }

            // While signed out, the keeper renews; the pass waits for it.
            if (tdx.IsSsoAuthenticated)
            {
                // A renewed or adopted session may belong to a different person.
                var current = await tdx.GetMeAsync();
                if (current?.Uid is { } currentUid && currentUid != Guid.Empty)
                {
                    person = new TicketInboxPerson(currentUid, current.FullName ?? current.DisplayName, current.PrimaryEmail);
                    await WarmBoardIfDueAsync();
                    await RunPassAsync(tdx, person);
                }
                else person = null;
            }
            await _delay(PassInterval);
        }
    }

    /// <summary>The signed-in person, retried for up to ten minutes while sign-in settles.</summary>
    private async Task<TdxPerson?> ResolveMeAsync(TdxService tdx)
    {
        for (var attempt = 0; attempt < 20; attempt++)
        {
            if (tdx.IsSsoAuthenticated && await tdx.GetMeAsync() is { } me) return me;
            await _delay(TimeSpan.FromSeconds(30));
        }
        return null;
    }

    private Task WarmBoardIfDueAsync()
    {
        if (_boardWarmTask is { IsCompleted: false }) return _boardWarmTask;
        var now = DateTime.UtcNow;
        if (now < _boardWarmRetryUtc || now - _lastBoardWarmUtc < TimeSpan.FromMinutes(10)) return Task.CompletedTask;
        return _boardWarmTask = WarmBoardAsync();
    }

    private async Task WarmBoardAsync()
    {
        try
        {
            await _host.LoadBoardAsync();
            _lastBoardWarmUtc = DateTime.UtcNow;
            _boardWarmRetryUtc = DateTime.MinValue;
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            _boardWarmRetryUtc = DateTime.UtcNow.AddMinutes(5);
            Log.Debug(ex, "[inbox-agent] Board preparation deferred");
        }
    }

    private async Task RunPassAsync(TdxService tdx, TicketInboxPerson person)
    {
        try
        {
            // Start from what is on disk: the window may have scanned last.
            var state = _store.Load(person.Uid);
            var account = tdx.AuthenticatedUserId;
            var scanner = new TicketInboxScanner(tdx, _store,
                stillCurrent: () => string.Equals(account, tdx.AuthenticatedUserId, StringComparison.OrdinalIgnoreCase));
            var progress = new Progress<TicketInboxProgress>(progress => { _ = WarmBoardIfDueAsync(); });
            if (!await scanner.TryRunPassAsync(person, state, progress))
                Log.Debug("[inbox-agent] The app window is scanning; skipped this pass");
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "[inbox-agent] Inbox pass failed");
        }
    }
}
