using FleetMate.Core.Config;
using FleetMate.Core.Identity;
using Serilog;

namespace FleetMate.WinUI.Shell;

/// <summary>
/// The earlier WPF app's launch preload, so search and Recent Activity start full
/// rather than waiting for each tab to be opened: the fleet (in Devices), the
/// device groups, and the person's work items, recent work items and sprints,
/// for the modules this edition has and the person has not hidden
/// (<see cref="LaunchPreload"/>); a placeholder tab loads nothing. It never runs in demo mode, never opens a
/// sign-in window (Azure DevOps waits for the silent sign-in and is skipped
/// without it), never holds up the window, and each read is the one the tab
/// takes when it opens, not a second.
/// </summary>
public sealed partial class ShellServices
{
    private LaunchPreloadPlan PreloadPlan => LaunchPreload.For(
        AppTabs.Visible(AppEdition.Current, DemoMode ? new HashSet<string>() : UserPreferences.HiddenModules)
            .Where(AppEdition.Current.HasTab).ToList(), DemoMode);

    /// <summary>Whether ReportMate's devices have yet to be read, so a search says they are still loading.</summary>
    public bool ReportingNeedsLoad => !DemoMode && ReportMateService != null && _reportingLoadedAt == null && ReportingError == null;

    private void StartPreload()
    {
        var plan = PreloadPlan;
        if (plan.DeviceGroups && Identity is PreloadingIdentityDirectory directory) _ = PreloadDeviceGroupsAsync(directory);
        if (plan.WorkItems && DevOpsService is { } devOps) _ = PreloadWorkItemsAsync(devOps);
    }

    private async Task PreloadDeviceGroupsAsync(PreloadingIdentityDirectory directory)
    {
        // The Identity tab already asked (it opened at launch): its read stands.
        if (directory.Preload() is not { } read) return;
        try
        {
            var groups = await read;
            // The tab's own load fills these too; the preload only fills search until it does.
            if (CachedGroups.Count == 0) CachedGroups = groups.ToList();
            Log.Information("Preloaded {Count} groups", groups.Count);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Log.Warning(ex, "Failed to preload groups");
        }
    }

    private async Task PreloadWorkItemsAsync(Core.Services.Projects.AzureDevOpsService devOps)
    {
        // Wait for the silent sign-in StartDevelopment began; without it, nothing is read.
        try { await AttemptSilentDevOpsSsoAsync(); }
        catch (Exception ex) when (ex is not OutOfMemoryException) { Log.Debug(ex, "[preload] Azure DevOps sign-in failed"); }
        if (!IsDevOpsSignedIn && !devOps.HasValidToken)
        {
            Log.Information("[preload] Azure DevOps is not signed in; work items load with the Projects tab");
            return;
        }
        try
        {
            await Task.WhenAll(LoadMyWorkItemsAsync(), LoadRecentWorkItemsAsync());
            Log.Information("Preloaded {Count} work items and {Sprints} sprints", CachedWorkItems.Count, Sprints.Count);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Log.Warning(ex, "Failed to preload work items");
        }
    }
}
