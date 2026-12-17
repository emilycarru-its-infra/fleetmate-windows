using System.Globalization;
using System.Text;
using FleetMate.Core.Services.Teams;

namespace FleetMate.Core.Teams;

/// <summary>The search window the period picker offers.</summary>
public enum TeamsPeriod
{
    AnyTime,
    Last7Days,
    Last30Days,
    Last90Days,
    LastYear,
}

/// <summary>What a scope shows: channels' threads, the followed channels' posts, or the saved library.</summary>
public enum TeamsScopeKind
{
    Channels,
    Following,
    Saved,
    Collection,
}

/// <summary>
/// What the channel list has selected: everything, one team, or one channel; or else the posts of the
/// followed channels, the saved threads, or one collection of them.
/// </summary>
public sealed record TeamsScope(string? Team, string? Channel, string Title, TeamsScopeKind Kind = TeamsScopeKind.Channels, string? Collection = null)
{
    public static TeamsScope All { get; } = new(null, null, "All Channels");

    public static TeamsScope Following { get; } = new(null, null, "Following", TeamsScopeKind.Following);

    public static TeamsScope Saved { get; } = new(null, null, "Saved Threads", TeamsScopeKind.Saved);

    public static TeamsScope ForCollection(string name) => new(null, null, name, TeamsScopeKind.Collection, name);

    /// <summary>The saved threads or one collection of them: nothing here comes from the service.</summary>
    public bool IsLibrary => Kind is TeamsScopeKind.Saved or TeamsScopeKind.Collection;

    /// <summary>A team or one channel, whose recent threads can be browsed.</summary>
    public bool IsBrowsable => Kind == TeamsScopeKind.Channels && (Team != null || Channel != null);
}

/// <summary>
/// The follows and saved threads the channel list shows: which channels are followed, how many threads are
/// saved (of channels the person can still reach) and the collections they sit in.
/// </summary>
public sealed record TeamsLibrarySummary(IReadOnlySet<string> Followed, int Saved, IReadOnlyList<string> Collections)
{
    public static TeamsLibrarySummary Empty { get; } = new(new HashSet<string>(), 0, Array.Empty<string>());
}

/// <summary>
/// One row of the channel list. A node with no <see cref="Scope"/> is a group heading ("Following") that
/// only labels what is under it. <see cref="ChannelId"/> is set on a channel, which can be followed.
/// <see cref="IsShortcut"/> marks a second copy of a channel (under Following or Preloaded) that is never
/// the one shown selected.
/// </summary>
public sealed record TeamsChannelNode(
    string Header,
    TeamsScope? Scope,
    string? ToolTip,
    bool IsExpanded,
    IReadOnlyList<TeamsChannelNode> Children,
    string? ChannelId = null,
    bool IsFollowed = false,
    bool IsShortcut = false)
{
    public override string ToString() => Header;
}

/// <summary>One line of the channel list, flattened from the tree: a heading or an item, indented by its depth.</summary>
public sealed record TeamsChannelRow(TeamsChannelNode Node, int Level)
{
    public string Header => Node.Header;
    public string? ToolTip => Node.ToolTip;
    public TeamsScope? Scope => Node.Scope;

    /// <summary>A shortcut copy of a channel; its own line under its team is the selected one.</summary>
    public bool InPinned => Node.IsShortcut;

    /// <summary>A group heading only labels the lines below it.</summary>
    public bool IsSelectable => Node.Scope != null;

    /// <summary>A section or team: a heading with lines under it.</summary>
    public bool IsHeading => Node.Children.Count > 0 || Node.Scope == null;

    /// <summary>The channel this line stands for, which can be followed or unfollowed.</summary>
    public string? ChannelId => Node.ChannelId;

    public bool CanFollow => Node.ChannelId != null;

    public string FollowLabel => Node.IsFollowed ? "Unfollow Channel" : "Follow Channel";

    /// <summary>What a screen reader says for the line.</summary>
    public string AutomationName => Node.ChannelId != null && Node.IsFollowed ? Header + ", followed" : Header;
}

/// <summary>The channel list and the scope it opens on.</summary>
public sealed record TeamsChannelTree(IReadOnlyList<TeamsChannelNode> Nodes, TeamsScope Initial);

/// <summary>
/// The Teams tab's wording and decisions, which the WPF and WinUI pages both
/// draw. Everything it shows came from other people's posts, so names and
/// text pass through <see cref="TeamsText"/> before they are displayed.
/// </summary>
public static class TeamsPresentation
{
    public const string NotConfigured =
        "Teams search needs a connection. Ask your administrator to configure the Teams search service.";

    public const string LoadingChannels = "Loading channels…";
    public const string SearchGuidance = "Search message text, then read the matching threads here.";
    public const string Searching = "Searching…";
    public const string LoadingPosts = "Loading posts…";
    public const string LoadingThread = "Loading thread…";
    public const string NoChannels = "No channels are available in the search index yet. Refresh to check again.";
    public const string FollowGuidance =
        "Follow your channels: choose a channel on the left and use Follow. Its posts appear here with the other channels you follow, newest activity first.";
    public const string IndexRefreshed = "The channel index refreshed. Showing the latest posts from the first page.";
    public const string BrowsingUnavailable = "Channel browsing is not available on this service yet. You can still search this channel.";
    public const string NoSavedThreads = "No saved threads. Use Save Thread on a post or conversation, and give it a name and a collection.";
    public const string NoSavedMatches = "No saved thread matches this filter.";
    public const string DefaultCollection = "Saved threads";

    // MARK: - Period and query

    public static TeamsPeriod PeriodFromIndex(int index) => index switch
    {
        1 => TeamsPeriod.Last7Days,
        2 => TeamsPeriod.Last30Days,
        3 => TeamsPeriod.Last90Days,
        4 => TeamsPeriod.LastYear,
        _ => TeamsPeriod.AnyTime,
    };

    public static string PeriodTitle(TeamsPeriod period) => period switch
    {
        TeamsPeriod.Last7Days => "Last 7 days",
        TeamsPeriod.Last30Days => "Last 30 days",
        TeamsPeriod.Last90Days => "Last 90 days",
        TeamsPeriod.LastYear => "Last year",
        _ => "Any time",
    };

    /// <summary>The <c>since</c> day for a period (yyyy-MM-dd), or null for any time.</summary>
    public static string? Since(TeamsPeriod period, DateTime today)
    {
        var days = period switch
        {
            TeamsPeriod.Last7Days => 7,
            TeamsPeriod.Last30Days => 30,
            TeamsPeriod.Last90Days => 90,
            TeamsPeriod.LastYear => 365,
            _ => 0,
        };
        return days == 0 ? null : today.AddDays(-days).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
    }

    /// <summary>The API query for what the page has chosen; a blank person is left out.</summary>
    public static TeamsSearchQuery BuildQuery(string text, TeamsScope scope, string? person, TeamsPeriod period, DateTime today) =>
        new(text.Trim(), scope.Team, scope.Channel, string.IsNullOrWhiteSpace(person) ? null : person.Trim(),
            Since(period, today), Limit: 100);

    // MARK: - Channel list

    /// <summary>
    /// All Channels; Following (all followed posts, then the followed channels); Your Library (saved threads
    /// and their collections); Preloaded, the managed pinned channels, when there are any; then Teams, one
    /// heading per team (the default team first, the rest by name) with its Recent Team Posts and channels.
    /// The initial scope is the one already chosen if it is still there, else the default team on first load,
    /// else all channels.
    /// </summary>
    public static TeamsChannelTree BuildChannelTree(IReadOnlyList<TeamsChannel> channels, string? defaultTeam,
        string? defaultChannels, TeamsScope current, bool defaultsApplied, TeamsLibrarySummary? library = null)
    {
        library ??= TeamsLibrarySummary.Empty;
        var defaultTeamId = defaultTeam?.Trim();
        var all = new TeamsChannelNode("All Channels", TeamsScope.All, null, false, Array.Empty<TeamsChannelNode>());
        var nodes = new List<TeamsChannelNode> { all };
        var initial = all.Scope!;

        TeamsChannelNode Channel(TeamsChannel c, bool includeTeam, bool shortcut) => ChannelNode(c, includeTeam, library.Followed.Contains(c.ChannelId), shortcut);
        TeamsChannelNode Leaf(string header, TeamsScope scope, string? tip = null) => new(header, scope, tip, false, Array.Empty<TeamsChannelNode>());

        var followed = channels.Where(c => library.Followed.Contains(c.ChannelId))
            .OrderBy(c => c.TeamName, StringComparer.CurrentCultureIgnoreCase)
            .ThenBy(c => c.ChannelName, StringComparer.CurrentCultureIgnoreCase)
            .Select(c => Channel(c, includeTeam: true, shortcut: true)).ToList();
        followed.Insert(0, Leaf($"All Followed Posts ({library.Followed.Count})", TeamsScope.Following));
        nodes.Add(new TeamsChannelNode("Following", null, null, true, followed));

        var libraryNodes = new List<TeamsChannelNode> { Leaf($"Saved Threads ({library.Saved})", TeamsScope.Saved) };
        libraryNodes.AddRange(library.Collections.Select(name => Leaf(TeamsText.OneLine(name), TeamsScope.ForCollection(name))));
        nodes.Add(new TeamsChannelNode("Your Library", null, null, true, libraryNodes));
        if (current.Kind == TeamsScopeKind.Following) initial = TeamsScope.Following;
        else if (current.Kind == TeamsScopeKind.Saved) initial = TeamsScope.Saved;
        else if (current.Kind == TeamsScopeKind.Collection)
            initial = library.Collections.Contains(current.Collection ?? "") ? current : TeamsScope.Saved;

        var pinned = TeamsChannelScope.Pinned(channels, defaultChannels);
        if (pinned.Count > 0)
            nodes.Add(new TeamsChannelNode("Preloaded", null, null, true,
                pinned.Select(c => Channel(c, includeTeam: true, shortcut: true)).ToList()));

        var teams = new List<TeamsChannelNode>();
        foreach (var team in channels.GroupBy(c => c.TeamId)
                     .OrderBy(g => g.Key == defaultTeamId ? 0 : 1)
                     .ThenBy(g => g.First().TeamName, StringComparer.CurrentCultureIgnoreCase))
        {
            var name = TeamsText.OneLine(team.First().TeamName);
            var recent = Leaf("Recent Team Posts", new TeamsScope(team.Key, null, name));
            var children = new List<TeamsChannelNode> { recent };
            children.AddRange(team.OrderBy(c => c.ChannelName, StringComparer.CurrentCultureIgnoreCase)
                .Select(c => Channel(c, includeTeam: false, shortcut: false)));
            teams.Add(new TeamsChannelNode(name, null, null, true, children));
            if (current.Kind == TeamsScopeKind.Channels && team.Key == current.Team && current.Channel == null
                || current.Kind == TeamsScopeKind.Channels && current.Team == null && current.Channel == null
                   && !defaultsApplied && team.Key == defaultTeamId) initial = recent.Scope!;
            if (current.Kind == TeamsScopeKind.Channels && current.Channel != null)
                foreach (var child in children)
                    if (child.Scope?.Channel == current.Channel) initial = child.Scope!;
        }
        nodes.Add(new TeamsChannelNode("Teams", null, null, true, teams));
        return new TeamsChannelTree(nodes, initial);
    }

    private static TeamsChannelNode ChannelNode(TeamsChannel channel, bool includeTeam, bool followed, bool shortcut) => new(
        TeamsText.OneLine(includeTeam ? $"{channel.TeamName} › {channel.ChannelName}" : channel.ChannelName),
        new TeamsScope(channel.TeamId, channel.ChannelId, TeamsText.OneLine($"{channel.TeamName} › {channel.ChannelName}")),
        $"{channel.Threads} indexed threads · latest activity {TeamsText.LocalTime(channel.LastActivityAt)}",
        false,
        Array.Empty<TeamsChannelNode>(),
        channel.ChannelId, followed, shortcut);

    /// <summary>The tree as the lines the list shows, in order.</summary>
    public static IReadOnlyList<TeamsChannelRow> Flatten(IEnumerable<TeamsChannelNode> nodes)
    {
        var rows = new List<TeamsChannelRow>();
        void Add(TeamsChannelNode node, int level)
        {
            rows.Add(new TeamsChannelRow(node, level));
            foreach (var child in node.Children) Add(child, level + 1);
        }
        foreach (var node in nodes) Add(node, 0);
        return rows;
    }

    /// <summary>The line to show selected for a scope; a shortcut copy of a channel is never the selected one.</summary>
    public static TeamsChannelRow? RowFor(IEnumerable<TeamsChannelRow> rows, TeamsScope scope) =>
        rows.FirstOrDefault(r => !r.InPinned && r.Scope == scope);

    /// <summary>The channels a scope covers.</summary>
    public static IReadOnlyList<TeamsChannel> ChannelsIn(IEnumerable<TeamsChannel> channels, TeamsScope scope) =>
        scope.Kind != TeamsScopeKind.Channels
            ? Array.Empty<TeamsChannel>()
            : channels.Where(c => scope.Channel != null ? c.ChannelId == scope.Channel : scope.Team == null || c.TeamId == scope.Team).ToList();

    /// <summary>What the opening view says about a scope; null when it holds no indexed channel.</summary>
    public static string? ScopeSummary(IEnumerable<TeamsChannel> channels, TeamsScope scope)
    {
        var inScope = ChannelsIn(channels, scope);
        if (inScope.Count == 0) return null;
        var latest = inScope.Select(c => TeamsText.Parse(c.LastActivityAt)).Where(d => d.HasValue).Max();
        return $"{inScope.Count} indexed channels · {inScope.Sum(c => c.Threads)} threads"
            + (latest.HasValue ? $" · latest activity {latest.Value.ToLocalTime():g}" : "")
            + ". Search to find a conversation in this scope.";
    }

    // MARK: - Results

    public static string SearchStatus(TeamsSearchResponse response) =>
        response.Total == 0
            ? "No matching threads. Try different words or a wider scope."
            : $"{response.Total} matching threads"
              + (response.Total > response.Results.Count ? $" · showing the first {response.Results.Count}" : "")
              + (response.AsOf == null ? "" : $" · index as of {TeamsText.LocalTime(response.AsOf)}");

    /// <summary>What a page of browsed or followed threads says: how many there are, how many show, and the index's age.</summary>
    public static string BrowseStatus(TeamsBrowseResponse page, int shown, int? followedChannels = null) =>
        $"{page.Total} {(page.Total == 1 ? "thread" : "threads")}"
        + (shown < page.Total ? $" · showing {shown}" : "")
        + (followedChannels is { } n ? $" · newest activity first · {n} followed {(n == 1 ? "channel" : "channels")}" : "")
        + (page.AsOf == null ? "" : $" · index as of {TeamsText.LocalTime(page.AsOf)}");

    public static string SavedStatus(int shown, bool filtered) =>
        shown > 0 ? $"{shown} saved {(shown == 1 ? "thread" : "threads")}" : filtered ? NoSavedMatches : NoSavedThreads;

    public static string LibraryFailed(Exception ex) => TeamsText.TerminalSafe(ex.Message);

    public static string ChannelsFailed(Exception ex) => "Couldn't load channels. " + TeamsText.TerminalSafe(ex.Message);

    public static string SearchFailed(Exception ex) => "Search failed. " + TeamsText.TerminalSafe(ex.Message);

    public static string ThreadFailed(Exception ex) => "Couldn't load thread. " + TeamsText.TerminalSafe(ex.Message);

    // MARK: - Threads

    /// <summary>
    /// The thread as it is read: subject, then each message with its author, time, an Edited marker and attachment
    /// names, plus the text each Copy command puts on the clipboard (links only where <see cref="TeamsLinkPolicy"/> allows).
    /// </summary>
    public static TeamsThreadView Thread(TeamsThread thread, string? extraHosts = null)
    {
        var hosts = TeamsLinkPolicy.Hosts(extraHosts);
        return new TeamsThreadView(
            string.IsNullOrWhiteSpace(thread.Subject) ? null : TeamsText.TerminalSafe(thread.Subject),
            thread.Messages.Select(m => new TeamsMessageView(
                TeamsText.OneLine(m.AuthorDisplayName ?? "Unknown author"),
                TeamsText.LocalTime(m.CreatedAt),
                TeamsText.TerminalSafe(m.Text),
                m.Attachments.Select(a => TeamsText.OneLine(a.Name)).ToList(),
                !string.IsNullOrWhiteSpace(m.EditedAt),
                TeamsThreadCopy.Message(m, hosts),
                TeamsThreadCopy.Message(m, hosts, markdown: true),
                TeamsLinkPolicy.SafeUri(m.WebUrl, hosts)?.AbsoluteUri)).ToList(),
            TeamsThreadCopy.Thread(thread, hosts),
            TeamsThreadCopy.Thread(thread, hosts, markdown: true));
    }

    /// <summary>The allowed link for a hit's message, or null; see <see cref="TeamsLinkPolicy"/>.</summary>
    public static Uri? SafeLink(string? webUrl, string? extraHosts) =>
        TeamsLinkPolicy.SafeUri(webUrl, TeamsLinkPolicy.Hosts(extraHosts));

    // MARK: - Layout

    /// <summary>Below this width the open thread replaces the results rather than sitting beside them.</summary>
    public const double SplitMinWidth = 820;

    public static TeamsPaneMode PaneMode(double contentWidth, bool hasThread) =>
        !hasThread ? TeamsPaneMode.ResultsOnly
        : contentWidth >= SplitMinWidth ? TeamsPaneMode.Split
        : TeamsPaneMode.ThreadOnly;
}

public enum TeamsPaneMode
{
    ResultsOnly,
    Split,
    ThreadOnly,
}

/// <summary>One hit in the results list.</summary>
public sealed record TeamsResultRow(TeamsSearchHit Hit)
{
    public string Title => TeamsText.OneLine(string.IsNullOrWhiteSpace(Hit.Subject) ? Hit.Snippet : Hit.Subject);
    public string Location => TeamsText.OneLine($"{Hit.TeamName} › {Hit.ChannelName}");
    public string Snippet => TeamsText.TerminalSafe(Hit.Snippet);
    public string Activity => $"{Hit.ReplyCount} {(Hit.ReplyCount == 1 ? "reply" : "replies")} · {TeamsText.LocalTime(Hit.LastActivityAt)}";

    /// <summary>What a screen reader says for the row.</summary>
    public string AutomationName => $"{Title}, {Location}, {Activity}";
}

/// <summary>One message as shown. <see cref="Link"/> is the message's own link when it is allowed, else null.</summary>
public sealed record TeamsMessageView(string Author, string Time, string Text, IReadOnlyList<string> Attachments,
    bool Edited = false, string CopyText = "", string CopyMarkdown = "", string? Link = null)
{
    public bool HasLink => Link != null;

    /// <summary>What a screen reader says for the message, before its text.</summary>
    public string AutomationName => Edited ? $"{Author}, {Time}, edited" : $"{Author}, {Time}";
}

/// <summary>A saved thread in the library list.</summary>
public sealed record TeamsSavedRow(TeamsBookmark Bookmark)
{
    public string Title => TeamsText.OneLine(Bookmark.Title);
    public string Location => TeamsText.OneLine($"{Bookmark.TeamName} › {Bookmark.ChannelName}");
    public string Collection => Bookmark.Collection.Length == 0 ? TeamsPresentation.DefaultCollection : TeamsText.OneLine(Bookmark.Collection);
    public string AutomationName => $"{Title}, {Location}, {Collection}";
}

public sealed record TeamsThreadView(string? Subject, IReadOnlyList<TeamsMessageView> Messages, string CopyText = "", string CopyMarkdown = "")
{
    /// <summary>The same text the WPF page shows in its read-only box.</summary>
    public string PlainText()
    {
        var text = new StringBuilder();
        if (!string.IsNullOrWhiteSpace(Subject)) text.AppendLine(Subject).AppendLine();
        foreach (var message in Messages)
        {
            text.AppendLine($"{message.Author} · {message.Time}");
            text.AppendLine(message.Text);
            foreach (var attachment in message.Attachments) text.AppendLine("Attachment: " + attachment);
            text.AppendLine();
        }
        return text.ToString();
    }
}
