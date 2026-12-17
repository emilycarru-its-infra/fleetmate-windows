using FleetMate.Core.Models.Tickets;

namespace FleetMate.WinUI.Pages.Tickets;

/// <summary>
/// Made-up tickets for demo mode (<c>--demo</c>, <c>--capture</c> or
/// <c>FLEETMATE_DEMO=1</c>), built from Core's real <see cref="TdxTicket"/> model
/// so the list, board and widgets run through the same code as live data.
/// Every name, team and ticket here is fictional; no service is contacted,
/// so screenshots taken in this mode are safe to publish.
/// </summary>
public static class DemoTickets
{
    private static readonly DateTime Now = DateTime.UtcNow;

    public static IReadOnlyList<TdxTicket> Tickets { get; } = Build();

    private static List<TdxTicket> Build()
    {
        var rows = new (int Id, string Title, string Status, string Priority, string? Responsible, string Group,
            string Requestor, int Days, bool Sla, string Type)[]
        {
            (204811, "Laptop drops Wi-Fi after waking from sleep", "In Process", "High", "Jordan Lee", "Endpoint Team", "Avery Kim", 2, false, "Hardware"),
            (204809, "Projector in studio B shows no signal over HDMI", "New", "High", null, "Classroom Technology", "Priya Shah", 0, false, "Classroom"),
            (204802, "Request access to the shared render queue", "Awaiting Input", "Medium", "Sam Patel", "Identity & Access", "Noah Fischer", 4, false, "Access"),
            (204797, "Password reset loop on the self-service portal", "In Process", "Emergency", "Riley Chen", "Identity & Access", "Mia Laurent", 1, true, "Account"),
            (204790, "New starter: workstation and accounts for Monday", "In Process", "High", "Jordan Lee", "Endpoint Team", "Ethan Moore", 6, false, "Onboarding"),
            (204781, "Plotter queue stuck with a 2 GB job", "On Hold", "Medium", "Casey Nguyen", "Print Services", "Lena Ortiz", 9, false, "Printing"),
            (204774, "Design suite licence for a visiting instructor", "Awaiting Input", "Low", "Sam Patel", "Software Licensing", "Omar Haddad", 12, false, "Software"),
            (204766, "Second monitor flickers on docking station", "New", "Low", null, "Endpoint Team", "Grace Ito", 3, false, "Hardware"),
            (204758, "VPN disconnects every 20 minutes off campus", "In Process", "High", "Morgan Diaz", "Network", "Lucas Brandt", 15, true, "Network"),
            (204750, "Shared drive permissions for the thesis cohort", "In Process", "Medium", "Riley Chen", "Identity & Access", "Hannah Weiss", 18, false, "Access"),
            (204733, "Audio interface not detected in edit suite 3", "On Hold", "Medium", "Taylor Brooks", "Classroom Technology", "Diego Ramos", 24, false, "Classroom"),
            (204712, "Replace swollen battery on loaner laptop", "New", "High", null, "Endpoint Team", "Zoe Martin", 33, true, "Hardware"),
            (204698, "Email signature template for the events team", "Awaiting Input", "Low", "Casey Nguyen", "Service Desk", "Isla Novak", 41, false, "Request"),
            (204677, "Lab machines slow to log in on Monday mornings", "In Process", "Medium", "Morgan Diaz", "Endpoint Team", "Felix Dubois", 47, false, "Performance"),
            (204650, "Wireless keyboard set for the reading room", "On Hold", "Low", "Taylor Brooks", "Service Desk", "Ruby Clarke", 58, false, "Hardware"),
            (204611, "Archive a departed instructor's mailbox", "Resolved", "Low", "Sam Patel", "Identity & Access", "Theo Bauer", 64, false, "Account"),
            (204598, "Colour calibration for the photo studio displays", "In Process", "Medium", "Jordan Lee", "Classroom Technology", "Ava Rossi", 72, false, "Classroom"),
            (204540, "Guest Wi-Fi sign-in page times out", "New", "Medium", null, "Network", "Leo Varga", 5, false, "Network"),
        };

        return rows.Select(r =>
        {
            var created = Now.AddDays(-r.Days).AddHours(-3);
            return new TdxTicket
            {
                Id = r.Id,
                Title = r.Title,
                TypeName = r.Type,
                ClassificationName = "Incident",
                StatusName = r.Status,
                PriorityName = r.Priority,
                ImpactName = r.Priority is "Emergency" or "High" ? "Affects Department" : "Affects User",
                UrgencyName = r.Priority is "Emergency" ? "High" : "Medium",
                ResponsibleFullName = r.Responsible,
                ResponsibleGroupName = r.Group,
                RequestorName = r.Requestor,
                RequestorEmail = r.Requestor.ToLowerInvariant().Replace(' ', '.') + "@example.edu",
                AccountName = "Academic Affairs",
                SourceName = "Self-Service Portal",
                ServiceName = r.Type + " Support",
                LocationName = "Main Building",
                SlaName = "Standard 3 business days",
                IsSlaViolated = r.Sla,
                IsOnHold = r.Status == TicketStats.OnHoldStatus,
                RespondByDate = created.AddHours(8),
                ResolveByDate = created.AddDays(3),
                CreatedDate = created,
                CreatedFullName = r.Requestor,
                ModifiedDate = Now.AddHours(-(r.Id % 30)),
                ModifiedFullName = r.Responsible ?? "System",
                DaysOld = r.Days,
                Description = r.Id == FormattedId ? FormattedDescription : DescriptionFor(r.Title, r.Requestor),
            };
        }).Select(t =>
        {
            // Two children under the new-starter ticket, so the outline and fold controls show.
            if (t.Id == 204811) t.Attachments = DemoAttachments(t.CreatedDate);
            if (t.Id is 204766 or 204540) { t.ParentId = 204790; t.ParentTitle = "New starter: workstation and accounts for Monday"; }
            return t;
        }).ToList();
    }

    /// <summary>Files on the first ticket: three that open in a viewer, one that can only be saved.</summary>
    private static List<TdxAttachment> DemoAttachments(DateTime created) => new()
    {
        new() { Id = new Guid(1, 0, 0, new byte[8]), Name = "wifi-error-screenshot.png", ContentType = "image/png", Size = 184_320, CreatedDate = created.AddHours(1), CreatedFullName = "Avery Kim" },
        new() { Id = new Guid(2, 0, 0, new byte[8]), Name = "driver-event-log.txt", ContentType = "text/plain", Size = 22_528, CreatedDate = created.AddHours(4), CreatedFullName = "Jordan Lee" },
        new() { Id = new Guid(3, 0, 0, new byte[8]), Name = "adapter-report.pdf", ContentType = "application/pdf", Size = 1_258_291, CreatedDate = created.AddHours(5), CreatedFullName = "Jordan Lee" },
        new() { Id = new Guid(4, 0, 0, new byte[8]), Name = "driver-rollback.exe", ContentType = "application/octet-stream", Size = 4_404_019, CreatedDate = created.AddHours(8), CreatedFullName = "Jordan Lee" },
    };

    /// <summary>The signed-in person in demo mode, responsible for some of the tickets.</summary>
    public static TdxPerson Me { get; } = new() { FullName = "Jordan Lee", FirstName = "Jordan", LastName = "Lee" };

    /// <summary>The demo ticket whose description and comments use formatting, for the QA capture of the body view and editor.</summary>
    public const int FormattedId = 204811;

    private const string FormattedDescription = """
        <h3>Summary</h3>
        <p>The laptop loses its <strong>Wi-Fi</strong> connection every time it wakes from sleep and only reconnects after a restart. The <a href="https://docs.example.org/wifi-troubleshooting">troubleshooting guide</a> did not help.</p>
        <h3>Steps to reproduce</h3>
        <ol><li>Close the lid for a few minutes.</li><li>Open the lid and sign in.</li><li>Run <code>netsh wlan show interfaces</code> and note the state.</li></ol>
        <h3>What I have tried</h3>
        <ul><li>Restarted twice</li><li>Forgot and re-joined the network<ul><li>No change</li></ul></li></ul>
        <pre>Name        : Wi-Fi
        State       : disconnected</pre>
        <table>
          <thead><tr><th>Check</th><th>Result</th><th align="right">Attempts</th></tr></thead>
          <tbody>
            <tr><td>Driver update</td><td>No change</td><td align="right">2</td></tr>
            <tr><td>Power plan reset</td><td><em>Worked once</em></td><td align="right">1</td></tr>
          </tbody>
        </table>
        <blockquote><p>It only happens on the office network.</p></blockquote>
        """;

    private static string DescriptionFor(string title, string requestor) =>
        $"{title}.\n\nThis started earlier in the week and happens every time. I have restarted twice and checked the cables. " +
        $"It is blocking work for the rest of the team, so anything that gets us going again today would help.\n\n— {requestor.Split(' ')[0]}";

    /// <summary>The activity feed for a ticket: comments plus the edits and status changes TDX logs as entries.</summary>
    public static IReadOnlyList<TdxFeedEntry> FeedFor(TdxTicket t)
    {
        var who = t.ResponsibleFullName ?? "Service Desk";
        var start = t.CreatedDate;
        var entries = new List<TdxFeedEntry>
        {
            new() { Id = 1, CreatedDate = start, CreatedFullName = t.RequestorName, Body = "Ticket created from the self-service portal." },
            new() { Id = 2, CreatedDate = start.AddMinutes(40), CreatedFullName = "System", Body = $"Changed Responsible Group from Nothing to {t.ResponsibleGroupName}." },
            new() { Id = 3, CreatedDate = start.AddHours(2), CreatedFullName = who, Body = "Changed Status from New to In Process." },
            new() { Id = 4, CreatedDate = start.AddHours(3), CreatedFullName = who, Body = "<p>Thanks, I can reproduce this. Could you tell me <strong>roughly when</strong> it last worked?</p><ul><li>Which <code>build</code> is installed</li><li>Whether anyone nearby sees the same thing</li></ul>" },
            new() { Id = 5, CreatedDate = start.AddHours(5), CreatedFullName = t.RequestorName, Body = "<p>It was fine until <em>Monday</em>. The person at the next desk has it too, as the <a href=\"https://docs.example.org/status\">status page</a> shows.</p>",
                Replies = [new() { Id = 9, CreatedDate = start.AddHours(5.5), CreatedFullName = who, Body = "<p>Thanks, I will <strong>roll back</strong> one machine today.</p>" }] },
            new() { Id = 6, CreatedDate = start.AddHours(6), CreatedFullName = who, Body = $"Changed Priority from Medium to {t.PriorityName}.", IsPrivate = true },
            new() { Id = 7, CreatedDate = start.AddHours(7), CreatedFullName = who, Body = "<p>Internal note: likely the driver update from the weekend. Rolling one machine back to confirm.</p><table><thead><tr><th>Machine</th><th>Driver</th><th align=\"right\">Drops</th></tr></thead><tbody><tr><td>Lab 1</td><td><code>22.40.1</code></td><td align=\"right\">3</td></tr><tr><td>Lab 2</td><td><code>22.30.0</code></td><td align=\"right\">0</td></tr></tbody></table>", IsPrivate = true },
            new() { Id = 10, CreatedDate = start.AddHours(8), CreatedFullName = who, Body = "<p>This is the adapter list on the affected machine:</p><p><img alt=\"Adapter list on the affected machine\" src=\"data:image/png;base64,iVBORw0KGgoAAAANSUhEUgAAAMgAAABkCAIAAABM5OhcAAABHElEQVR42u3bsQ2AIBRFUfZxIHdzIzdgBKtfIokNOxASiJzk9C/53k5Nx3nBcMkJEBbCQlggLISFsEBYCAthgbAQFsICYSEshAXCYuGwSv1gOGEhLISFsFwBYSEshAXCQljsG9YTb7c7Rze7/94Vll1h2RWWQwvLoe0Ky66wHFpYDm1XWHaF5dDCcmi7wrIrLIcWlkPbFZZdYTn0jmH5JA1fkCIshAXCQlgIC4SFsBAW+BParneFDi0sh7YrLLvCcmhhObRdYdkVlgcsLIe2Kyy7wvKAheXQdoVlV1gesLAc2q6w7PoTGl+QgrAQFsICYSEshAXCQlgIC4SFsBAWCAthISwQFsJCWCAshIWwQFgIC2GBsBAWwgJhMUEDOd5QzYz5lVIAAAAASUVORK5CYII=\"></p>" },
        };
        if (t.StatusName is not ("New" or "In Process"))
        {
            entries.Add(new() { Id = 8, CreatedDate = start.AddHours(9), CreatedFullName = who, Body = $"Changed Status from In Process to {t.StatusName}." });
        }
        return entries.OrderByDescending(e => e.CreatedDate).ToList();
    }
}
