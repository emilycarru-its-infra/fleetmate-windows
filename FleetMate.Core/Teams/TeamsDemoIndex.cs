using FleetMate.Core.Services.Teams;

namespace FleetMate.Core.Teams;

/// <summary>
/// Demo mode's Teams index: a made-up set of teams, channels, people and
/// conversations, answered from memory. Nothing is configured, signed in or
/// sent anywhere. Every name and message here is invented.
/// </summary>
public sealed class TeamsDemoIndex : ITeamsIndex
{
    private sealed record Seed(string Id, string Channel, string Subject, string[] Posts, string[] People, int HoursAgo);

    private static readonly (string TeamId, string TeamName, (string Id, string Name, string Kind)[] Channels)[] Teams =
    {
        ("team-ops", "Studio Operations", new[] { ("ch-help", "Help Desk", "standard"), ("ch-labs", "Lab Equipment", "standard"), ("ch-gen", "General", "standard") }),
        ("team-media", "Media Arts Faculty", new[] { ("ch-render", "Render Farm", "standard"), ("ch-sched", "Room Scheduling", "standard") }),
        ("team-lib", "Library Services", new[] { ("ch-loans", "Equipment Loans", "standard") }),
    };

    private static readonly Seed[] Threads =
    {
        new("t1", "ch-help", "Printer queue stuck in the print studio",
            new[] { "The large-format printer queue has been stuck since this morning. Jobs show as sending but nothing prints.",
                    "Restarting the print spooler on the studio workstation cleared it for me. Worth checking the driver version too.",
                    "Confirmed. The driver was one release behind. I have updated it on all six machines in the room." },
            new[] { "Avery Quinn", "Jordan Blake", "Riley Chen" }, 5),
        new("t2", "ch-labs", "Projector bulbs for the animation lab",
            new[] { "Two projectors in the animation lab are dim. Does anyone know how many spare bulbs we have?",
                    "There are three in the cage on the second shelf. I will log the swap in the equipment sheet." },
            new[] { "Morgan Hale", "Casey Ortiz" }, 30),
        new("t3", "ch-help", "Password reset steps for students",
            new[] { "Reminder that students can reset their own password from the self-service page. Please point them there first.",
                    "Thanks. I added the link to the front desk checklist.",
                    "One note: accounts locked after five attempts still need a desk visit." },
            new[] { "Devon Park", "Riley Chen", "Avery Quinn" }, 52),
        new("t4", "ch-render", "Render queue priorities this week",
            new[] { "Final-year projects take priority on the render farm until Friday. Course work can wait for the weekend.",
                    "Understood. I will move my batch to the overnight slot.",
                    "Please keep jobs under twelve hours so the queue stays fair." },
            new[] { "Jordan Blake", "Morgan Hale", "Casey Ortiz" }, 90),
        new("t5", "ch-sched", "Room booking conflict in the sound suite",
            new[] { "Two classes are booked into the sound suite on Thursday afternoon. Can one of them move?",
                    "The workshop can move to the second studio. I will update the calendar." },
            new[] { "Riley Chen", "Devon Park" }, 120),
        new("t6", "ch-loans", "Camera kit returns after the long weekend",
            new[] { "Eight camera kits are still out. Reminder emails go out tomorrow morning.",
                    "Two came back already. I checked them in and charged the batteries.",
                    "Thanks. Three more are due Monday." },
            new[] { "Avery Quinn", "Casey Ortiz", "Morgan Hale" }, 200),
        new("t7", "ch-gen", "Network maintenance window on Sunday",
            new[] { "Planned network maintenance on Sunday between 6 and 8 in the morning. Expect short outages in the studios.",
                    "Noted. I will post a notice on the lab doors." },
            new[] { "Jordan Blake", "Devon Park" }, 400),
    };

    private readonly DateTimeOffset _now;

    /// <param name="now">The moment the conversations are dated from; each is some hours before it, so a period filter always has something to find.</param>
    public TeamsDemoIndex(DateTimeOffset? now = null) =>
        _now = now ?? new DateTimeOffset(DateTime.UtcNow.Ticks / TimeSpan.TicksPerMinute * TimeSpan.TicksPerMinute, TimeSpan.Zero);

    public bool IsConfigured => true;

    public Task<TeamsChannelsResponse> GetChannelsAsync(CancellationToken ct)
    {
        var channels = Teams.SelectMany(t => t.Channels.Select(c =>
        {
            var threads = Threads.Where(x => x.Channel == c.Id).ToList();
            DateTimeOffset? latest = threads.Count == 0 ? null : threads.Max(LastActivity);
            return new TeamsChannel(t.TeamId, t.TeamName, c.Id, c.Name, c.Kind, threads.Count * 12, latest?.ToString("o"));
        })).ToList();
        return Task.FromResult(new TeamsChannelsResponse(_now.ToString("o"), channels));
    }

    public Task<TeamsSearchResponse> SearchAsync(TeamsSearchQuery query, CancellationToken ct)
    {
        var words = query.Text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        var hits = Threads
            .Where(t => query.Channel == null || t.Channel == query.Channel)
            .Where(t => query.Team == null || TeamOf(t.Channel).TeamId == query.Team)
            .Where(t => string.IsNullOrWhiteSpace(query.Author)
                        || t.People.Any(p => p.Contains(query.Author, StringComparison.OrdinalIgnoreCase)))
            .Where(t => query.Since == null || LastActivity(t) >= DateTimeOffset.Parse(query.Since + "T00:00:00Z"))
            .Where(t => words.All(w => t.Subject.Contains(w, StringComparison.OrdinalIgnoreCase)
                                       || t.Posts.Any(p => p.Contains(w, StringComparison.OrdinalIgnoreCase))))
            .OrderByDescending(LastActivity)
            .Take(query.Limit ?? 100)
            .Select(Hit)
            .ToList();
        return Task.FromResult(new TeamsSearchResponse(query.Text, _now.ToString("o"), hits.Count, hits));
    }

    public Task<TeamsThread> GetThreadAsync(string threadId, string channelId, CancellationToken ct)
    {
        var seed = Threads.FirstOrDefault(t => t.Id == threadId && t.Channel == channelId);
        if (seed == null) return Task.FromException<TeamsThread>(TeamsSearchException.ForStatus(404, ""));
        var (team, channel) = Names(seed.Channel);
        var started = Started(seed);
        var messages = seed.Posts.Select((text, i) => new TeamsMessage(
            $"{seed.Id}-m{i}", i == 0 ? null : $"{seed.Id}-m0", seed.People[i % seed.People.Length],
            started.AddMinutes(i * 25).ToString("o"), null, text,
            i == 0 && seed.Id == "t1" ? new[] { new TeamsAttachment("print-queue-screenshot.png", null) } : Array.Empty<TeamsAttachment>(),
            null)).ToList();
        return Task.FromResult(new TeamsThread(seed.Id, TeamOf(seed.Channel).TeamId, team, seed.Channel, channel,
            seed.Subject, WebUrl(seed), messages));
    }

    public Task<TeamsBrowseResponse> BrowseAsync(string? team, string? channel, string? author, string? since,
        int limit, int offset, CancellationToken ct) =>
        Task.FromResult(Page(Filter(team, channel, null, author, since, null), limit, offset));

    public Task<TeamsBrowseResponse> FollowedFeedAsync(IReadOnlyCollection<string> channels, string? query,
        string? author, string? since, int limit, int offset, CancellationToken ct) =>
        Task.FromResult(Page(Filter(null, null, channels, author, since, query), limit, offset));

    public Task<string> AccountKeyAsync(CancellationToken ct) => Task.FromResult(new string('0', 64));

    public void ForgetAccount() { }

    /// <summary>
    /// The saved threads and follows demo mode starts with, kept in memory: a saved thread in a collection
    /// and two followed channels, so the library sections and the followed feed show something.
    /// </summary>
    public ITeamsLibraryStore CreateLibrary()
    {
        var saved = Threads.Where(t => t.Id is "t1" or "t4").Select(seed =>
            TeamsBookmark.From(Hit(seed), seed.Id == "t1" ? "Print queue fix" : "Render priorities", seed.Id == "t1" ? "Print studio" : "", Started(seed)));
        return new InMemoryTeamsLibraryStore(saved, new[] { "ch-help", "ch-render" });
    }

    private List<Seed> Filter(string? team, string? channel, IReadOnlyCollection<string>? channels, string? author,
        string? since, string? text)
    {
        var words = (text ?? "").Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        return Threads
            .Where(t => channel == null || t.Channel == channel)
            .Where(t => team == null || TeamOf(t.Channel).TeamId == team)
            .Where(t => channels == null || channels.Contains(t.Channel))
            .Where(t => string.IsNullOrWhiteSpace(author) || t.People.Any(p => p.Contains(author, StringComparison.OrdinalIgnoreCase)))
            .Where(t => since == null || LastActivity(t) >= DateTimeOffset.Parse(since + "T00:00:00Z"))
            .Where(t => words.All(w => t.Subject.Contains(w, StringComparison.OrdinalIgnoreCase)
                                       || t.Posts.Any(p => p.Contains(w, StringComparison.OrdinalIgnoreCase))))
            .OrderByDescending(LastActivity)
            .ToList();
    }

    private TeamsBrowseResponse Page(List<Seed> matches, int limit, int offset)
    {
        var page = matches.Skip(offset).Take(limit).Select(Hit).ToList();
        var next = offset + page.Count;
        return new TeamsBrowseResponse(_now.ToString("o"), "demo", matches.Count, page, next < matches.Count ? next : null);
    }

    private DateTimeOffset Started(Seed seed) => _now.AddHours(-seed.HoursAgo);

    private DateTimeOffset LastActivity(Seed seed) => Started(seed).AddMinutes((seed.Posts.Length - 1) * 25);

    private static (string TeamId, string TeamName) TeamOf(string channelId)
    {
        var team = Teams.First(t => t.Channels.Any(c => c.Id == channelId));
        return (team.TeamId, team.TeamName);
    }

    private static (string Team, string Channel) Names(string channelId)
    {
        var team = Teams.First(t => t.Channels.Any(c => c.Id == channelId));
        return (team.TeamName, team.Channels.First(c => c.Id == channelId).Name);
    }

    private static string WebUrl(Seed seed) => $"https://teams.microsoft.com/l/message/{seed.Channel}/{seed.Id}";

    private TeamsSearchHit Hit(Seed seed)
    {
        var (team, channel) = Names(seed.Channel);
        return new TeamsSearchHit(seed.Id, TeamOf(seed.Channel).TeamId, team, seed.Channel, channel, seed.Subject,
            seed.Posts[0], seed.People[0], Started(seed).ToString("o"), LastActivity(seed).ToString("o"), seed.Posts.Length - 1,
            seed.People, 1.0, WebUrl(seed));
    }
}
