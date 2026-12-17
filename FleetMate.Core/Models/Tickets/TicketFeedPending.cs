namespace FleetMate.Core.Models.Tickets;

/// <summary>
/// Comments and replies posted from here that the ticket feed may not list
/// yet. TeamDynamix answers a post with the entry it created, but a feed read
/// straight afterwards can still come back without it, so the ticket looked as
/// if the post never went out. Each posted entry is kept here and merged into
/// every feed read until TeamDynamix lists it, or until <see cref="Lifetime"/>
/// passes. An entry is never shown twice: one the feed lists is dropped, and
/// one already in the feed is not added again.
/// </summary>
public sealed class TicketFeedPending
{
    private sealed record Comment(int TicketId, TdxFeedEntry Entry, DateTime PostedAt);
    private sealed record Reply(int TicketId, int ParentId, TdxFeedEntry Entry, DateTime PostedAt);

    public static readonly TimeSpan Lifetime = TimeSpan.FromSeconds(120);

    private readonly List<Comment> _comments = new();
    private readonly List<Reply> _replies = new();

    public bool IsEmpty => _comments.Count == 0 && _replies.Count == 0;

    public void AddComment(TdxFeedEntry entry, int ticketId, DateTime? now = null)
    {
        if (entry.Id == 0 || _comments.Any(c => c.Entry.Id == entry.Id)) return;
        _comments.Add(new Comment(ticketId, entry, now ?? DateTime.UtcNow));
    }

    public void AddReply(TdxFeedEntry reply, int parentId, int ticketId, DateTime? now = null)
    {
        if (reply.Id == 0 || _replies.Any(r => r.Entry.Id == reply.Id)) return;
        _replies.Add(new Reply(ticketId, parentId, reply, now ?? DateTime.UtcNow));
    }

    /// <summary>Forget a reply that was deleted before TeamDynamix listed it.</summary>
    public void RemoveReply(int id) => _replies.RemoveAll(r => r.Entry.Id == id);

    /// <summary>
    /// <paramref name="fetched"/> with this ticket's posted entries added where
    /// TeamDynamix left them out. Entries it now lists, and entries past
    /// <see cref="Lifetime"/>, are dropped.
    /// </summary>
    public List<TdxFeedEntry> Merge(IReadOnlyList<TdxFeedEntry> fetched, int ticketId, DateTime? now = null)
    {
        var at = now ?? DateTime.UtcNow;
        var fetchedIds = fetched.Select(e => e.Id).ToHashSet();
        var fetchedReplyIds = fetched.SelectMany(e => e.ReplyList).Select(r => r.Id).ToHashSet();
        _comments.RemoveAll(c => at - c.PostedAt > Lifetime || (c.TicketId == ticketId && fetchedIds.Contains(c.Entry.Id)));
        _replies.RemoveAll(r => at - r.PostedAt > Lifetime || (r.TicketId == ticketId && fetchedReplyIds.Contains(r.Entry.Id)));
        return Apply(fetched, ticketId);
    }

    /// <summary>
    /// <paramref name="feed"/> with this ticket's posted entries added where
    /// missing. Unlike <see cref="Merge"/>, it never treats the feed as
    /// TeamDynamix's word, so it is safe on the feed already on screen.
    /// </summary>
    public List<TdxFeedEntry> Apply(IReadOnlyList<TdxFeedEntry> feed, int ticketId)
    {
        var result = feed.ToList();
        foreach (var pending in _replies.Where(r => r.TicketId == ticketId))
        {
            var index = result.FindIndex(e => e.Id == pending.ParentId);
            if (index < 0 || result[index].ReplyList.Any(r => r.Id == pending.Entry.Id)) continue;
            result[index] = result[index].WithReplies(result[index].ReplyList.Append(pending.Entry).ToList());
        }
        var listed = result.Select(e => e.Id).ToHashSet();
        var missing = _comments.Where(c => c.TicketId == ticketId && !listed.Contains(c.Entry.Id)).Select(c => c.Entry).ToList();
        if (missing.Count == 0) return result;
        if (NewestFirst(result)) { missing.Reverse(); return missing.Concat(result).ToList(); }
        return result.Concat(missing).ToList();
    }

    /// <summary>TeamDynamix lists the ticket feed newest first; follow whatever order it sent.</summary>
    private static bool NewestFirst(IReadOnlyList<TdxFeedEntry> feed) =>
        feed.Count == 0 || feed[0].CreatedDate >= feed[^1].CreatedDate;
}
