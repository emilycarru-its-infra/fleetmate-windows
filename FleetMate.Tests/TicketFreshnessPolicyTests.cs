using FleetMate.Core.Models.Tickets;
using Xunit;

namespace FleetMate.Tests;

/// <summary>When the Tickets page reads again by itself, and what the Inbox row and its unread dot say.</summary>
public class TicketFreshnessPolicyTests
{
    private static readonly DateTime Now = new(2026, 12, 8, 12, 0, 0, DateTimeKind.Utc);

    [Fact]
    public void Board_IsDue_AfterFiveMinutes_OrTwoOnActivation()
    {
        Assert.False(TicketFreshnessPolicy.IsBoardDue(Now, false, false, Now.AddMinutes(-4), DateTime.MinValue, DateTime.MinValue));
        Assert.True(TicketFreshnessPolicy.IsBoardDue(Now, false, false, Now.AddMinutes(-5), DateTime.MinValue, DateTime.MinValue));
        Assert.True(TicketFreshnessPolicy.IsBoardDue(Now, true, false, Now.AddMinutes(-2), DateTime.MinValue, DateTime.MinValue));
        Assert.False(TicketFreshnessPolicy.IsBoardDue(Now, true, false, Now.AddMinutes(-1), DateTime.MinValue, DateTime.MinValue));
    }

    [Fact]
    public void Board_IsNotDue_WhileLoading_OrJustTried_OrHeldOffByAFailure()
    {
        var old = Now.AddHours(-1);
        Assert.False(TicketFreshnessPolicy.IsBoardDue(Now, false, true, old, DateTime.MinValue, DateTime.MinValue));
        Assert.False(TicketFreshnessPolicy.IsBoardDue(Now, false, false, old, Now.AddMinutes(-1), DateTime.MinValue));
        Assert.False(TicketFreshnessPolicy.IsBoardDue(Now, false, false, old, DateTime.MinValue, Now.AddMinutes(1)));
        Assert.True(TicketFreshnessPolicy.IsBoardDue(Now, false, false, old, Now.AddMinutes(-2), Now));
    }

    [Fact]
    public void Detail_IsDue_AMinuteAfterTheLastTry_UnlessAFailureHoldsItOff()
    {
        Assert.False(TicketFreshnessPolicy.IsDetailDue(Now, Now.AddSeconds(-59), DateTime.MinValue));
        Assert.True(TicketFreshnessPolicy.IsDetailDue(Now, Now.AddSeconds(-60), DateTime.MinValue));
        Assert.False(TicketFreshnessPolicy.IsDetailDue(Now, Now.AddMinutes(-10), TicketFreshnessPolicy.RetryAt(Now.AddMinutes(-1))));
        Assert.Equal(Now.AddMinutes(5), TicketFreshnessPolicy.RetryAt(Now));
    }

    [Fact]
    public void RepliesToRefresh_ChoosesChangedOrUnknownThreads_OrAllWhenTheTicketChanged()
    {
        var unchanged = new TdxFeedEntry { Id = 1, RepliesCount = 1, Replies = new() { new TdxFeedEntry { Id = 11 } } };
        var grown = new TdxFeedEntry { Id = 2, RepliesCount = 2, Replies = new() { new TdxFeedEntry { Id = 21 } } };
        var unseen = new TdxFeedEntry { Id = 3, RepliesCount = 1 };
        var none = new TdxFeedEntry { Id = 4, RepliesCount = 0 };
        var held = new[] { unchanged, grown }.ToDictionary(e => e.Id);
        var visible = new[] { unchanged, grown, unseen, none };

        Assert.Equal(new[] { 2, 3 }, TicketFreshnessPolicy.RepliesToRefresh(visible, held, ticketChanged: false));
        Assert.Equal(new[] { 1, 2, 3 }, TicketFreshnessPolicy.RepliesToRefresh(visible, held, ticketChanged: true));
    }

    [Fact]
    public void InboxRowText_ReadsTheSameEverywhere()
    {
        var item = new TicketInboxItem { FeedId = 5, TicketId = 204811, TicketTitle = "Wi-Fi drops", Author = "Avery Kim", Body = "First line\nsecond line", IsPrivate = true, Created = Now };
        Assert.Equal("#204811 · Wi-Fi drops", TicketInboxRowText.Heading(item));
        Assert.Equal("Avery Kim · Private", TicketInboxRowText.Byline(item));
        Assert.Equal("First line second line", TicketInboxRowText.Preview(item));
        var spoken = TicketInboxRowText.Spoken(item, isRead: false);
        Assert.StartsWith("Unread. Avery Kim, private, ", spoken);
        Assert.EndsWith(". Wi-Fi drops, ticket 204811. First line second line", spoken);
        Assert.StartsWith("Read.", TicketInboxRowText.Spoken(item, isRead: true));
        Assert.Equal("#1 · Untitled", TicketInboxRowText.Heading(new TicketInboxItem { TicketId = 1 }));
    }

    [Fact]
    public void InboxIndicator_IsADot_NeverANumber_AndFollowsThePreference()
    {
        Assert.True(TicketInboxIndicator.ShowsDot(3, true));
        Assert.False(TicketInboxIndicator.ShowsDot(0, true));
        Assert.False(TicketInboxIndicator.ShowsDot(3, false));
        Assert.Equal("3 unread", TicketInboxIndicator.Status(3, true));
        Assert.Equal("", TicketInboxIndicator.Status(3, false));
        Assert.Contains("3 unread", TicketInboxIndicator.ToolTip(3, true, withShortcut: true));
        Assert.Contains("Ctrl+Alt+3", TicketInboxIndicator.ToolTip(3, true, withShortcut: true));
        Assert.DoesNotContain("Ctrl+Alt+3", TicketInboxIndicator.ToolTip(3, true, withShortcut: false));
        Assert.DoesNotContain("unread", TicketInboxIndicator.ToolTip(3, false, withShortcut: false));
    }
}
