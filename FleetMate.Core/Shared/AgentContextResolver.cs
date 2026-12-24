using FleetMate.Core.Config;
using FleetMate.Core.Models.Devices;
using FleetMate.Core.Models.Identity;
using FleetMate.Core.Models.Inventory;
using FleetMate.Core.Models.Projects;
using FleetMate.Core.Models.Reporting;
using FleetMate.Core.Models.Tickets;
using FleetMate.Core.Services.Inventory;

namespace FleetMate.Core.Shared;

/// <summary>
/// Which agent context block a row's record becomes. Each app unwraps its own
/// row view models first and hands the record here, so the mapping is shared.
/// </summary>
public static class AgentContextResolver
{
    /// <summary>The block for <paramref name="record"/>, or null when it is not a record agents can be given.</summary>
    public static AgentContext? Resolve(object? record, FleetMateConfig? config) => record switch
    {
        UnifiedTask task => AgentContexts.WorkItem(task),
        WorkItem workItem => AgentContexts.WorkItem(workItem.AsUnifiedTask()),
        UnifiedPullRequest pr => AgentContexts.PullRequest(pr),
        PipelineRun run => AgentContexts.PipelineRun(run),
        DeviceListRow row => AgentContexts.Device(row),
        EntraUser user => AgentContexts.User(user),
        EntraGroup group => AgentContexts.Group(group),
        SnipeAsset asset => config is { UsesSnipeInventory: false }
            ? AgentContexts.Asset(asset, config.CellarumWebUrl, InventoryBackend.Cellarum)
            : AgentContexts.Asset(asset, config?.SnipeUrl),
        TdxTicket ticket => Ticket(ticket, config),
        ReportingDevice device => AgentContexts.ReportingDevice(device),
        _ => null,
    };

    /// <summary>A ticket's block, linking to it in the TeamDynamix web UI when that is configured.</summary>
    public static AgentContext Ticket(TdxTicket ticket, FleetMateConfig? config) =>
        AgentContexts.Ticket(ticket, ticket.Id > 0 ? config?.Tdx?.GetTicketWebUrl(ticket.Id) : null);
}
