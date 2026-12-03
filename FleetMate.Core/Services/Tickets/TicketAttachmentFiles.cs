using FleetMate.Core.Models.Tickets;

namespace FleetMate.Core.Services.Tickets;

/// <summary>
/// What may be done with a ticket attachment once it is on disk. A file comes
/// from whoever filed the ticket, so it is opened only with the downloaded mark
/// in place (Windows then applies the checks it would to a browser download),
/// and nothing is ever run.
/// </summary>
public static class TicketAttachmentFiles
{
    /// <summary>Why <paramref name="stagedPath"/> must not be opened, or null when it may be.</summary>
    public static string? OpenRefusal(string stagedPath, string displayName) =>
        MarkOfTheWeb.IsMarked(stagedPath)
            ? null
            : $"{displayName} could not be marked as downloaded, so it was not opened. Save it instead.";

    /// <summary>Copy the staged file to where the person chose and mark it as downloaded from <paramref name="hostUrl"/>.</summary>
    public static void SaveCopy(string stagedPath, string destination, string? hostUrl)
    {
        File.Copy(stagedPath, destination, overwrite: true);
        MarkOfTheWeb.Apply(destination, hostUrl);
    }

    /// <summary>The extension to offer in a save dialog, from the name the file is written under; "." when it has none.</summary>
    public static string SaveExtension(TdxAttachment attachment)
    {
        var name = TicketAttachments.SafeFileName(attachment);
        var dot = name.LastIndexOf('.');
        return dot > 0 && dot < name.Length - 1 ? name[dot..] : ".";
    }
}
