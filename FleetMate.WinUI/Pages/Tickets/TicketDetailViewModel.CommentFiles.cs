using System.Collections.ObjectModel;
using FleetMate.Core.Models.Tickets;

namespace FleetMate.WinUI.Pages.Tickets;

/// <summary>
/// Files attached from the comment composer. TDX cannot link a file to one
/// feed entry, so on Post every file is uploaded to the ticket first and the
/// comment is posted once all of them have landed
/// (<see cref="CommentPostFlow"/>). Pending files are kept with the draft, per
/// ticket, as the text is.
/// </summary>
public sealed partial class TicketDetailViewModel
{
    private readonly Dictionary<int, List<PendingCommentAttachment>> _fileDrafts = new();

    public ObservableCollection<PendingCommentAttachment> CommentFiles { get; } = new();

    public bool HasCommentFiles => CommentFiles.Count > 0;

    /// <summary>Add the files picked, dropped or pasted; returns how many were new. The composer opens to show them.</summary>
    public int AttachCommentFiles(IEnumerable<string> paths)
    {
        if (Ticket == null) return 0;
        var draft = CommentFiles.ToList();
        if (CommentAttachments.Add(draft, paths) == 0) return 0;
        var added = draft.Skip(CommentFiles.Count).ToList();
        foreach (var file in added) CommentFiles.Add(file);
        IsComposeOpen = true;
        return added.Count;
    }

    public void RemoveCommentFile(PendingCommentAttachment file) => CommentFiles.Remove(file);

    private void RemoveCommentFiles(IEnumerable<PendingCommentAttachment> landed)
    {
        foreach (var file in landed) CommentFiles.Remove(file);
    }

    private void StashCommentFiles(int ticketId)
    {
        if (CommentFiles.Count == 0) _fileDrafts.Remove(ticketId);
        else _fileDrafts[ticketId] = CommentFiles.ToList();
    }

    private void RestoreCommentFiles(int? ticketId)
    {
        CommentFiles.Clear();
        if (ticketId is { } id && _fileDrafts.GetValueOrDefault(id) is { } files)
            foreach (var file in files) CommentFiles.Add(file);
    }
}
