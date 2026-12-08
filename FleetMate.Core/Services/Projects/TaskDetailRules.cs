using System.Net;
using System.Text.RegularExpressions;
using FleetMate.Core.Config;
using FleetMate.Core.Models.Projects;

namespace FleetMate.Core.Services.Projects;

/// <summary>
/// Text rules the work item and issue detail share. Azure DevOps stores
/// descriptions and comments as HTML written by other people; the detail
/// shows them as text, never as markup.
/// </summary>
public static class TaskDetailText
{
    /// <summary>
    /// Azure DevOps descriptions and comments arrive as HTML; flatten to
    /// readable text (paragraph and break tags become newlines).
    /// </summary>
    public static string HtmlToText(string? html)
    {
        if (string.IsNullOrEmpty(html) || !html.Contains('<')) return html ?? "";
        var text = Regex.Replace(html, @"<br\s*/?>|</p>|</div>|</li>", "\n", RegexOptions.IgnoreCase);
        text = Regex.Replace(text, "<[^>]+>", "");
        text = WebUtility.HtmlDecode(text);
        return Regex.Replace(text, @"\n{3,}", "\n\n").Trim();
    }

    /// <summary>Plain text from an edit box as the HTML Azure DevOps stores.</summary>
    public static string TextToHtml(string text) =>
        string.Join("<br>", WebUtility.HtmlEncode(text.Trim()).Replace("\r\n", "\n").Split('\n'));

    /// <summary>"@Display Name" becomes the mention anchor Azure DevOps notifies.</summary>
    public static string MentionsToHtml(string html, IEnumerable<DevOpsMember> members)
    {
        foreach (var m in members.OrderByDescending(m => m.DisplayName.Length))
        {
            var plain = "@" + WebUtility.HtmlEncode(m.DisplayName);
            if (!html.Contains(plain, StringComparison.Ordinal)) continue;
            html = html.Replace(plain,
                $"<a href=\"mailto:{WebUtility.HtmlEncode(m.UniqueName)}\" data-vss-mention=\"version:2.0\">@{WebUtility.HtmlEncode(m.DisplayName)}</a>");
        }
        return html;
    }

    /// <summary>"just now", "5m ago", "3h ago", "2d ago": how a comment says when.</summary>
    public static string Relative(DateTime when, DateTime now)
    {
        var span = now - when.ToUniversalTime();
        if (span.TotalMinutes < 1) return "just now";
        if (span.TotalHours < 1) return $"{(int)span.TotalMinutes}m ago";
        if (span.TotalDays < 1) return $"{(int)span.TotalHours}h ago";
        return $"{(int)span.TotalDays}d ago";
    }
}

/// <summary>What the work item header offers: finish, or reopen when it is already finished.</summary>
public sealed record QuickStates(string? Done, string? Reopen, bool IsTerminal);

/// <summary>The work item sidebar's rules, shared by FleetMate.GUI and the WinUI app.</summary>
public static class WorkItemDetailRules
{
    private static readonly string[] TerminalStates = { "closed", "done", "resolved", "completed" };
    private static readonly string[] ActiveStates = { "active", "new", "to do", "doing", "in progress", "open" };

    public static readonly string[] WorkItemTypes = { "Bug", "Task", "User Story", "Feature", "Epic", "Issue" };

    public static readonly string[] PriorityLabels = { "1 – Critical", "2 – High", "3 – Medium", "4 – Low" };

    public static readonly (string Type, string Emoji)[] Reactions =
        { ("like", "👍"), ("dislike", "👎"), ("heart", "❤️"), ("hooray", "🎉"), ("confused", "😕"), ("laugh", "😄") };

    public static string PriorityLabel(int? priority) =>
        priority is >= 1 and <= 4 ? PriorityLabels[priority.Value - 1] : "–";

    /// <summary>The state the Done button sets and the one Reactivate sets, from the type's states.</summary>
    public static QuickStates QuickStatesFor(IReadOnlyList<string> loadedStates, string current)
    {
        var states = loadedStates.Count > 0 ? loadedStates.ToList() : new List<string> { "New", "Active", "Resolved", "Closed" };
        var terminal = states.Where(s => TerminalStates.Contains(s.ToLowerInvariant())).ToList();
        var done = terminal.FirstOrDefault(s => s.Equals("Closed", StringComparison.OrdinalIgnoreCase))
                   ?? terminal.FirstOrDefault(s => s.Equals("Done", StringComparison.OrdinalIgnoreCase)) ?? terminal.FirstOrDefault();
        var active = states.Where(s => ActiveStates.Contains(s.ToLowerInvariant())).ToList();
        var reopen = active.FirstOrDefault(s => s.Equals("Active", StringComparison.OrdinalIgnoreCase))
                     ?? active.FirstOrDefault(s => s.Equals("New", StringComparison.OrdinalIgnoreCase)) ?? active.FirstOrDefault();
        return new QuickStates(done, reopen, TerminalStates.Contains(current.ToLowerInvariant()));
    }

    /// <summary>The org's notification settings page, from a work item URL.</summary>
    public static string NotificationSettingsUrl(string workItemUrl)
    {
        var marker = workItemUrl.IndexOf("/_workitems", StringComparison.OrdinalIgnoreCase);
        var projectRoot = marker > 0 ? workItemUrl[..marker] : workItemUrl;
        var orgRoot = projectRoot[..projectRoot.LastIndexOf('/')];
        return $"{orgRoot}/_usersSettings/notifications";
    }

    /// <summary>
    /// Everything the signed-in user's comments can carry: the identity id,
    /// the account, the display name and the SSO user name.
    /// </summary>
    public static HashSet<string> OwnNames(params string?[] names) =>
        names.Where(n => !string.IsNullOrWhiteSpace(n)).Select(n => n!).ToHashSet(StringComparer.OrdinalIgnoreCase);

    public static bool IsOwnComment(WorkItemDiscussionComment c, IReadOnlySet<string>? me) =>
        me != null && new[] { c.AuthorId, c.AuthorUniqueName, c.Author }.Any(n => n != null && me.Contains(n));

    /// <summary>The reaction list after the signed-in user adds or removes one, without a refetch.</summary>
    public static List<CommentReaction> ApplyReaction(List<CommentReaction> reactions, string type, bool add)
    {
        var list = reactions.ToList();
        var index = list.FindIndex(r => r.Type == type);
        var existing = index >= 0 ? list[index] : null;
        if (add && existing?.Engaged == true) return list;
        if (!add && existing?.Engaged != true) return list;

        var count = (existing?.Count ?? 0) + (add ? 1 : -1);
        var updated = new CommentReaction(type, count, add);
        if (index >= 0)
        {
            if (count <= 0) list.RemoveAt(index); else list[index] = updated;
        }
        else if (count > 0)
        {
            list.Add(updated);
        }
        return list;
    }

    /// <summary>Attachments on the item and in its long text, https only, at most 100.</summary>
    public static List<RecordAttachment> Attachments(WorkItemDetail item, Func<Uri, bool> isAttachmentUrl) =>
        item.Relations.Where(r => r.Kind == WorkItemRelationKind.Attachment)
            .Select(r => new RecordAttachment(r.Name ?? "Attachment", r.Url, r.Url))
            .Concat(new[] { item.Description, item.ReproSteps, item.AcceptanceCriteria }
                .SelectMany(html => RecordAttachments.Discover(html, isAttachmentUrl)))
            .Where(a => Uri.TryCreate(a.Url, UriKind.Absolute, out var uri) && RecordAttachments.IsWeb(uri))
            .DistinctBy(a => new Uri(a.Url).GetLeftPart(UriPartial.Path)).Take(100).ToList();
}

/// <summary>The GitHub issue sidebar's rules.</summary>
public static class IssueDetailRules
{
    private static readonly Regex IssueUrl = new(
        @"^https?://github\.com/(?<owner>[^/]+)/(?<repo>[^/]+)/issues/(?<number>\d+)", RegexOptions.IgnoreCase, TimeSpan.FromMilliseconds(100));

    /// <summary>Owner, repository and number from an issue's web URL; null for pull requests and drafts.</summary>
    public static (string Owner, string Repo, int Number)? ParseIssueUrl(string? url)
    {
        var m = url == null ? null : IssueUrl.Match(url);
        return m is { Success: true } ? (m.Groups["owner"].Value, m.Groups["repo"].Value, int.Parse(m.Groups["number"].Value)) : null;
    }

    /// <summary>The Mac's duplicate: "Duplicate of #n: title", with a back-reference above the body.</summary>
    public static (string Title, string Body) DuplicateOf(int number, string title, string? body) =>
        ($"Duplicate of #{number}: {title}", $"Duplicate of #{number}\n\n{body}");

    /// <summary>A label's hex colour ("d73a4a") as red, green and blue; grey when unreadable.</summary>
    public static (byte R, byte G, byte B) LabelRgb(string? hex)
    {
        var h = (hex ?? "").TrimStart('#');
        return h.Length == 6 && int.TryParse(h, System.Globalization.NumberStyles.HexNumber, null, out var v)
            ? ((byte)(v >> 16), (byte)(v >> 8), (byte)v)
            : ((byte)128, (byte)128, (byte)128);
    }
}

/// <summary>Link to Code's search and artifact rules.</summary>
public static class CodeLinkRules
{
    /// <summary>Title, detail or key containing the query, case-insensitively.</summary>
    public static List<CodeLinkCandidate> Matches(IEnumerable<CodeLinkCandidate> items, string query)
    {
        var q = query.Trim();
        if (q.Length == 0) return items.ToList();
        return items.Where(c =>
            c.Title.Contains(q, StringComparison.OrdinalIgnoreCase)
            || c.Key.Contains(q, StringComparison.OrdinalIgnoreCase)
            || (c.Detail?.Contains(q, StringComparison.OrdinalIgnoreCase) ?? false)).ToList();
    }

    /// <summary>A pasted SHA (or commit URL) that is not in the recent list.</summary>
    public static string? ShaFromQuery(string query)
    {
        var sha = query.Trim();
        var marker = sha.IndexOf("/commit/", StringComparison.OrdinalIgnoreCase);
        if (marker >= 0) sha = sha[(marker + "/commit/".Length)..];
        return sha.Length >= 7 && sha.All(Uri.IsHexDigit) ? sha : null;
    }

    /// <summary>The artifact link and its link name for a picked branch, commit or pull request.</summary>
    public static (string Uri, string Name) Artifact(DevOpsRepository repo, CodeLinkCandidate c) => c.Kind switch
    {
        "commit" => (AzureDevOpsService.CommitArtifactUri(repo.ProjectId, repo.Id, c.Key), "Fixed in Commit"),
        "pr" => (AzureDevOpsService.PullRequestArtifactUri(repo.ProjectId, repo.Id, int.Parse(c.Key)), "Pull Request"),
        _ => (AzureDevOpsService.BranchArtifactUri(repo.ProjectId, repo.Id, c.Key), "Branch"),
    };
}

/// <summary>Attachment downloads that need a service: GitHub's signed asset links.</summary>
public static class IssueAttachments
{
    public static async Task<StagedRecordAttachment> DownloadAsync(GitHubProviderConfig config, string owner, string repo, int number,
        RecordAttachment requested, CancellationToken ct)
    {
        using var service = new GitHubProjectsService(config);
        // Resolve fresh signed asset URLs only after the current account can read the issue.
        var issue = await service.GetIssueDetailAsync(owner, repo, number, ct);
        var current = RecordAttachments.GitHub(issue.Body, issue.BodyHtml, issue.HtmlUrl).FirstOrDefault(a => Matches(a, requested));
        if (current == null)
        {
            var comments = await service.ListIssueCommentsAsync(owner, repo, number, ct);
            current = comments.SelectMany(c => RecordAttachments.GitHub(c.Body, c.BodyHtml, issue.HtmlUrl)).FirstOrDefault(a => Matches(a, requested));
        }
        if (current == null) throw new InvalidOperationException("The attachment is no longer available to the signed-in account.");
        return await service.DownloadRecordAttachmentAsync(current, ct);
    }

    public static bool Matches(RecordAttachment current, RecordAttachment requested) =>
        (current.OriginalUrl == requested.OriginalUrl && Uri.TryCreate(current.OriginalUrl, UriKind.Absolute, out var original)
            && RecordAttachments.IsGitHubAsset(original))
        || new Uri(current.Url).GetLeftPart(UriPartial.Path) == new Uri(requested.Url).GetLeftPart(UriPartial.Path);
}
