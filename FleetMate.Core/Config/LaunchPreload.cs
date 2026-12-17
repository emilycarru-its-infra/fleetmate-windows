namespace FleetMate.Core.Config;

/// <summary>What to read in the background at launch, so search and Recent Activity start full.</summary>
public sealed record LaunchPreloadPlan(bool Devices, bool DeviceGroups, bool WorkItems)
{
    public static readonly LaunchPreloadPlan None = new(false, false, false);
}

/// <summary>
/// The earlier WPF app's launch preload, limited to the modules the person sees:
/// the fleet for Devices, the device groups for Identity, and their work
/// items and sprints for Projects. A demo reads nothing. Tickets follow the
/// TeamDynamix sign-in, and the sign-in probes run whatever is preloaded.
/// </summary>
public static class LaunchPreload
{
    public static LaunchPreloadPlan For(IReadOnlyCollection<string> visibleTabs, bool demo) =>
        demo ? LaunchPreloadPlan.None
        : new LaunchPreloadPlan(
            Devices: visibleTabs.Contains("Devices"),
            DeviceGroups: visibleTabs.Contains("Identity"),
            WorkItems: visibleTabs.Contains("Projects"));
}
