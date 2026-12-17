using FleetMate.Core.Models.Tickets;
using FleetMate.Core.Services.Tickets;

namespace FleetMate.WinUI.Pages.Tickets;

/// <summary>
/// Keeping the open ticket current while the page idles: the page's refresh
/// loop calls <see cref="RefreshQuietlyAsync"/> about every minute
/// (<see cref="TicketFreshnessPolicy"/>). It reads the ticket and its
/// activity again and changes only what is different, so the scroll position,
/// the composer and unsaved picks stay as they are. A slow answer for a ticket
/// no longer open, or for another account, is dropped.
/// </summary>
public sealed partial class TicketDetailViewModel
{
    private readonly Queue<int> _replyQueue = new();
    private readonly HashSet<int> _replyPending = new();
    private CancellationTokenSource? _quietCts;
    private bool _feedRenderPending;

    /// <summary>A write is running, or the person is mid-edit: a quiet read waits.</summary>
    private bool IsBusyWriting => IsPosting || IsSaving;

    /// <summary>
    /// Read the open ticket and its activity again; true when something was
    /// different and the pane changed. Throws when TeamDynamix cannot be read,
    /// so the loop can back off.
    /// </summary>
    public async Task<bool> RefreshQuietlyAsync(TdxService service, CancellationToken ct)
    {
        if (Ticket is not { } previous || _loads.Current is not { } load || IsBusyWriting) return false;
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct);
        _quietCts?.Cancel();
        _quietCts = linked;
        var account = service.AuthenticatedUserId;
        try
        {
            var ticket = await service.GetTicketOrThrowAsync(previous.Id, linked.Token);
            var feed = await service.GetTicketFeedOrThrowAsync(previous.Id, linked.Token);
            if (!_loads.IsCurrent(load) || Ticket?.Id != previous.Id) return false;

            var held = _feed.ToDictionary(e => e.Id);
            var visible = TicketFeedView.Filter(feed, FeedFilter).Take(TicketFreshnessPolicy.FeedWindow).ToList();
            foreach (var id in TicketFreshnessPolicy.RepliesToRefresh(visible, held, ticket.ModifiedDate != previous.ModifiedDate))
                if (_replyPending.Add(id)) _replyQueue.Enqueue(id);

            var fetched = new Dictionary<int, List<TdxFeedEntry>>();
            var ids = new List<int>();
            while (ids.Count < TicketFreshnessPolicy.RepliesPerPass && _replyQueue.TryDequeue(out var next))
            {
                _replyPending.Remove(next);
                if (visible.Any(e => e.Id == next)) ids.Add(next);
            }
            foreach (var id in ids)
            {
                var thread = await service.GetFeedEntryOrThrowAsync(id, linked.Token);
                fetched[id] = thread.ReplyList.ToList();
            }

            linked.Token.ThrowIfCancellationRequested();
            if (!_loads.IsCurrent(load) || Ticket?.Id != previous.Id
                || !string.Equals(account, service.AuthenticatedUserId, StringComparison.OrdinalIgnoreCase)) return false;
            return ApplyQuietRefresh(previous, ticket, _pending.Merge(TicketFeedRefresh.Merge(feed, _feed, fetched), ticket.Id));
        }
        catch (OperationCanceledException) when (linked.IsCancellationRequested) { return false; }
        finally
        {
            if (ReferenceEquals(_quietCts, linked)) _quietCts = null;
        }
    }

    /// <summary>Put a newer ticket and activity in the pane when they differ; false when nothing changed.</summary>
    internal bool ApplyQuietRefresh(TdxTicket previous, TdxTicket ticket, List<TdxFeedEntry> feed)
    {
        if (Ticket?.Id != ticket.Id) return false;
        var changed = false;
        if (ticket.ModifiedDate != previous.ModifiedDate && !IsEditingDescription)
        {
            Ticket = ticket;
            Followed(ticket);
            Edited?.Invoke(ticket);
            changed = true;
        }

        var feedChanged = !TicketFeedRefresh.Same(_feed, feed);
        _feed = feed;
        // A reply being written is not redrawn under the person's hands; it waits.
        if (ReplyingTo != null) _feedRenderPending |= feedChanged;
        else if (feedChanged || _feedRenderPending)
        {
            _feedRenderPending = false;
            ShowFeed();
        }
        return changed || feedChanged;
    }

    /// <summary>A manual refresh or another ticket makes a quiet read in flight stale.</summary>
    public void NoteManualRefresh()
    {
        _quietCts?.Cancel();
        _replyQueue.Clear();
        _replyPending.Clear();
        _feedRenderPending = false;
    }
}
