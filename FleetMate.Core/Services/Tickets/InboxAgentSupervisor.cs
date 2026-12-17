using System.Diagnostics;
using System.IO;
using FleetMate.Core.Config;
using Serilog;

namespace FleetMate.Core.Services.Tickets;

/// <summary>
/// Keeps the inbox helper running. The installer's Run entry starts the exe
/// with <c>--inbox-agent</c>, which lands here; this starts the helper itself
/// (<see cref="InboxAgent"/>, with <c>--inbox-agent-worker</c>) as a child and
/// starts it again whenever it exits, for any reason.
///
/// Windows has no launchd KeepAlive, and a Run entry fires once per sign-in,
/// so without this a helper that crashed or quit stayed gone until the next
/// sign-in, and the saved TeamDynamix session went stale with it. Starts are
/// at least a minute apart, as launchd's ThrottleInterval keeps them on Mac.
/// </summary>
public sealed class InboxAgentSupervisor
{
    public const string Argument = "--inbox-agent";
    /// <summary>The running edition's helper exe name, or null when the edition has no inbox helper.</summary>
    public static string? ExecutableName => AppEdition.Current.InboxHelperExecutable;
    public static bool IsHelperExecutable(string? path) => Path.GetFileName(path ?? "") is { Length: > 0 } name
        && AppEdition.All.Any(e => e.InboxHelperExecutable is { } helper && name.Equals(helper, StringComparison.OrdinalIgnoreCase));

    /// <summary>The least time between two starts of the helper.</summary>
    public static readonly TimeSpan Throttle = TimeSpan.FromSeconds(60);

    /// <summary>
    /// The wait after the helper left because another one was already running
    /// (one started by hand, or by an older version): an hour, not a minute.
    /// </summary>
    public static readonly TimeSpan AnotherRunningWait = TimeSpan.FromHours(1);

    private readonly Func<CancellationToken, Task<int>> _runWorker;
    private readonly Func<TimeSpan, CancellationToken, Task> _delay;
    private readonly Func<DateTime> _now;

    public InboxAgentSupervisor(
        Func<CancellationToken, Task<int>> runWorker,
        Func<TimeSpan, CancellationToken, Task>? delay = null,
        Func<DateTime>? now = null)
    {
        _runWorker = runWorker;
        _delay = delay ?? Task.Delay;
        _now = now ?? (() => DateTime.UtcNow);
    }

    /// <summary>The supervisor starts with the Run entry's switch and without the worker's.</summary>
    public static bool IsRequested(IEnumerable<string> args, string? executable = null)
    {
        var list = args.ToList();
        return !InboxAgent.IsRequested(list) && (list.Contains(Argument, StringComparer.OrdinalIgnoreCase) || IsHelperExecutable(executable));
    }

    /// <summary>How long to wait before starting the helper again.</summary>
    public static TimeSpan RestartDelay(TimeSpan ranFor, int exitCode)
    {
        if (exitCode == InboxAgent.AnotherRunningExitCode) return AnotherRunningWait;
        return ranFor >= Throttle ? TimeSpan.Zero : Throttle - ranFor;
    }

    /// <summary>Run the helper and start it again after every exit, until cancelled.</summary>
    public async Task RunAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            var started = _now();
            int exitCode;
            try
            {
                exitCode = await _runWorker(ct);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                return;
            }
            catch (Exception ex)
            {
                Log.Warning(ex, "[inbox-agent] Could not run the helper");
                exitCode = -1;
            }

            var wait = RestartDelay(_now() - started, exitCode);
            Log.Information("[inbox-agent] Helper exited with {Code}; starting it again in {Wait}", exitCode, wait);
            try
            {
                if (wait > TimeSpan.Zero) await _delay(wait, ct);
            }
            catch (OperationCanceledException)
            {
                return;
            }
        }
    }

    /// <summary>
    /// The Run entry's start: one supervisor per person and edition, for as
    /// long as they are signed in. An edition with no inbox helper starts
    /// nothing and exits.
    /// </summary>
    /// <param name="shutdown">Ends the process with an exit code; the host app's own.</param>
    public static async Task RunForAppAsync(Action<int> shutdown)
    {
        if (ExecutableName is null)
        {
            Log.Information("[inbox-agent] Exiting: {Edition} has no inbox helper", AppEdition.Current.Name);
            shutdown(0);
            return;
        }

        using var single = new Mutex(true, $@"Local\{AppEdition.Current.Name}.InboxAgentSupervisor", out var first);
        if (!first)
        {
            Log.Information("[inbox-agent] Exiting: another supervisor is already running");
            shutdown(0);
            return;
        }

        Log.Information("[inbox-agent] Supervisor started (pid {Pid})", Environment.ProcessId);
        await new InboxAgentSupervisor(StartWorkerAsync).RunAsync(CancellationToken.None);
    }

    private static async Task<int> StartWorkerAsync(CancellationToken ct)
    {
        var alias = ExecutableName is { } name ? Path.Combine(AppContext.BaseDirectory, name) : null;
        var exe = alias != null && File.Exists(alias) ? alias : Environment.ProcessPath
            ?? throw new InvalidOperationException("The app's own path is unknown.");
        using var worker = Process.Start(new ProcessStartInfo(exe, InboxAgent.Argument) { UseShellExecute = false })
            ?? throw new InvalidOperationException("The helper did not start.");
        await worker.WaitForExitAsync(ct);
        return worker.ExitCode;
    }
}
