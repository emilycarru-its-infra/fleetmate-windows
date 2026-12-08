namespace FleetMate.Core.Models.Tickets;

/// <summary>
/// The words of one Inbox row, shared by the WPF and WinUI lists so a comment
/// reads the same in both: the ticket, who wrote it, a one-line preview and when.
/// </summary>
public static class TicketInboxRowText
{
    public static string Heading(TicketInboxItem item) => $"#{item.TicketId} · {item.TicketTitle ?? "Untitled"}";

    public static string Byline(TicketInboxItem item) => (item.Author ?? "Unknown") + (item.IsPrivate ? " · Private" : "");

    public static string Preview(TicketInboxItem item) => (item.Body ?? "").Replace('\r', ' ').Replace('\n', ' ').Trim();

    public static string When(TicketInboxItem item) => item.Created.ToLocalTime().ToString("MMM d 'at' h:mm tt");

    /// <summary>What a screen reader says for a row: read state first, since it is not drawn in text.</summary>
    public static string Spoken(TicketInboxItem item, bool isRead) =>
        $"{(isRead ? "Read" : "Unread")}. {Heading(item)}. {Byline(item)}, {When(item)}. {Preview(item)}";
}

/// <summary>
/// The quiet unread indication on the Inbox button. A dot and a spoken value,
/// never a count drawn on the button, a tab or a segment label.
/// </summary>
public static class TicketInboxIndicator
{
    /// <summary>Whether the dot shows: something is unread and the person has not turned the indication off.</summary>
    public static bool ShowsDot(int unread, bool indicationEnabled) => indicationEnabled && unread > 0;

    /// <summary>What a screen reader hears after "Inbox"; empty when the indication is off.</summary>
    public static string Status(int unread, bool indicationEnabled) =>
        indicationEnabled ? TicketInboxBadge.AccessibleValue(unread) : "";

    /// <summary>The tooltip: the count is named in words, so it is never drawn as a number badge.</summary>
    public static string ToolTip(int unread, bool indicationEnabled, bool withShortcut) =>
        TicketsToolbarRules.InboxToolTip(indicationEnabled ? unread : 0, withShortcut);
}
