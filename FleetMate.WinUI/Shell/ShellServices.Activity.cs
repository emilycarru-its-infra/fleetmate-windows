using FleetMate.Core.Models.Identity;
using FleetMate.Core.Models.Inventory;
using FleetMate.Core.Models.Projects;
using FleetMate.Core.Services.Activity;
using FleetMate.Core.Inventory;
using Serilog;

namespace FleetMate.WinUI.Shell;

/// <summary>
/// What Recent Activity and the toolbar search read beyond the tab pages' own
/// caches: the work items loaded so far, the users and groups the Identity tab
/// has listed, and the inventory activity log.
/// </summary>
public sealed partial class ShellServices
{
    private List<SnipeActivity> _snipeActivity = new();
    private DateTime _snipeActivityLoadedAt = DateTime.MinValue;

    /// <summary>Users the Identity tab has found, for search.</summary>
    public List<EntraUser> CachedUsers { get; set; } = new();

    /// <summary>Device groups the Identity tab has listed, for search.</summary>
    public List<EntraGroup> CachedGroups { get; set; } = new();

    /// <summary>Remember users a lookup found; one already known is replaced by the newer record.</summary>
    public void RememberUsers(IEnumerable<EntraUser> found)
    {
        var merged = CachedUsers.ToDictionary(u => u.Id, StringComparer.OrdinalIgnoreCase);
        foreach (var user in found) merged[user.Id] = user;
        CachedUsers = merged.Values.ToList();
    }

    /// <summary>Every work item loaded so far (the operator's own, the recent ones and their initiatives), once each.</summary>
    public IReadOnlyList<WorkItem> CachedWorkItems =>
        (MyWorkItems ?? new List<WorkItem>()).Concat(RecentWorkItems).Concat(InitiativeAncestors)
            .GroupBy(w => w.Id).Select(g => g.First()).ToList();

    /// <summary>The inventory activity log as last read.</summary>
    public IReadOnlyList<SnipeActivity> InventoryActivity => _snipeActivity;

    /// <summary>
    /// Read the inventory activity log, at most every five minutes. A failure
    /// leaves what was read before. Demo mode reads nothing: its entries are seeded.
    /// </summary>
    public async Task LoadSnipeActivityAsync()
    {
        if (DemoMode || Inventory is not { } inventory || DateTime.UtcNow - _snipeActivityLoadedAt < TimeSpan.FromMinutes(5)) return;
        try
        {
            _snipeActivity = await inventory.FetchActivityAsync(50);
            _snipeActivityLoadedAt = DateTime.UtcNow;
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "[activity] Inventory activity log unavailable");
        }
    }

    /// <summary>What <see cref="RecentActivityFeed"/> builds a tab's rows from: the caches already loaded, no API calls.</summary>
    public RecentActivityFeed.Sources BuildActivitySources() => new()
    {
        Tickets = CachedTickets,
        WorkItems = CachedWorkItems,
        Devices = CachedDevices,
        Assets = CachedAssets,
        SnipeActivity = _snipeActivity,
        PullRequests = DevelopmentPullRequests,
    };

    /// <summary>
    /// Demo mode's fixture (registered in App): fictional activity log entries,
    /// inventory activity, and the users and groups the demo directory lists.
    /// </summary>
    public void SeedActivityDemo()
    {
        ActivityDemoData.Seed(ActivityLog.Shared);
        _snipeActivity = InventoryDemoData.Activity(DateTime.UtcNow);
        _snipeActivityLoadedAt = DateTime.UtcNow;
        if (Identity is Pages.Identity.IdentityDemo demo)
        {
            CachedUsers = demo.AllUsers.ToList();
            CachedGroups = demo.AllGroups.ToList();
        }
    }
}
