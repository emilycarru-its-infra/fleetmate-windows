namespace FleetMate.Core.Models.Tickets;

/// <summary>
/// When the Tickets page reads again on its own while it is showing: the
/// board every five minutes (two when the window has just come back), and the
/// open ticket and its activity every minute. A failure defers the next try
/// five minutes. <see cref="Services.Tickets.ActiveTicketRefreshLoop"/> ticks
/// every minute and asks these rules what is due.
/// </summary>
public static class TicketFreshnessPolicy
{
    public static readonly TimeSpan BoardAge = TimeSpan.FromMinutes(5);
    public static readonly TimeSpan BoardAgeOnActivation = TimeSpan.FromMinutes(2);
    public static readonly TimeSpan BoardAttemptSpacing = TimeSpan.FromMinutes(2);
    public static readonly TimeSpan DetailSpacing = TimeSpan.FromSeconds(60);
    public static readonly TimeSpan RetryAfterFailure = TimeSpan.FromMinutes(5);

    /// <summary>The board is due when nothing is loading, no failure is still holding it off, and it is old enough.</summary>
    public static bool IsBoardDue(DateTime nowUtc, bool activation, bool isLoading, DateTime lastLoadUtc,
        DateTime lastAttemptUtc, DateTime retryNotBeforeUtc) =>
        !isLoading && nowUtc >= retryNotBeforeUtc
        && nowUtc - lastLoadUtc >= (activation ? BoardAgeOnActivation : BoardAge)
        && nowUtc - lastAttemptUtc >= BoardAttemptSpacing;

    /// <summary>The open ticket is due a quiet read a minute after the last try, unless a failure is holding it off.</summary>
    public static bool IsDetailDue(DateTime nowUtc, DateTime lastAttemptUtc, DateTime retryNotBeforeUtc) =>
        nowUtc >= retryNotBeforeUtc && nowUtc - lastAttemptUtc >= DetailSpacing;

    /// <summary>Where a failed read puts the next try.</summary>
    public static DateTime RetryAt(DateTime nowUtc) => nowUtc + RetryAfterFailure;

    /// <summary>The most comments a quiet read looks at, as the feed shows.</summary>
    public const int FeedWindow = 20;

    /// <summary>The most threads a quiet read hydrates in one pass; the rest wait their turn.</summary>
    public const int RepliesPerPass = 2;

    /// <summary>
    /// The visible comments whose replies are worth reading again: those with
    /// replies, when the ticket changed or the reply count differs from what is held.
    /// </summary>
    public static IReadOnlyList<int> RepliesToRefresh(IEnumerable<TdxFeedEntry> visible,
        IReadOnlyDictionary<int, TdxFeedEntry> held, bool ticketChanged) =>
        visible.Where(e => (e.RepliesCount ?? 0) > 0
                && (ticketChanged || !held.TryGetValue(e.Id, out var prior) || prior.ReplyList.Count != e.RepliesCount))
            .Select(e => e.Id).ToList();
}
