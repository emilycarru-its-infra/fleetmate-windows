using FleetMate.Core.Config;
using FleetMate.Core.Models.Tickets;
using FleetMate.WinUI.Pages.Tickets;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Windows.UI;
using Windows.UI.ViewManagement;

namespace FleetMate.WinUI.Pages;

/// <summary>
/// Opening an Inbox row opens its ticket at that comment, as on the Mac: the
/// Activity filter switches if it would hide the comment, the detail pane
/// scrolls to it, and it is tinted for a moment. The scroll is repeated once
/// after the page has settled, because the workflow, tasks and description
/// load above the activity and push it down. With the system's animation
/// setting off, the scroll jumps and the tint ends without fading.
/// </summary>
public sealed partial class TicketsPage
{
    private static readonly TimeSpan TintHold = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan TintFade = TimeSpan.FromMilliseconds(600);

    private int _focusSerial;

    private static bool AnimationsEnabled => new UISettings().AnimationsEnabled;

    /// <summary>Scroll the open ticket to <paramref name="feedId"/> and tint it, then return while the tint holds; does nothing when another ticket is open or the comment is not in its activity.</summary>
    private async Task FocusInboxCommentAsync(int ticketId, int feedId)
    {
        if (Detail.Ticket?.Id != ticketId) return;
        var serial = ++_focusSerial;
        if (Detail.FilterShowing(feedId) is not { } filter) return;
        if (filter != Detail.FeedFilter)
        {
            var tag = filter.ToString();
            FeedFilterBar.SelectedItem = FeedFilterBar.Items.First(i => (string?)i.Tag == tag);
        }

        var animate = AnimationsEnabled;
        await Task.Delay(150);
        if (serial != _focusSerial || Detail.Ticket?.Id != ticketId) return;
        var element = BringCommentIntoView(feedId, animate);
        if (element == null) return;

        var tint = Tint(element);
        _ = HoldCommentAsync(serial, ticketId, feedId, animate, tint);
    }

    /// <summary>Realign once the page has settled, then let the tint go.</summary>
    private async Task HoldCommentAsync(int serial, int ticketId, int feedId, bool animate, CommentTint tint)
    {
        await Task.Delay(750);
        if (serial == _focusSerial && Detail.Ticket?.Id == ticketId) BringCommentIntoView(feedId, animate);
        await Task.Delay(TintHold - TimeSpan.FromMilliseconds(750));
        await tint.EndAsync(animate, TintFade);
    }

    private FrameworkElement? BringCommentIntoView(int feedId, bool animate)
    {
        if (Detail.FeedItemHolding(feedId) is not { } item) return null;
        var repeater = FindFeedRepeater();
        var index = repeater == null ? -1 : Detail.Feed.ToList().IndexOf(item);
        if (repeater == null || index < 0) return null;
        var element = repeater.TryGetElement(index) ?? repeater.GetOrCreateElement(index);
        element.UpdateLayout();
        (element as FrameworkElement)?.StartBringIntoView(new BringIntoViewOptions
        {
            AnimationDesired = animate,
            VerticalAlignmentRatio = 0.05,
        });
        return element as FrameworkElement;
    }

    /// <summary>The Activity's list, found by what it shows, so a change to the detail pane's layout does not lose it.</summary>
    private ItemsRepeater? FindFeedRepeater()
    {
        var found = default(ItemsRepeater);
        Find(DetailScroller, e =>
        {
            if (e is ItemsRepeater r && ReferenceEquals(r.ItemsSource, Detail.Feed)) found = r;
            return found != null;
        });
        return found;
    }

    /// <summary>Tint a comment with the accent colour; the element's own background comes back when it ends.</summary>
    private CommentTint Tint(FrameworkElement element)
    {
        if (element is not Panel panel) return CommentTint.None;
        var accent = new UISettings().GetColorValue(UIColorType.Accent);
        var brush = new SolidColorBrush(Color.FromArgb(0x30, accent.R, accent.G, accent.B));
        var previous = panel.Background;
        panel.Background = brush;
        return new CommentTint(panel, brush, previous);
    }

    private sealed class CommentTint(Panel? panel, SolidColorBrush? brush, Brush? previous)
    {
        public static CommentTint None { get; } = new(null, null, null);

        public async Task EndAsync(bool fade, TimeSpan duration)
        {
            if (panel == null || brush == null) return;
            if (fade && ReferenceEquals(panel.Background, brush))
            {
                var animation = new ColorAnimation { To = Color.FromArgb(0, brush.Color.R, brush.Color.G, brush.Color.B), Duration = duration };
                Storyboard.SetTarget(animation, brush);
                Storyboard.SetTargetProperty(animation, "Color");
                var storyboard = new Storyboard();
                storyboard.Children.Add(animation);
                storyboard.Begin();
                await Task.Delay(duration);
            }
            if (ReferenceEquals(panel.Background, brush)) panel.Background = previous;
        }
    }
}

public sealed partial class TicketsPage
{
    /// <summary>The Inbox parity views of the QA capture: Unread Only, an open email, and a ticket opened at its comment.</summary>
    private async Task ShowInboxParityCaptureViewAsync(string view)
    {
        Inbox.SetUnreadOnly(view == "inbox-unread", persist: false);
        InboxUnreadOnlyToggle.IsChecked = Inbox.UnreadOnly;
        if (Inbox.Rows.FirstOrDefault() is { } first) first.SetEmailOpen(view == "inbox-email");
        if (view == "inbox-comment")
        {
            var ticket = DemoTickets.Tickets.First(t => t.Id == CapturedTicket);
            await OpenTicketAsync(ticket);
            await FocusInboxCommentAsync(CapturedTicket, DemoTicketInbox.CommentOnCapturedTicket);
        }
        else CloseTicket();
        SetInboxVisible(true, moveFocus: false, persist: false);
        await Task.Delay(500);
        UpdateLayout();
    }

    private void ResetInboxCapture()
    {
        Inbox.SetUnreadOnly(UserPreferences.TicketsInboxUnreadOnly, persist: false);
        InboxUnreadOnlyToggle.IsChecked = Inbox.UnreadOnly;
        foreach (var row in Inbox.Rows) row.SetEmailOpen(false);
    }
}
