using System.Globalization;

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

    public static string Title(TicketInboxItem item) => string.IsNullOrWhiteSpace(item.TicketTitle) ? "Untitled" : item.TicketTitle!;

    public static string Number(TicketInboxItem item) => $"#{item.TicketId}";

    public static string Author(TicketInboxItem item) => string.IsNullOrWhiteSpace(item.Author) ? "Unknown" : item.Author!;

    /// <summary>The comment's collapsed text: greetings and blank lines do not spend the two lines.</summary>
    public static string OneRun(TicketInboxItem item) =>
        string.Join(' ', (item.Body ?? "").Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));

    /// <summary>
    /// Mail's dates, as on the Mac: a time today, "Yesterday", the weekday
    /// within the last week, then the date.
    /// </summary>
    public static string ShortDate(DateTime created, DateTime now, CultureInfo? culture = null)
    {
        culture ??= CultureInfo.CurrentCulture;
        var local = created.Kind == DateTimeKind.Utc ? created.ToLocalTime() : created;
        var today = now.Kind == DateTimeKind.Utc ? now.ToLocalTime() : now;
        var days = (today.Date - local.Date).Days;
        if (days <= 0) return local.ToString("t", culture);
        if (days == 1) return "Yesterday";
        if ((today - local).TotalDays < 7) return local.ToString("dddd", culture);
        return local.ToString("d", culture);
    }

    public static string ShortDate(TicketInboxItem item) => ShortDate(item.Created, DateTime.Now);

    /// <summary>What a screen reader says for a row: read state first, since it is not drawn in text.</summary>
    public static string Spoken(TicketInboxItem item, bool isRead) =>
        $"{(isRead ? "Read" : "Unread")}. {Author(item)}{(item.IsPrivate ? ", private" : "")}, {ShortDate(item)}. {Title(item)}, ticket {item.TicketId}. {OneRun(item)}";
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

    /// <summary>
    /// The number on the app's taskbar icon, the one place a count is drawn:
    /// empty at zero and when the person turned the indication off.
    /// </summary>
    public static string TaskbarLabel(int unread, bool indicationEnabled) =>
        indicationEnabled ? TicketInboxBadge.Label(unread) : "";

    /// <summary>What the taskbar says for the icon; empty when it has no number.</summary>
    public static string TaskbarDescription(int unread, bool indicationEnabled) =>
        indicationEnabled && unread > 0 ? $"{unread} unread ticket {(unread == 1 ? "comment" : "comments")}" : "";
}
