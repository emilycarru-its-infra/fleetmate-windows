using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace FleetMate.Core.Models.Tickets;

/// <summary>One comment, on any ticket, that notified the signed-in person.</summary>
public sealed class TicketInboxItem
{
    [JsonPropertyName("feedId")] public int FeedId { get; set; }
    [JsonPropertyName("ticketId")] public int TicketId { get; set; }
    [JsonPropertyName("ticketTitle")] public string? TicketTitle { get; set; }
    [JsonPropertyName("author")] public string? Author { get; set; }
    [JsonPropertyName("created")] public DateTime Created { get; set; }
    [JsonPropertyName("body")] public string? Body { get; set; }

    /// <summary>
    /// The comment as TeamDynamix wrote it, for the email under its row. Missing
    /// from items saved before it was kept, and from a comment too large to keep.
    /// </summary>
    [JsonPropertyName("bodyHtml")] public string? BodyHtml { get; set; }
    [JsonPropertyName("notifiedList")] public string? NotifiedList { get; set; }
    [JsonPropertyName("isPrivate")] public bool IsPrivate { get; set; }
}

/// <summary>
/// The inbox as saved for one person: what was found, what was read, and how
/// far the scan got. TDX has no read state, so <see cref="ReadIds"/> is local.
/// </summary>
public sealed class TicketInboxState
{
    [JsonPropertyName("items")] public List<TicketInboxItem> Items { get; set; } = new();
    /// <summary>
    /// Read marks. Saved in their own file, written only by the app window,
    /// so the background helper's saves never overwrite them.
    /// </summary>
    [JsonIgnore] public HashSet<int> ReadIds { get; set; } = new();

    /// <summary>When each comment was explicitly marked unread.</summary>
    [JsonIgnore] public Dictionary<int, DateTime> UnreadMarkedAt { get; set; } = new();

    /// <summary>
    /// When each ticket was last opened. Opening a ticket shows its latest
    /// activity, so it covers every comment up to that moment.
    /// </summary>
    [JsonIgnore] public Dictionary<int, DateTime> TicketOpenedAt { get; set; } = new();

    [JsonIgnore] public TicketInboxReadMarks ReadMarks => new(ReadIds, UnreadMarkedAt, TicketOpenedAt);

    public void ApplyReadMarks(TicketInboxReadMarks marks)
    {
        ReadIds = marks.ReadIds;
        UnreadMarkedAt = marks.UnreadMarkedAt;
        TicketOpenedAt = marks.TicketOpenedAt;
    }

    /// <summary>Start of the last full pass. The next pass searches from ten minutes before it.</summary>
    [JsonPropertyName("scannedThrough")] public DateTime? ScannedThrough { get; set; }

    /// <summary>Each scanned ticket's ModifiedDate, so an unchanged ticket is not read again.</summary>
    [JsonPropertyName("ticketModified")] public Dictionary<int, DateTime> TicketModified { get; set; } = new();

    [JsonIgnore]
    public int UnreadCount => Items.Count(i => !IsRead(i));

    public bool IsRead(int feedId) => ReadIds.Contains(feedId);

    /// <summary>
    /// A later Mark Unread beats an earlier open, and a later open clears it.
    /// A comment newer than the last open stays unread.
    /// </summary>
    public bool IsRead(TicketInboxItem item)
    {
        var hasOpened = TicketOpenedAt.TryGetValue(item.TicketId, out var opened);
        if (UnreadMarkedAt.TryGetValue(item.FeedId, out var unreadAt) && (!hasOpened || unreadAt >= opened))
            return false;
        if (ReadIds.Contains(item.FeedId)) return true;
        return hasOpened && ToUtc(item.Created) <= opened;
    }

    /// <summary>Apply an open to this copy, so the rows update before the write lands.</summary>
    public void MarkTicketOpened(int ticketId, IEnumerable<int> feedIds, DateTime openedUtc)
    {
        foreach (var id in feedIds) ReadIds.Add(id);
        TicketOpenedAt[ticketId] = TicketOpenedAt.TryGetValue(ticketId, out var previous) && previous > openedUtc
            ? previous : openedUtc;
    }

    public void MarkRead(int feedId) => ReadIds.Add(feedId);

    public void MarkAllRead()
    {
        foreach (var item in Items) ReadIds.Add(item.FeedId);
    }

    /// <summary>Replace one ticket's items with what its feed holds now.</summary>
    public void ReplaceTicket(int ticketId, IEnumerable<TicketInboxItem> items)
    {
        Items.RemoveAll(i => i.TicketId == ticketId);
        Items.AddRange(items);
        Items.Sort((a, b) => b.Created.CompareTo(a.Created));
    }

    /// <summary>Drop what has aged out of the window, and read marks for items no longer held.</summary>
    public void Prune(DateTime cutoffUtc)
    {
        Items.RemoveAll(i => ToUtc(i.Created) < cutoffUtc);
        var held = Items.Select(i => i.FeedId).ToHashSet();
        ReadIds.RemoveWhere(id => !held.Contains(id));
        foreach (var stale in TicketModified.Where(kv => ToUtc(kv.Value) < cutoffUtc).Select(kv => kv.Key).ToList())
            TicketModified.Remove(stale);
    }

    internal static DateTime ToUtc(DateTime value) => value.Kind switch
    {
        DateTimeKind.Utc => value,
        DateTimeKind.Local => value.ToUniversalTime(),
        _ => DateTime.SpecifyKind(value, DateTimeKind.Utc),
    };
}

/// <summary>The saved read decisions, with the times that order them.</summary>
public sealed record TicketInboxReadMarks(
    HashSet<int> ReadIds,
    Dictionary<int, DateTime> UnreadMarkedAt,
    Dictionary<int, DateTime> TicketOpenedAt);

/// <summary>Who the inbox is for: the signed-in TDX person.</summary>
public sealed record TicketInboxPerson(Guid Uid, string? FullName, string? Email);

/// <summary>Deciding which feed entries belong in a person's inbox.</summary>
public static class TicketInboxMatch
{
    public static readonly TimeSpan Window = TimeSpan.FromDays(90);

    /// <summary>
    /// Whether a feed entry's NotifiedList names the person. The list is
    /// comma-separated display names, sometimes "Name &lt;email&gt;": a name
    /// matches in full, ignoring case, and an email matches anywhere in an entry.
    /// </summary>
    public static bool NamesPerson(string? notifiedList, TicketInboxPerson person)
    {
        if (string.IsNullOrWhiteSpace(notifiedList)) return false;
        var name = person.FullName?.Trim();
        var email = person.Email?.Trim();

        foreach (var raw in notifiedList.Split([',', ';'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var part = System.Net.WebUtility.HtmlDecode(raw).Trim();
            if (!string.IsNullOrEmpty(email) && part.Contains(email, StringComparison.OrdinalIgnoreCase)) return true;
            if (string.IsNullOrEmpty(name)) continue;
            var display = AngleEmail.Replace(part, "").Trim();
            if (string.Equals(display, name, StringComparison.OrdinalIgnoreCase)) return true;
        }
        return false;
    }

    /// <summary>
    /// The entries of one ticket's feed that belong in the inbox: they notified
    /// the person, the person did not write them, and they are inside the window.
    /// </summary>
    public static List<TicketInboxItem> Select(
        TdxTicket ticket, IEnumerable<TdxFeedEntry> feed, TicketInboxPerson person, DateTime cutoffUtc) =>
        feed
            .Where(e => TicketInboxState.ToUtc(e.CreatedDate) >= cutoffUtc)
            .Where(e => !WrittenBy(e, person))
            .Where(e => NamesPerson(e.NotifiedList, person))
            .Select(e => new TicketInboxItem
            {
                FeedId = e.Id,
                TicketId = ticket.Id,
                TicketTitle = ticket.Title,
                Author = e.CreatedFullName,
                Created = TicketInboxState.ToUtc(e.CreatedDate),
                Body = Plain(e.Body),
                BodyHtml = KeptHtml(e.Body),
                NotifiedList = e.NotifiedList,
                IsPrivate = e.IsPrivate,
            })
            .ToList();

    private static bool WrittenBy(TdxFeedEntry entry, TicketInboxPerson person) =>
        entry.CreatedUid is { } uid && uid != Guid.Empty
            ? uid == person.Uid
            : !string.IsNullOrWhiteSpace(person.FullName)
              && string.Equals(entry.CreatedFullName?.Trim(), person.FullName.Trim(), StringComparison.OrdinalIgnoreCase);

    /// <summary>The largest comment kept as HTML; a longer one shows as plain text under its row.</summary>
    public const int MaxKeptHtml = 64 * 1024;

    private static string? KeptHtml(string? html) =>
        string.IsNullOrWhiteSpace(html) || html.Length > MaxKeptHtml ? null : html;

    /// <summary>Feed HTML as plain text, for a preview line.</summary>
    public static string Plain(string? html)
    {
        if (string.IsNullOrEmpty(html)) return "";
        var text = Regex.Replace(html, @"<br\s*/?>|</p>", "\n", RegexOptions.IgnoreCase);
        text = Regex.Replace(text, "<[^>]+>", "");
        text = System.Net.WebUtility.HtmlDecode(text);
        return Regex.Replace(text, @"\n{3,}", "\n\n").Trim();
    }

    private static readonly Regex AngleEmail = new(@"<[^>]*>", RegexOptions.Compiled);
}

/// <summary>The Inbox button's unread badge.</summary>
public static class TicketInboxBadge
{
    /// <summary>The count on the badge: empty at zero, capped at "99+".</summary>
    public static string Label(int unread) => unread <= 0 ? "" : unread > 99 ? "99+" : unread.ToString(System.Globalization.CultureInfo.InvariantCulture);

    /// <summary>What a screen reader hears after "Inbox".</summary>
    public static string AccessibleValue(int unread) => unread <= 0 ? "No unread" : $"{unread} unread";
}

/// <summary>Which Inbox comments the list shows.</summary>
public static class TicketInboxFilter
{
    /// <summary>
    /// Newest first. With Unread Only, read comments drop out, except the one
    /// just opened (<paramref name="keepFeedId"/>), which stays until the list
    /// is next filtered so a click does not make its row vanish under the pointer.
    /// </summary>
    public static List<TicketInboxItem> Visible(IEnumerable<TicketInboxItem> items, Func<TicketInboxItem, bool> isRead,
        bool unreadOnly, int? keepFeedId = null) =>
        items
            .Where(i => !unreadOnly || !isRead(i) || i.FeedId == keepFeedId)
            .OrderByDescending(i => i.Created)
            .ToList();

    /// <summary>The words for an empty list.</summary>
    public static string EmptyText(bool unreadOnly) =>
        unreadOnly ? "No unread comments." : "No comments have notified you in the last 90 days.";
}
