namespace FleetMate.Core.Services.Activity;

/// <summary>
/// A few fictional log entries for demo mode and the QA capture. Every title,
/// serial and path is made up. Nothing here runs outside demo mode.
/// </summary>
public static class ActivityDemoData
{
    /// <summary>Fill <paramref name="log"/> with fictional actions and requests, once.</summary>
    public static void Seed(ActivityLog log)
    {
        if (log.Snapshot().Count > 0) return;
        var serials = new[] { "DMX10001A", "DMX10002B" };

        var sync = log.Begin("Sync devices", "Microsoft Graph", serials);
        Request(log, sync, "POST", "https://graph.example.com/v1.0/deviceManagement/managedDevices/00000000-0000-0000-0000-000000000001/syncDevice", 204, 212);
        Request(log, sync, "POST", "https://graph.example.com/v1.0/deviceManagement/managedDevices/00000000-0000-0000-0000-000000000002/syncDevice", 204, 187);
        log.Finish(sync, null);

        var restart = log.Begin("Restart devices", "Microsoft Graph", new[] { "DMX10003C" });
        Request(log, restart, "POST", "https://graph.example.com/v1.0/deviceManagement/managedDevices/00000000-0000-0000-0000-000000000003/rebootNow", 403, 96);
        log.Finish(restart, null);

        var ticket = log.Begin("Open ticket 1042", "Tickets");
        Request(log, ticket, "GET", "https://tickets.example.com/TDWebApi/api/1/tickets/1042", 200, 341);
        Request(log, ticket, "GET", "https://tickets.example.com/TDWebApi/api/1/tickets/1042/feed", 200, 268);
        log.Finish(ticket, null);

        log.Record("Inventory", "GET", new Uri("https://inventory.example.com/api/v1/hardware?limit=500"), 200,
            DateTimeOffset.Now, TimeSpan.FromMilliseconds(622));
        log.Record("Azure DevOps", "GET", new Uri("https://devops.example.com/org/_apis/wit/workitems"), 200,
            DateTimeOffset.Now, TimeSpan.FromMilliseconds(158));
        log.Record("Azure DevOps", "GET", new Uri("https://devops.example.com/org/_apis/git/pullrequests"), 503,
            DateTimeOffset.Now, TimeSpan.FromMilliseconds(1204));

        var erase = log.Begin("Erase devices", "Microsoft Graph", new[] { "DMX10004D" });
        log.Finish(erase, "HTTP 429");
    }

    private static void Request(ActivityLog log, ActivityAction action, string method, string url, int status, int milliseconds) =>
        log.Record(action.Service, method, new Uri(url), status, DateTimeOffset.Now, TimeSpan.FromMilliseconds(milliseconds), action: action);
}
