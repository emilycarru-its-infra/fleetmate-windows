using System.Text.Json;
using FleetMate.Core.Models.Projects;

namespace FleetMate.Core.Services.Projects;

/// <summary>The signed-in GitHub account, as the host reports it.</summary>
public sealed record GitHubViewer(long Id, string Login);

/// <summary>One reaction on a comment: GitHub's content name (THUMBS_UP), how many people used it, and whether the viewer did.</summary>
public sealed record GitHubReaction(string Content, int Count, bool Mine);

/// <summary>
/// What an issue comment offers: Edit and Delete on the viewer's own comments,
/// and reactions to add or take back. Ownership comes from the host's account
/// id or login, never from a display name, which two people can share.
/// </summary>
public static class GitHubCommentRules
{
    /// <summary>The reactions the add menu offers, as the Mac's: GitHub's content name and the word the menu shows.</summary>
    public static readonly (string Content, string Title)[] Choices =
    {
        ("THUMBS_UP", "Like"), ("HEART", "Heart"), ("HOORAY", "Celebrate"), ("LAUGH", "Laugh"),
    };

    /// <summary>The word for a reaction; the other contents GitHub has show as names too.</summary>
    public static string Title(string content) => content switch
    {
        "THUMBS_UP" => "Like",
        "THUMBS_DOWN" => "Dislike",
        "LAUGH" => "Laugh",
        "HOORAY" => "Celebrate",
        "CONFUSED" => "Confused",
        "HEART" => "Heart",
        "ROCKET" => "Rocket",
        "EYES" => "Eyes",
        _ => content,
    };

    /// <summary>Whether the viewer wrote the comment: the same account id, or, with no ids to compare, the same login.</summary>
    public static bool IsOwn(GitHubComment comment, GitHubViewer? viewer)
    {
        if (viewer == null || comment.User == null) return false;
        if (viewer.Id > 0 && comment.User.Id > 0) return viewer.Id == comment.User.Id;
        return viewer.Login.Length > 0 && string.Equals(viewer.Login, comment.User.Login, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>The reaction list after the viewer adds or takes back one, without a refetch.</summary>
    public static List<GitHubReaction> Apply(IEnumerable<GitHubReaction> reactions, string content, bool add)
    {
        var list = reactions.ToList();
        var index = list.FindIndex(r => r.Content == content);
        var existing = index >= 0 ? list[index] : null;
        if (add == (existing?.Mine == true)) return list;

        var count = (existing?.Count ?? 0) + (add ? 1 : -1);
        if (index >= 0)
        {
            if (count <= 0) list.RemoveAt(index); else list[index] = new GitHubReaction(content, count, add);
        }
        else if (count > 0) list.Add(new GitHubReaction(content, count, add));
        return list;
    }

    /// <summary>
    /// The reactions of every comment on an issue, keyed by the comment's node
    /// id, from the GraphQL answer to <see cref="ReactionsQuery"/>. A group
    /// nobody used is left out.
    /// </summary>
    public static Dictionary<string, List<GitHubReaction>> ParseReactions(JsonElement data)
    {
        var result = new Dictionary<string, List<GitHubReaction>>();
        if (!data.TryGetProperty("repository", out var repository) || repository.ValueKind != JsonValueKind.Object
            || !repository.TryGetProperty("issue", out var issue) || issue.ValueKind != JsonValueKind.Object
            || !issue.TryGetProperty("comments", out var comments) || !comments.TryGetProperty("nodes", out var nodes)
            || nodes.ValueKind != JsonValueKind.Array) return result;

        foreach (var node in nodes.EnumerateArray())
        {
            if (node.ValueKind != JsonValueKind.Object || !node.TryGetProperty("id", out var id) || id.GetString() is not { Length: > 0 } key) continue;
            var list = new List<GitHubReaction>();
            if (node.TryGetProperty("reactionGroups", out var groups) && groups.ValueKind == JsonValueKind.Array)
                foreach (var group in groups.EnumerateArray())
                {
                    var content = group.TryGetProperty("content", out var c) ? c.GetString() : null;
                    var count = group.TryGetProperty("users", out var users) && users.TryGetProperty("totalCount", out var n) && n.TryGetInt32(out var total) ? total : 0;
                    var mine = group.TryGetProperty("viewerHasReacted", out var v) && v.ValueKind == JsonValueKind.True;
                    if (!string.IsNullOrEmpty(content) && count > 0) list.Add(new GitHubReaction(content, count, mine));
                }
            result[key] = list;
        }
        return result;
    }

    public const string ReactionsQuery = @"
        query($owner: String!, $name: String!, $number: Int!) {
            repository(owner: $owner, name: $name) {
                issue(number: $number) {
                    comments(first: 100) {
                        nodes { id reactionGroups { content viewerHasReacted users { totalCount } } }
                    }
                }
            }
        }";
}
