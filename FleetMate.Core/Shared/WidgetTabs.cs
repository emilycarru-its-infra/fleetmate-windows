namespace FleetMate.Core.Shared;

/// <summary>Which tabs show a Graphs strip, and which cached data redraws each one's cards.</summary>
public static class WidgetTabs
{
    /// <summary>The cache key of the signed-in person's own work items.</summary>
    public const string MyWorkItemsKey = "MyWorkItems";

    /// <summary>Tabs with no widgets get no section at all.</summary>
    public static bool HasWidgets(string tab) =>
        tab is "Development" or "Projects" or "Devices" or "Inventory" or "Tickets";

    /// <summary>The cache keys whose change should redraw <paramref name="tab"/>'s widgets.</summary>
    public static bool DependsOn(string tab, string cacheKey) => tab switch
    {
        "Devices" => cacheKey is "Devices",
        "Inventory" => cacheKey is "Assets",
        "Tickets" => cacheKey is "Tickets",
        "Projects" => cacheKey is "WorkItems" or "Sprints" or "Issues" or MyWorkItemsKey,
        "Development" => cacheKey is "PullRequests" or "Commits" or "Runs",
        _ => false,
    };
}
