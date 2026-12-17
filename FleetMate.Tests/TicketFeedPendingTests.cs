using FleetMate.Core.Models.Tickets;
using Xunit;

namespace FleetMate.Tests;

/// <summary>
/// A comment or reply just posted stays on screen until TeamDynamix lists it,
/// and is never shown twice. Fixtures are synthetic.
/// </summary>
public class TicketFeedPendingTests
{
    private static readonly DateTime T0 = new(2026, 1, 5, 9, 0, 0, DateTimeKind.Utc);

    private static TdxFeedEntry Entry(int id, int minutes, params TdxFeedEntry[] replies) => new()
    {
        Id = id, Body = $"Entry {id}", CreatedDate = T0.AddMinutes(minutes), CreatedFullName = "DEMO Person",
        Replies = replies.ToList(), RepliesCount = replies.Length,
    };

    [Fact]
    public void ACommentTheFeedOmitsIsAddedAtTheNewestEnd()
    {
        var pending = new TicketFeedPending();
        pending.AddComment(Entry(30, 30), 101, T0);

        var merged = pending.Merge(new[] { Entry(20, 20), Entry(10, 10) }, 101, T0.AddSeconds(5));

        Assert.Equal(new[] { 30, 20, 10 }, merged.Select(e => e.Id));
    }

    [Fact]
    public void AnOldestFirstFeedGetsItAtTheEnd()
    {
        var pending = new TicketFeedPending();
        pending.AddComment(Entry(30, 30), 101, T0);

        var merged = pending.Merge(new[] { Entry(10, 10), Entry(20, 20) }, 101, T0.AddSeconds(5));

        Assert.Equal(new[] { 10, 20, 30 }, merged.Select(e => e.Id));
    }

    [Fact]
    public void ACommentTheFeedNowListsIsNeverShownTwice()
    {
        var pending = new TicketFeedPending();
        pending.AddComment(Entry(30, 30), 101, T0);

        var merged = pending.Merge(new[] { Entry(30, 30), Entry(20, 20) }, 101, T0.AddSeconds(5));
        var again = pending.Merge(new[] { Entry(20, 20) }, 101, T0.AddSeconds(6));

        Assert.Equal(new[] { 30, 20 }, merged.Select(e => e.Id));
        Assert.Equal(new[] { 20 }, again.Select(e => e.Id));
        Assert.True(pending.IsEmpty);
    }

    [Fact]
    public void AddingTheSameCommentTwiceKeepsOne()
    {
        var pending = new TicketFeedPending();
        pending.AddComment(Entry(30, 30), 101, T0);
        pending.AddComment(Entry(30, 30), 101, T0);

        Assert.Single(pending.Apply(new[] { Entry(20, 20) }, 101).Where(e => e.Id == 30));
    }

    [Fact]
    public void ApplyOnTheShownFeedNeverDuplicates()
    {
        var pending = new TicketFeedPending();
        pending.AddComment(Entry(30, 30), 101, T0);

        var shown = pending.Apply(new[] { Entry(20, 20) }, 101);
        var again = pending.Apply(shown, 101);

        Assert.Equal(new[] { 30, 20 }, again.Select(e => e.Id));
    }

    [Fact]
    public void AnEntryPastItsLifetimeIsDropped()
    {
        var pending = new TicketFeedPending();
        pending.AddComment(Entry(30, 30), 101, T0);

        var merged = pending.Merge(new[] { Entry(20, 20) }, 101, T0 + TicketFeedPending.Lifetime + TimeSpan.FromSeconds(1));

        Assert.Equal(new[] { 20 }, merged.Select(e => e.Id));
        Assert.True(pending.IsEmpty);
    }

    [Fact]
    public void AnEntryBelongsToItsTicket()
    {
        var pending = new TicketFeedPending();
        pending.AddComment(Entry(30, 30), 101, T0);

        var other = pending.Merge(new[] { Entry(20, 20) }, 202, T0.AddSeconds(5));
        var own = pending.Merge(new[] { Entry(20, 20) }, 101, T0.AddSeconds(6));

        Assert.Equal(new[] { 20 }, other.Select(e => e.Id));
        Assert.Equal(new[] { 30, 20 }, own.Select(e => e.Id));
    }

    [Fact]
    public void AReplyJoinsItsThreadUntilTheFeedListsIt()
    {
        var pending = new TicketFeedPending();
        pending.AddReply(Entry(55, 40), 20, 101, T0);

        var merged = pending.Merge(new[] { Entry(20, 20, Entry(50, 25)) }, 101, T0.AddSeconds(5));
        Assert.Equal(new[] { 50, 55 }, merged[0].ReplyList.Select(r => r.Id));

        var listed = pending.Merge(new[] { Entry(20, 20, Entry(50, 25), Entry(55, 40)) }, 101, T0.AddSeconds(6));
        Assert.Equal(new[] { 50, 55 }, listed[0].ReplyList.Select(r => r.Id));
        Assert.True(pending.IsEmpty);
    }

    [Fact]
    public void ADeletedPendingReplyIsForgotten()
    {
        var pending = new TicketFeedPending();
        pending.AddReply(Entry(55, 40), 20, 101, T0);
        pending.RemoveReply(55);

        var merged = pending.Apply(new[] { Entry(20, 20) }, 101);

        Assert.Empty(merged[0].ReplyList);
    }
}
