using FleetMate.Core.Models.Tickets;
using Xunit;

namespace FleetMate.Tests;

/// <summary>
/// A feed card's reply state: which thread it belongs to, when Post Reply is
/// offered, and how the card reads.
/// </summary>
public class FeedDisplayItemTests
{
    [Fact]
    public void AReplyBelongsToItsParentsThread()
    {
        Assert.False(TicketFeedReplyRules.IsReply(id: 10, threadId: 10));
        Assert.True(TicketFeedReplyRules.IsReply(id: 11, threadId: 10));
    }

    [Fact]
    public void PostReplyNeedsTextAndNoPostInFlight()
    {
        Assert.False(TicketFeedReplyRules.CanPostReply("", 0, posting: false));
        Assert.False(TicketFeedReplyRules.CanPostReply("  ", 0, posting: false));
        Assert.True(TicketFeedReplyRules.CanPostReply("On it", 0, posting: false));
        Assert.False(TicketFeedReplyRules.CanPostReply("On it", 0, posting: true));
    }

    [Fact]
    public void TheThreadShowsWithRepliesOrAnOpenComposer()
    {
        Assert.False(TicketFeedReplyRules.ShowsThread(composing: false, replyCount: 0));
        Assert.True(TicketFeedReplyRules.ShowsThread(composing: true, replyCount: 0));
        Assert.True(TicketFeedReplyRules.ShowsThread(composing: false, replyCount: 1));
    }

    [Fact]
    public void ThePrivateMarkerFollowsTheEntry()
    {
        Assert.Contains("private", TicketFeedReplyRules.AccessibleName(false, "Operator", "1 Jan", isPrivate: true));
        Assert.DoesNotContain("private", TicketFeedReplyRules.AccessibleName(false, "Operator", "1 Jan", isPrivate: false));
    }
}
