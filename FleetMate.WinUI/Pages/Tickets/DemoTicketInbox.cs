using FleetMate.Core.Models.Tickets;

namespace FleetMate.WinUI.Pages.Tickets;

/// <summary>
/// Made-up Inbox comments for demo mode, on the fictional tickets of
/// <see cref="DemoTickets"/>. Nothing is read from or saved to TeamDynamix.
/// </summary>
public static class DemoTicketInbox
{
    /// <summary>The Inbox comment that is also a comment on the ticket the QA capture opens, so opening it can scroll to it.</summary>
    public const int CommentOnCapturedTicket = 5;

    public static TicketInboxState State()
    {
        var now = DateTime.UtcNow;
        var state = new TicketInboxState { ScannedThrough = now.AddMinutes(-3) };
        state.Items.AddRange(new[]
        {
            Item(CommentOnCapturedTicket, 204811, "Laptop drops Wi-Fi after waking from sleep", "Jordan Lee", now.AddMinutes(-25),
                "I rolled the adapter driver back on one machine and it has held for two days. Can you confirm on yours?",
                html: "<p>Hi,</p><p>I rolled the <b>adapter driver</b> back on one machine and it has held for two days. Can you confirm on yours?</p><p>The <a href=\"https://docs.example.org/driver\">driver notes</a> list the version.</p>"),
            Item(9002, 204797, "Password reset loop on the self-service portal", "Riley Chen", now.AddHours(-2),
                "The reset link expires before the email arrives. I have asked the mail team to check the delay.", isPrivate: true,
                html: "<p>The reset link expires before the email arrives.</p><ul><li>I have asked the mail team to check the delay</li><li>Please do not reset again meanwhile</li></ul>"),
            Item(9003, 204802, "Request access to the shared render queue", "Sam Patel", now.AddHours(-5),
                "Access is approved. It can take up to an hour to show on the queue."),
            Item(9004, 204758, "VPN disconnects every 20 minutes off campus", "Morgan Diaz", now.AddDays(-1).AddHours(-1),
                "Reproduced on two home networks. The keep-alive setting looks too short."),
            Item(9005, 204790, "New starter: workstation and accounts for Monday", "Avery Kim", now.AddDays(-2),
                "The workstation is imaged and labelled. Accounts are ready."),
            Item(9006, 204781, "Plotter queue stuck with a 2 GB job", "Casey Nguyen", now.AddDays(-4),
                "Cleared the job and restarted the spooler. Please try the print again."),
        });
        state.Items.Sort((a, b) => b.Created.CompareTo(a.Created));
        // The older comments were read; the newest three are not.
        foreach (var id in new[] { 9004, 9005, 9006 }) state.ReadIds.Add(id);
        return state;
    }

    private static TicketInboxItem Item(int feedId, int ticketId, string title, string author, DateTime created, string body, bool isPrivate = false, string? html = null) => new()
    {
        FeedId = feedId, TicketId = ticketId, TicketTitle = title, Author = author, Created = created, Body = body, BodyHtml = html ?? $"<p>{System.Net.WebUtility.HtmlEncode(body)}</p>", IsPrivate = isPrivate,
    };
}
