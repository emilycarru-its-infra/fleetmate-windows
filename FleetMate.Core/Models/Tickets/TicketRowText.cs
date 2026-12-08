namespace FleetMate.Core.Models.Tickets;

/// <summary>How an outline row reads: its child-count hint, disclosure label and spoken name.</summary>
public static class TicketRowText
{
    public static string ChildCountTooltip(TicketRow row) =>
        row.ChildCount == 1 ? "1 child ticket" : $"{row.ChildCount} child tickets";

    public static string DisclosureName(TicketRow row) =>
        (row.IsExpanded ? "Hide " : "Show ") + ChildCountTooltip(row);

    public static string IdLabel(TicketRow row) => $"#{row.Id}";

    public static string ChildCountLabel(TicketRow row) =>
        row.ChildCount.ToString(System.Globalization.CultureInfo.CurrentCulture);

    /// <summary>The row as a screen reader announces it: number, title, status, and for a parent its children and fold state.</summary>
    public static string SpokenName(TicketRow row)
    {
        var name = $"Ticket {row.Id}, {row.Ticket.Title ?? "untitled"}";
        if (!string.IsNullOrEmpty(row.Ticket.StatusName)) name += $", {row.Ticket.StatusName}";
        if (row.HasChildren) name += $", {ChildCountTooltip(row)}, {(row.IsExpanded ? "expanded" : "collapsed")}";
        if (row.Depth > 0) name += ", child ticket";
        return name;
    }
}
