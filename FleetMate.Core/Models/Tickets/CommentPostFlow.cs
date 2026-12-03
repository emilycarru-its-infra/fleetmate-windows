namespace FleetMate.Core.Models.Tickets;

/// <summary>How a post with files went: what to tell the person, and what is left to do.</summary>
public sealed record CommentPostOutcome(
    bool Attempted, string? Message, bool IsError, bool CommentPosted, int Attached,
    IReadOnlyList<PendingCommentAttachment> Landed)
{
    public static CommentPostOutcome Nothing { get; } = new(false, null, false, false, 0, Array.Empty<PendingCommentAttachment>());
}

/// <summary>
/// The order a comment with files goes up in. TeamDynamix cannot attach a file
/// to one comment, so the files go to the ticket first. If any fails the text
/// is not posted, and posting again retries only the files that did not land.
/// A comment with files and no text just attaches them.
/// </summary>
public static class CommentPostFlow
{
    public static async Task<CommentPostOutcome> RunAsync(
        IReadOnlyList<PendingCommentAttachment> files,
        bool hasText,
        Func<PendingCommentAttachment, Task> upload,
        Func<int, Task<string>> postComment,
        Action<string>? progress = null,
        Action<IReadOnlyList<PendingCommentAttachment>>? landed = null)
    {
        if (!hasText && files.Count == 0) return CommentPostOutcome.Nothing;

        var attached = files.Count;
        var left = files;
        if (files.Count > 0)
        {
            progress?.Invoke(files.Count == 1 ? $"Uploading {files[0].Name}…" : $"Uploading {files.Count} files…");
            var failed = await CommentAttachments.UploadAllAsync(files, upload);
            left = files.Where(f => failed.All(x => x.File != f)).ToList();
            if (left.Count > 0) landed?.Invoke(left);
            if (failed.Count > 0)
                return new(true, CommentAttachments.FailureMessage(failed, hasText), true, false, left.Count, left);
        }

        if (!hasText) return new(true, AttachedMessage(attached), false, false, attached, left);

        progress?.Invoke("Adding comment…");
        var message = await postComment(attached);
        return new(true, message, false, true, attached, left);
    }

    public static string AttachedMessage(int count) =>
        count == 1 ? "Attached 1 file to the ticket" : $"Attached {count} files to the ticket";
}
