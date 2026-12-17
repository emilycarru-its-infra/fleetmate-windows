using FleetMate.Core.Services.Teams;

namespace FleetMate.Core.Teams;

/// <summary>
/// What the Teams tab reads from the channel-message index: the channel
/// directory, a search, a team's or channel's recent threads, the followed
/// channels' threads together, and one thread. The tab depends on this rather than
/// on <see cref="TeamsSearchService"/> so a page can run against fictional
/// data in demo mode and the whole flow can run in tests against a fake.
/// </summary>
public interface ITeamsIndex
{
    /// <summary>The API address and scope are both set.</summary>
    bool IsConfigured { get; }

    Task<TeamsChannelsResponse> GetChannelsAsync(CancellationToken ct);

    Task<TeamsSearchResponse> SearchAsync(TeamsSearchQuery query, CancellationToken ct);

    Task<TeamsThread> GetThreadAsync(string threadId, string channelId, CancellationToken ct);

    /// <summary>A team's or channel's recent threads, a page at a time.</summary>
    Task<TeamsBrowseResponse> BrowseAsync(string? team, string? channel, string? author, string? since,
        int limit, int offset, CancellationToken ct);

    /// <summary>The recent threads of the followed channels together, optionally narrowed by text.</summary>
    Task<TeamsBrowseResponse> FollowedFeedAsync(IReadOnlyCollection<string> channels, string? query, string? author,
        string? since, int limit, int offset, CancellationToken ct);

    /// <summary>The name of this person's local library file; see <see cref="TeamsLibraryScope"/>.</summary>
    Task<string> AccountKeyAsync(CancellationToken ct);

    /// <summary>Let the next request bind to whichever account is signed in then; called when channels are reloaded on purpose.</summary>
    void ForgetAccount();
}

/// <summary>The live index: <see cref="TeamsSearchService"/> behind <see cref="ITeamsIndex"/>.</summary>
public sealed class TeamsServiceIndex : ITeamsIndex, IDisposable
{
    private readonly TeamsSearchService _service;

    public TeamsServiceIndex(TeamsSearchService service) => _service = service;

    public bool IsConfigured => _service.IsConfigured;

    public async Task<TeamsChannelsResponse> GetChannelsAsync(CancellationToken ct) =>
        (await _service.GetChannelsAsync(ct)).Value;

    public async Task<TeamsSearchResponse> SearchAsync(TeamsSearchQuery query, CancellationToken ct) =>
        (await _service.SearchAsync(query, ct)).Value;

    public async Task<TeamsThread> GetThreadAsync(string threadId, string channelId, CancellationToken ct) =>
        (await _service.GetThreadAsync(threadId, channelId, ct)).Value;

    public async Task<TeamsBrowseResponse> BrowseAsync(string? team, string? channel, string? author, string? since,
        int limit, int offset, CancellationToken ct) =>
        (await _service.BrowseAsync(team, channel, author, since, null, limit, offset, ct)).Value;

    public async Task<TeamsBrowseResponse> FollowedFeedAsync(IReadOnlyCollection<string> channels, string? query,
        string? author, string? since, int limit, int offset, CancellationToken ct) =>
        (await _service.FollowedFeedAsync(channels, query, author, since, null, limit, offset, ct)).Value;

    public Task<string> AccountKeyAsync(CancellationToken ct) => _service.AccountKeyAsync(ct);

    public void ForgetAccount() => _service.ForgetAccount();

    public void Dispose() => _service.Dispose();
}
