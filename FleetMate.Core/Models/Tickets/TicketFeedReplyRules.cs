namespace FleetMate.Core.Models.Tickets;

/// <summary>
/// The rules behind a comment card's reply composer, kept apart from the
/// toolkit that draws it: which thread an entry belongs to, when Post Reply is
/// offered, what it says, and when Delete Reply… shows.
/// </summary>
public static class TicketFeedReplyRules
{
    /// <summary>A reply belongs to its parent's thread, so its id differs from the thread's.</summary>
    public static bool IsReply(int id, int threadId) => threadId != id;

    /// <summary>Post Reply needs text or files, and waits while a post is in flight.</summary>
    public static bool CanPostReply(string? draft, int attachmentCount, bool posting) =>
        !posting && (!string.IsNullOrWhiteSpace(draft) || attachmentCount > 0);

    /// <summary>Attach… waits while the reply posts, as on the Mac.</summary>
    public static bool CanAttachReply(bool posting) => !posting;

    /// <summary>The Mac's label: "Post Reply", or "Post Reply with Attachments" when files go too.</summary>
    public static string PostReplyLabel(int attachmentCount) =>
        attachmentCount > 0 ? "Post Reply with Attachments" : "Post Reply";

    public static string PostReplyToolTip(int attachmentCount) => attachmentCount > 0
        ? "Upload the files to the ticket, then post the reply (Ctrl+Enter)"
        : "Post this reply in the thread (Ctrl+Enter)";

    /// <summary>Delete Reply… is offered on the signed-in person's own replies only, never on a top-level comment.</summary>
    public static bool OffersDelete(bool isReply, bool canDelete) => isReply && canDelete;

    /// <summary>A thread shows once it has replies or its composer is open.</summary>
    public static bool ShowsThread(bool composing, int replyCount) => composing || replyCount > 0;

    /// <summary>What a screen reader hears for the card.</summary>
    public static string AccessibleName(bool isReply, string author, string date, bool isPrivate) =>
        $"{(isReply ? "Reply" : "Comment")} from {author}, {date}{(isPrivate ? ", private" : "")}";
}
