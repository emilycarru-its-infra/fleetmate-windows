using FleetMate.Core.Config;
using FleetMate.WinUI.Shell;
using Serilog;

namespace FleetMate.WinUI;

/// <summary>
/// Loading the configuration again without restarting: after Settings saves,
/// and when a configuration file changes on disk. The services are built
/// afresh from <see cref="FleetMateConfig.LoadDesktop"/> and the window rebinds
/// to them (<see cref="ServicesReloaded"/>). Terminal sessions carry over.
/// </summary>
public partial class App
{
    private ConfigFileWatcher? _configWatcher;

    /// <summary>Raised on the UI thread after <see cref="Services"/> has been replaced.</summary>
    public event Action? ServicesReloaded;

    /// <summary>
    /// Watch the configuration files, for the life of the window. A change on
    /// disk reloads once it has settled.
    /// </summary>
    private void StartConfigWatch(MainWindow window)
    {
        _configWatcher = new ConfigFileWatcher(FleetMateConfig.ConfigFilePaths,
            () => window.DispatcherQueue.TryEnqueue(ReloadConfiguration));
        window.Closed += (_, _) =>
        {
            _configWatcher?.Dispose();
            _configWatcher = null;
        };
    }

    /// <summary>Build the services again from the configuration now on disk and in the registry. On the UI thread.</summary>
    public void ReloadConfiguration()
    {
        if (_window == null || Services.DemoMode) return;
        FleetMateConfig config;
        try
        {
            config = FleetMateConfig.LoadDesktop();
        }
        catch (Exception ex)
        {
            // A half-written file: keep running on what is loaded; the next write reloads.
            Log.Warning(ex, "[config] The configuration could not be read; keeping the current services");
            return;
        }

        Log.Information("[config] Reloading the configuration");
        var previous = Services;
        Services = new ShellServices(config, previous: previous);
        previous.Dispose();
        Services.Start();
        ServicesReloaded?.Invoke();
    }
}
