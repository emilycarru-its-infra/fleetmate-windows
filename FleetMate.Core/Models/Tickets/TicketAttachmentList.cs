namespace FleetMate.Core.Models.Tickets;

/// <summary>One attachment row in a ticket's detail, with the words each control carries.</summary>
public sealed record TicketAttachmentItem(TdxAttachment Attachment)
{
    public string Name => TicketAttachments.DisplayName(Attachment);
    public string Subtitle => TicketAttachments.Subtitle(Attachment);

    /// <summary>Only viewable types open directly; anything that could run is save-only.</summary>
    public bool CanOpen => TicketAttachments.CanOpen(Attachment);

    public string OpenTooltip => $"Open {Name}";
    public string SaveTooltip => $"Save {Name}";
    public string SpokenName => string.IsNullOrEmpty(Subtitle) ? Name : $"{Name}, {Subtitle}";
}

/// <summary>A ticket's attachments, newest first, with the section's heading.</summary>
public static class TicketAttachmentList
{
    public static List<TicketAttachmentItem> Rows(TdxTicket ticket) =>
        (ticket.Attachments ?? new List<TdxAttachment>())
            .OrderByDescending(a => a.CreatedDate)
            .Select(a => new TicketAttachmentItem(a))
            .ToList();

    public static string Header(int count) => $"Attachments · {count}";

    public static string SpokenHeader(int count) => $"Attachments, {count}";
}
