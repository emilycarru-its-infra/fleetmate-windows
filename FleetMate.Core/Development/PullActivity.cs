using System.Text.RegularExpressions;
using FleetMate.Core.Models.Projects;

namespace FleetMate.Core.Development;

/// <summary>
/// The host's own notes on a pull request (pushes, votes, reviewer and status
/// changes), as opposed to what people wrote. A push note says nothing the
/// commit list does not, and a busy branch leaves dozens of them, so those are
/// dropped. The rest are folded so each distinct note shows once, with how many
/// times it happened. A person's comment is never touched, whatever its words.
/// </summary>
public static partial class PullActivity
{
    /// <summary>One distinct system note and how often it appeared.</summary>
    public sealed record Entry(string Author, string Text, int Count, DateTime? Date)
    {
        /// <summary>The line shown: the note, led by who it is about when the note does not say, with a "×n" repeat count.</summary>
        public string Label
        {
            get
            {
                var line = Author.Length > 0 && Author != "unknown" && !Text.Contains(Author, StringComparison.OrdinalIgnoreCase)
                    ? $"{Author} {Text}"
                    : Text;
                return Count > 1 ? $"{line} (×{Count})" : line;
            }
        }
    }

    /// <summary>Thread kinds that only restate the commit list; never shown.</summary>
    private static readonly HashSet<string> HiddenThreadTypes = new(StringComparer.OrdinalIgnoreCase) { "RefUpdate" };

    /// <summary>Whether an Azure DevOps system thread of this kind is a push note.</summary>
    public static bool IsHiddenThreadType(string? threadType) =>
        threadType != null && HiddenThreadTypes.Contains(threadType.Trim());

    /// <summary>
    /// Whether one comment is a push note to hide. Only a system comment can
    /// be: one in a RefUpdate thread, or one whose text is the push sentence.
    /// </summary>
    public static bool IsPushNote(PullRequestComment comment) =>
        comment.IsSystem && (IsHiddenThreadType(comment.ThreadType) || IsRefUpdateText(comment.Body));

    /// <summary>Whether a system note's text is a push note: "The reference refs/heads/branch was updated."</summary>
    public static bool IsRefUpdateText(string? text) => RefUpdate().IsMatch(PlainText(text));

    /// <summary>Text with any HTML tags removed and runs of space collapsed; Azure DevOps sends some system notes as HTML.</summary>
    public static string PlainText(string? text) =>
        string.IsNullOrEmpty(text) ? "" : Whitespace().Replace(Tags().Replace(text, ""), " ").Trim();

    /// <summary>The system notes among <paramref name="comments"/>, push notes dropped, each distinct note once with its count, newest first.</summary>
    public static List<Entry> Entries(IEnumerable<PullRequestComment> comments)
    {
        var order = new List<(string Author, string Text)>();
        var found = new Dictionary<(string, string), Entry>();
        foreach (var comment in comments)
        {
            if (!comment.IsSystem || IsPushNote(comment)) continue;
            var text = PlainText(comment.Body);
            if (text.Length == 0) continue;

            var key = (comment.AuthorName, text);
            if (found.TryGetValue(key, out var entry))
            {
                found[key] = entry with
                {
                    Count = entry.Count + 1,
                    Date = comment.Date > entry.Date ? comment.Date : entry.Date,
                };
            }
            else
            {
                order.Add(key);
                found[key] = new Entry(comment.AuthorName, text, 1, comment.Date);
            }
        }

        return order.Select((key, index) => (Entry: found[key], Index: index))
            .OrderByDescending(x => x.Entry.Date ?? DateTime.MinValue)
            .ThenBy(x => x.Index)
            .Select(x => x.Entry)
            .ToList();
    }

    /// <summary>What people wrote: every comment that is not a system note.</summary>
    public static List<PullRequestComment> Conversation(IEnumerable<PullRequestComment> comments) =>
        comments.Where(c => !c.IsSystem).ToList();

    [GeneratedRegex("<[^>]+>")]
    private static partial Regex Tags();

    [GeneratedRegex(@"\s+")]
    private static partial Regex Whitespace();

    [GeneratedRegex(@"^The reference refs/\S+ was updated\.?$", RegexOptions.IgnoreCase)]
    private static partial Regex RefUpdate();
}
