using FleetMate.Core.Models.Tickets;

namespace FleetMate.WinUI.Pages.Tickets;

/// <summary>Where an Inbox comment sits in the open ticket's Activity.</summary>
public sealed partial class TicketDetailViewModel
{
    /// <summary>
    /// The Activity filter under which the comment shows: the current one when
    /// it already does, otherwise the first that does. Null when the open
    /// ticket's activity does not hold it among the entries shown.
    /// </summary>
    public TicketFeedFilter? FilterShowing(int feedId) => TicketFeedFocus.FilterFor(_feed, feedId, FeedFilter);

    /// <summary>The listed entry that holds the comment: the comment itself, or the thread it is a reply in.</summary>
    public TicketFeedItem? FeedItemHolding(int feedId) =>
        Feed.FirstOrDefault(i => i.Entry.Id == feedId || i.Replies.Any(r => r.Entry.Id == feedId));
}
