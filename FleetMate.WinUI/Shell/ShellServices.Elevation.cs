using FleetMate.Core.Config;
using FleetMate.Core.Services;

namespace FleetMate.WinUI.Shell;

/// <summary>
/// The elevated sessions' monitor: the window chrome's shield dot and
/// Settings › Authentication read it, and it can start the sessions when the
/// configuration says to (<see cref="ElevationConfig.PrewarmOnLaunch"/>).
/// As in FleetMate.GUI it is Off when elevation is not configured or Graph
/// goes direct, and there is none in demo mode.
/// </summary>
public sealed partial class ShellServices
{
    /// <summary>The elevated sessions' state, or null in demo mode.</summary>
    public ElevationMonitor? Elevation { get; private set; }

    /// <summary>Called from the constructor, after Graph is set up.</summary>
    private void InitializeElevation(FleetMateConfig config) =>
        Elevation = new ElevationMonitor(config.Elevation,
            directTransport: Graph == null || string.Equals(
                Environment.GetEnvironmentVariable("FLEETMATE_GRAPH_TRANSPORT"), "direct", StringComparison.OrdinalIgnoreCase));

    private void StartElevation() => Elevation?.Start();

    private void DisposeElevation() => Elevation?.Dispose();
}
