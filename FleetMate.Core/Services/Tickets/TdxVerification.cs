using System.Text.Json;
using FleetMate.Core.Models.Tickets;

namespace FleetMate.Core.Services.Tickets;

/// <summary>The lists the verify command reads.</summary>
public enum TdxVerifyList { Statuses, Types, Priorities, Forms, Sources, Accounts, Groups, Services, People }

/// <summary>One verified call: a name, the request it makes, whether it worked and what came back.</summary>
public sealed record TdxVerifyCheck(string Name, string Call, bool Passed, string Detail);

/// <summary>A ticket as the checks read it.</summary>
public sealed record TdxVerifyTicket(int Id, int? ParentId, IReadOnlyList<TdxVerifyAttachment> Attachments);

public sealed record TdxVerifyAttachment(Guid Id, string Name);

/// <summary>
/// The TeamDynamix calls the ticket pages make, as the verify command needs
/// them. Each throws when the service refuses the call, so a broken endpoint
/// fails its check instead of passing as an empty answer.
/// </summary>
public interface ITdxVerifyApi
{
    int AppId { get; }
    Task<IReadOnlyList<int>> SearchTicketIdsAsync(int max, CancellationToken ct);
    Task<TdxVerifyTicket> GetTicketAsync(int id, CancellationToken ct);
    Task<(int Count, int Threaded, int? FirstEntryId)> GetFeedAsync(int ticketId, CancellationToken ct);
    Task<int?> DownloadAttachmentAsync(Guid id, CancellationToken ct);
    Task<int> GetFeedEntryAsync(int entryId, CancellationToken ct);
    Task<int> CountListAsync(TdxVerifyList list, CancellationToken ct);
    Task ResaveTitleAsync(int ticketId, CancellationToken ct);
    Task<int> AddPrivateCommentAsync(int ticketId, string text, CancellationToken ct);
    Task<int> ReplyAsync(int entryId, string text, CancellationToken ct);
    Task DeleteReplyAsync(int entryId, int replyId, CancellationToken ct);
}

/// <summary>Exercises every TeamDynamix call the Tickets page makes, against the real service.</summary>
public static class TdxVerification
{
    public const string Comment = "FleetMate API verification - safe to ignore.";
    public const string Reply = "FleetMate API verification reply - safe to ignore.";

    public static async Task<List<TdxVerifyCheck>> RunReadChecksAsync(ITdxVerifyApi api, int? ticket, CancellationToken ct = default)
    {
        var checks = new List<TdxVerifyCheck>();
        var sample = ticket;
        var app = api.AppId;

        await Check(checks, "Search tickets", $"POST /api/{app}/tickets/search", async () =>
        {
            var ids = await api.SearchTicketIdsAsync(5, ct);
            sample ??= ids.Count > 0 ? ids[0] : null;
            return $"{ids.Count} returned";
        });

        if (sample is { } id)
        {
            await Check(checks, "Get ticket", $"GET /api/{app}/tickets/{id}", async () =>
            {
                var t = await api.GetTicketAsync(id, ct);
                return $"#{t.Id}" + (t.ParentId is { } parent ? $" parent #{parent}" : " no parent");
            });

            await Check(checks, "Get ticket feed", $"GET /api/{app}/tickets/{id}/feed", async () =>
            {
                var feed = await api.GetFeedAsync(id, ct);
                return $"{feed.Count} entries, {feed.Threaded} threaded";
            });

            await Check(checks, "Attachments", "GET /api/attachments/{id}/content", async () =>
            {
                var t = await api.GetTicketAsync(id, ct);
                if (t.Attachments.Count == 0) return "ticket has no attachments - pass --ticket for one that does";
                var first = t.Attachments[0];
                // Decoding the list is not enough; the bytes have to arrive too.
                var bytes = await api.DownloadAttachmentAsync(first.Id, ct);
                if (bytes is not > 0) throw new InvalidOperationException($"{first.Name} returned no content");
                return $"{t.Attachments.Count} listed, downloaded {first.Name} ({bytes} bytes)";
            });

            await Check(checks, "Get feed entry", "GET /api/feed/{id}", async () =>
            {
                var feed = await api.GetFeedAsync(id, ct);
                if (feed.FirstEntryId is not { } entryId) return "no feed entries to read";
                return $"entry {await api.GetFeedEntryAsync(entryId, ct)}";
            });
        }
        else
        {
            checks.Add(new("Get ticket", $"GET /api/{app}/tickets/{{id}}", false, "no ticket available - pass --ticket <id>"));
        }

        await ListCheck(checks, api, "Statuses", $"GET /api/{app}/tickets/statuses", TdxVerifyList.Statuses, "statuses", ct);
        await ListCheck(checks, api, "Types", $"GET /api/{app}/tickets/types", TdxVerifyList.Types, "types", ct);
        await ListCheck(checks, api, "Priorities", $"GET /api/{app}/tickets/priorities", TdxVerifyList.Priorities, "priorities", ct);
        await ListCheck(checks, api, "Forms", $"GET /api/{app}/tickets/forms", TdxVerifyList.Forms, "forms", ct);
        await ListCheck(checks, api, "Sources", $"GET /api/{app}/tickets/sources", TdxVerifyList.Sources, "sources", ct);
        await ListCheck(checks, api, "Accounts", "POST /api/accounts/search", TdxVerifyList.Accounts, "accounts", ct);
        await ListCheck(checks, api, "Groups", "POST /api/groups/search", TdxVerifyList.Groups, "groups", ct);
        await ListCheck(checks, api, "Services", "GET /api/services", TdxVerifyList.Services, "services", ct);
        await ListCheck(checks, api, "People lookup", "GET /api/people/lookup", TdxVerifyList.People, "matches", ct);
        return checks;
    }

    /// <summary>
    /// The write paths, against one ticket: re-save its title, post a private comment, reply to it, delete
    /// that reply. A reply goes under the comment just posted, never anyone else's.
    /// </summary>
    public static async Task RunWriteChecksAsync(ITdxVerifyApi api, int ticketId, List<TdxVerifyCheck> checks, CancellationToken ct = default)
    {
        var app = api.AppId;
        await Check(checks, "Update ticket", $"PATCH /api/{app}/tickets/{ticketId}", async () =>
        {
            // Writing the title back unchanged still proves the patch body parses, without altering the ticket.
            await api.ResaveTitleAsync(ticketId, ct);
            return "title round-tripped";
        });

        int? commentId = null;
        await Check(checks, "Add comment", $"POST /api/{app}/tickets/{ticketId}/feed", async () =>
        {
            commentId = await api.AddPrivateCommentAsync(ticketId, Comment, ct);
            return $"feed entry {commentId}";
        });
        if (commentId is not { } comment) return;

        int? replyId = null;
        await Check(checks, "Reply in thread", $"POST /api/feed/{comment}/replies", async () =>
        {
            var id = await api.ReplyAsync(comment, Reply, ct);
            if (id <= 0) throw new InvalidOperationException("no reply ID returned");
            replyId = id;
            return $"reply {id}";
        });
        if (replyId is not { } reply) return;

        await Check(checks, "Delete reply", $"DELETE /api/feed/{comment}/replies/{reply}", async () =>
        {
            await api.DeleteReplyAsync(comment, reply, ct);
            return $"reply {reply} deleted";
        });
    }

    public static string WriteWarning(int ticketId) =>
        $"Write checks will modify ticket #{ticketId} on the live service desk:\n" +
        "  \u2022 re-save its title (same value, but this records an edit in its history)\n" +
        "  \u2022 post a private comment, reply to it, then delete that reply";

    /// <summary>The checks as a JSON array of objects with the keys call, detail, name and passed.</summary>
    public static string ToJson(IEnumerable<TdxVerifyCheck> checks) =>
        JsonSerializer.Serialize(
            checks.Select(c => new SortedDictionary<string, object>
            {
                ["call"] = c.Call, ["detail"] = c.Detail, ["name"] = c.Name, ["passed"] = c.Passed,
            }),
            new JsonSerializerOptions { WriteIndented = true });

    public static int Failures(IEnumerable<TdxVerifyCheck> checks) => checks.Count(c => !c.Passed);

    public static string Summary(IReadOnlyCollection<TdxVerifyCheck> checks) =>
        $"{checks.Count - Failures(checks)}/{checks.Count} checks passed";

    private static Task ListCheck(List<TdxVerifyCheck> checks, ITdxVerifyApi api, string name, string call, TdxVerifyList list, string noun, CancellationToken ct) =>
        Check(checks, name, call, async () => $"{await api.CountListAsync(list, ct)} {noun}");

    private static async Task Check(List<TdxVerifyCheck> checks, string name, string call, Func<Task<string>> body)
    {
        try
        {
            checks.Add(new(name, call, true, await body()));
        }
        catch (Exception ex)
        {
            checks.Add(new(name, call, false, ex.Message));
        }
    }
}

/// <summary>The verify checks over a real <see cref="TdxService"/>.</summary>
public sealed class TdxVerifyApi(TdxService service, TdxConfig config) : ITdxVerifyApi
{
    public int AppId => config.TicketingAppId ?? config.AppId;

    public async Task<IReadOnlyList<int>> SearchTicketIdsAsync(int max, CancellationToken ct) =>
        (await service.SearchTicketsOrThrowAsync(new TicketSearchRequest { MaxResults = max }, ct)).Take(max).Select(t => t.Id).ToList();

    public async Task<TdxVerifyTicket> GetTicketAsync(int id, CancellationToken ct)
    {
        var t = await service.GetTicketOrThrowAsync(id, ct);
        return new TdxVerifyTicket(t.Id, t.ParentId,
            (t.Attachments ?? new()).Select(a => new TdxVerifyAttachment(a.Id, a.Name ?? a.Id.ToString())).ToList());
    }

    public async Task<(int Count, int Threaded, int? FirstEntryId)> GetFeedAsync(int ticketId, CancellationToken ct)
    {
        var feed = await service.GetTicketFeedOrThrowAsync(ticketId, ct);
        return (feed.Count, feed.Count(e => (e.RepliesCount ?? 0) > 0 || e.ReplyList.Count > 0), feed.Count > 0 ? feed[0].Id : null);
    }

    public async Task<int?> DownloadAttachmentAsync(Guid id, CancellationToken ct) =>
        (await service.DownloadAttachmentAsync(id, ct))?.Length;

    public async Task<int> GetFeedEntryAsync(int entryId, CancellationToken ct) =>
        (await service.GetFeedEntryOrThrowAsync(entryId, ct)).Id;

    public Task<int> CountListAsync(TdxVerifyList list, CancellationToken ct) => service.CountListOrThrowAsync(list, ct);

    public async Task ResaveTitleAsync(int ticketId, CancellationToken ct)
    {
        var existing = await service.GetTicketOrThrowAsync(ticketId, ct);
        _ = await service.UpdateTicketAsync(ticketId, new Dictionary<string, object?> { ["Title"] = existing.Title })
            ?? throw new InvalidOperationException("no ticket returned");
    }

    public async Task<int> AddPrivateCommentAsync(int ticketId, string text, CancellationToken ct) =>
        (await service.AddCommentAsync(ticketId, text, isPrivate: true))?.Id
        ?? throw new InvalidOperationException("no feed entry returned");

    public async Task<int> ReplyAsync(int entryId, string text, CancellationToken ct) =>
        (await service.ReplyToFeedEntryAsync(entryId, text))?.Id ?? 0;

    public Task DeleteReplyAsync(int entryId, int replyId, CancellationToken ct) =>
        service.DeleteFeedReplyAsync(entryId, replyId);
}
