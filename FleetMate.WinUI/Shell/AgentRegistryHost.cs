using FleetMate.Core.Config;
using FleetMate.Core.Services.Agents;
using Serilog;

namespace FleetMate.WinUI.Shell;

/// <summary>
/// The edition's agent registry for the window's life: the agent sidebar's
/// rows, the folder policy every registry or extra-folder session passes, and
/// the scope Development and Projects follow in the focused editions. It is
/// static, so it outlives a configuration reload (which replaces
/// <see cref="App.Services"/>) and keeps the last good list. Demo mode reads
/// no file: it shows <see cref="AgentRegistryDemo"/>.
/// </summary>
internal static class AgentRegistryHost
{
    private static readonly TimeSpan ReadInterval = TimeSpan.FromSeconds(5);
    private static AgentRepoRegistryReader? _reader;
    private static string? _readerPath;
    private static DateTime _readAt = DateTime.MinValue;
    private static bool _read;
    private static bool _demoProblem;

    /// <summary>What was read last; no rows until the first read.</summary>
    public static AgentRegistrySnapshot Current { get; private set; } = AgentRegistrySnapshot.None;

    /// <summary>Raised after every read, on the thread that read; true for a Rescan the person asked for.</summary>
    public static event Action<bool>? Changed;

    /// <summary>Read the registry file now. <paramref name="rescan"/> is the Rescan command, which also brings back rows the person removed.</summary>
    public static AgentRegistrySnapshot Read(bool rescan = false)
    {
        _read = true;
        _readAt = DateTime.UtcNow;
        if (App.Services.DemoMode) Current = AgentRegistryDemo.Snapshot(_demoProblem);
        else
        {
            var path = App.Services.Config.Terminal.RegistryPath;
            if (_reader == null || _readerPath != path)
            {
                _reader = AgentRepoRegistryReader.For(AppEdition.Current, path);
                _readerPath = path;
            }
            try { Current = AgentRegistrySnapshot.From(_reader.Refresh()); }
            catch (Exception ex)
            {
                // The reader keeps its own last good list; this only guards the UI thread.
                Log.Warning(ex, "Agent registry: the file could not be read");
            }
            if (Current.Problem is { } problem) Log.Information("Agent registry: {Problem}", problem);
        }
        Changed?.Invoke(rescan);
        return Current;
    }

    /// <summary>Read again when the app comes to the front, at most every few seconds.</summary>
    public static void ReadIfStale()
    {
        if (DateTime.UtcNow - _readAt >= ReadInterval) Read();
    }

    /// <summary>The registry, read once if nothing has read it yet.</summary>
    public static AgentRegistrySnapshot EnsureRead() => _read ? Current : Read();

    /// <summary>
    /// Null when an agent may start in <paramref name="folder"/>; otherwise the
    /// plain sentence that says why not. It asks the policy with the work
    /// registry (<see cref="AgentFolderGate"/>), so it fails closed. Demo mode
    /// starts nothing real, so it allows every folder.
    /// </summary>
    public static string? Refusal(string? folder)
    {
        if (App.Services.DemoMode) return null;
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        return AgentFolderGate.Refusal(EnsureRead().List, folder, home, App.Services.Config.Terminal.FolderPolicy);
    }

    /// <summary>Demo mode only: show the problem banner over the same rows, for the QA capture.</summary>
    public static void ShowDemoProblem(bool on)
    {
        if (!App.Services.DemoMode) return;
        _demoProblem = on;
        Read();
    }
}
