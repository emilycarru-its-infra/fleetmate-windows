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
}

/// <summary>What the channel list has selected: everything, one team, or one channel.</summary>
public sealed record TeamsScope(string? Team, string? Channel, string Title)
{
    public static TeamsScope All { get; } = new(null, null, "All channels");
}

/// <summary>
/// One row of the channel list. A node with no <see cref="Scope"/> is a group
/// heading ("Pinned channels") that only expands.
/// </summary>
public sealed record TeamsChannelNode(
    string Header,
    TeamsScope? Scope,
    string? ToolTip,
    bool IsExpanded,
    IReadOnlyList<TeamsChannelNode> Children)
{
    public override string ToString() => Header;
}

/// <summary>
/// One line of the channel list, flattened from the tree: a heading or a channel,
/// one level in when it sits under a team or the pinned group.
/// </summary>
public sealed record TeamsChannelRow(TeamsChannelNode Node, int Level, bool InPinned)
{
    public string Header => Node.Header;
    public string? ToolTip => Node.ToolTip;
    public TeamsScope? Scope => Node.Scope;

    /// <summary>The pinned-channels heading only labels the shortcuts below it.</summary>
    public bool IsSelectable => Node.Scope != null;

    /// <summary>A team or the pinned group: a heading with channels under it.</summary>
    public bool IsHeading => Node.Children.Count > 0 || Node.Scope == null;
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
    public const string LoadingThread = "Loading thread…";
    public const string NoChannels = "No channels are available in the search index yet. Refresh to check again.";

    // MARK: - Period and query

    public static TeamsPeriod PeriodFromIndex(int index) => index switch
    {
        1 => TeamsPeriod.Last7Days,
        2 => TeamsPeriod.Last30Days,
        _ => TeamsPeriod.AnyTime,
    };

    public static string PeriodTitle(TeamsPeriod period) => period switch
    {
        TeamsPeriod.Last7Days => "Last 7 days",
        TeamsPeriod.Last30Days => "Last 30 days",
        _ => "Any time",
    };

    /// <summary>The <c>since</c> day for a period (yyyy-MM-dd), or null for any time.</summary>
    public static string? Since(TeamsPeriod period, DateTime today)
    {
        var days = period switch { TeamsPeriod.Last7Days => 7, TeamsPeriod.Last30Days => 30, _ => 0 };
        return days == 0 ? null : today.AddDays(-days).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
    }

    /// <summary>The API query for what the page has chosen; a blank person is left out.</summary>
    public static TeamsSearchQuery BuildQuery(string text, TeamsScope scope, string? person, TeamsPeriod period, DateTime today) =>
        new(text.Trim(), scope.Team, scope.Channel, string.IsNullOrWhiteSpace(person) ? null : person.Trim(),
            Since(period, today), Limit: 100);

    // MARK: - Channel list

    /// <summary>
    /// All channels, then the managed pinned channels, then one node per team
    /// (the default team first, the rest by name) with its channels. The
    /// initial scope is the one already chosen if it is still there, else the
    /// default team on first load, else all channels.
    /// </summary>
    public static TeamsChannelTree BuildChannelTree(IReadOnlyList<TeamsChannel> channels, string? defaultTeam,
        string? defaultChannels, TeamsScope current, bool defaultsApplied)
    {
        var defaultTeamId = defaultTeam?.Trim();
        var nodes = new List<TeamsChannelNode>();
        var all = new TeamsChannelNode("All channels", TeamsScope.All, null, false, Array.Empty<TeamsChannelNode>());
        nodes.Add(all);
        var initial = all;

        var pinned = TeamsChannelScope.Pinned(channels, defaultChannels);
        if (pinned.Count > 0)
            nodes.Add(new TeamsChannelNode("Pinned channels", null, null, true,
                pinned.Select(c => ChannelNode(c, includeTeam: true)).ToList()));

        foreach (var team in channels.GroupBy(c => c.TeamId)
                     .OrderBy(g => g.Key == defaultTeamId ? 0 : 1)
                     .ThenBy(g => g.First().TeamName, StringComparer.CurrentCultureIgnoreCase))
        {
            var name = TeamsText.OneLine(team.First().TeamName);
            var children = team.OrderBy(c => c.ChannelName, StringComparer.CurrentCultureIgnoreCase)
                .Select(c => ChannelNode(c, includeTeam: false)).ToList();
            var node = new TeamsChannelNode(name, new TeamsScope(team.Key, null, name), null, true, children);
            nodes.Add(node);
            if (team.Key == current.Team && current.Channel == null
                || !defaultsApplied && team.Key == defaultTeamId) initial = node;
            if (current.Channel != null)
                foreach (var child in children)
                    if (child.Scope?.Channel == current.Channel) initial = child;
        }
        return new TeamsChannelTree(nodes, initial.Scope ?? TeamsScope.All);
    }

    private static TeamsChannelNode ChannelNode(TeamsChannel channel, bool includeTeam) => new(
        TeamsText.OneLine(includeTeam ? $"{channel.TeamName} › {channel.ChannelName}" : channel.ChannelName),
        new TeamsScope(channel.TeamId, channel.ChannelId, TeamsText.OneLine($"{channel.TeamName} › {channel.ChannelName}")),
        $"{channel.Threads} indexed threads · latest activity {TeamsText.LocalTime(channel.LastActivityAt)}",
        false,
        Array.Empty<TeamsChannelNode>());

    /// <summary>The tree as the lines the list shows, in order.</summary>
    public static IReadOnlyList<TeamsChannelRow> Flatten(IEnumerable<TeamsChannelNode> nodes)
    {
        var rows = new List<TeamsChannelRow>();
        foreach (var node in nodes)
        {
            var pinned = node.Scope == null;
            rows.Add(new TeamsChannelRow(node, 0, false));
            rows.AddRange(node.Children.Select(child => new TeamsChannelRow(child, 1, pinned)));
        }
        return rows;
    }

    /// <summary>The line to show selected for a scope; the pinned shortcuts are never the selected copy.</summary>
    public static TeamsChannelRow? RowFor(IEnumerable<TeamsChannelRow> rows, TeamsScope scope) =>
        rows.FirstOrDefault(r => !r.InPinned && r.Scope == scope);

    /// <summary>The channels a scope covers.</summary>
    public static IReadOnlyList<TeamsChannel> ChannelsIn(IEnumerable<TeamsChannel> channels, TeamsScope scope) =>
        channels.Where(c => scope.Channel != null ? c.ChannelId == scope.Channel : scope.Team == null || c.TeamId == scope.Team).ToList();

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

    public static string ChannelsFailed(Exception ex) => "Couldn't load channels. " + TeamsText.TerminalSafe(ex.Message);

    public static string SearchFailed(Exception ex) => "Search failed. " + TeamsText.TerminalSafe(ex.Message);

    public static string ThreadFailed(Exception ex) => "Couldn't load thread. " + TeamsText.TerminalSafe(ex.Message);

    // MARK: - Threads

    /// <summary>The thread as it is read: subject, then each message with its author, time and attachment names.</summary>
    public static TeamsThreadView Thread(TeamsThread thread) => new(
        string.IsNullOrWhiteSpace(thread.Subject) ? null : TeamsText.TerminalSafe(thread.Subject),
        thread.Messages.Select(m => new TeamsMessageView(
            TeamsText.OneLine(m.AuthorDisplayName ?? "Unknown author"),
            TeamsText.LocalTime(m.CreatedAt),
            TeamsText.TerminalSafe(m.Text),
            m.Attachments.Select(a => TeamsText.OneLine(a.Name)).ToList())).ToList());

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

public sealed record TeamsMessageView(string Author, string Time, string Text, IReadOnlyList<string> Attachments);

public sealed record TeamsThreadView(string? Subject, IReadOnlyList<TeamsMessageView> Messages)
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
