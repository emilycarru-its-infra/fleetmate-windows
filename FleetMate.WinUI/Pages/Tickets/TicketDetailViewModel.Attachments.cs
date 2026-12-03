using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using FleetMate.Core.Models.Tickets;
using Serilog;

namespace FleetMate.WinUI.Pages.Tickets;

/// <summary>
/// The open ticket's Attachments, newest first, as on the Mac: each file can
/// be saved, and the ones that only display (images, documents, text) can be
/// opened. Files that could run are save-only, because an attachment comes
/// from whoever filed the ticket (<see cref="TicketAttachments.CanOpen"/>).
/// </summary>
public sealed partial class TicketDetailViewModel
{
    private int? _attachmentsTicketId;
    private bool _attachmentBusy;

    public ObservableCollection<TicketAttachmentItem> Attachments { get; } = new();

    public bool HasAttachments => Attachments.Count > 0;

    [ObservableProperty]
    public partial string AttachmentsHeader { get; private set; } = TicketAttachmentList.Header(0);

    [ObservableProperty]
    public partial string AttachmentsSpokenHeader { get; private set; } = TicketAttachmentList.SpokenHeader(0);

    partial void OnTicketChanged(TdxTicket? value)
    {
        if (value == null)
        {
            ShowAttachments(null);
            return;
        }
        // An update that does not carry the files (a saved edit) leaves the list as it was.
        if (value.Attachments == null && _attachmentsTicketId == value.Id) return;
        ShowAttachments(value);
    }

    private void ShowAttachments(TdxTicket? ticket)
    {
        _attachmentsTicketId = ticket?.Id;
        Attachments.Clear();
        if (ticket != null)
            foreach (var row in TicketAttachmentList.Rows(ticket)) Attachments.Add(row);
        AttachmentsHeader = TicketAttachmentList.Header(Attachments.Count);
        AttachmentsSpokenHeader = TicketAttachmentList.SpokenHeader(Attachments.Count);
        OnPropertyChanged(nameof(HasAttachments));
    }

    /// <summary>Read the ticket again so the list shows what a comment just uploaded.</summary>
    private async Task RefreshAttachmentsAsync(int ticketId)
    {
        if (_reader is not { } reader) return;
        try
        {
            var fresh = await reader.Ticket(ticketId);
            if (fresh != null && Ticket?.Id == ticketId) ShowAttachments(fresh);
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "[tickets] Could not refresh attachments for {Id}", ticketId);
        }
    }

    /// <summary>Tell the person something about an attachment, as every other edit does.</summary>
    public void Say(string message, bool error = false) => Report(message, error);

    /// <summary>Whether there is a service to download from; demo data has no files.</summary>
    public bool CanDownload => _service != null;

    /// <summary>
    /// Download once into a temporary file; null after saying why. One at a
    /// time: a second click while one downloads does nothing.
    /// </summary>
    public async Task<string?> StageAsync(TicketAttachmentItem item)
    {
        if (_service is not { } service)
        {
            Report("Demo data has no files to download.");
            return null;
        }
        if (_attachmentBusy) return null;
        _attachmentBusy = true;
        try
        {
            var path = await service.StageAttachmentAsync(item.Attachment);
            if (path == null) Report($"Could not download {item.Name}.", error: true);
            return path;
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "[tickets] Could not download attachment {Name}", item.Name);
            Report($"Could not download {item.Name}: {ex.Message}", error: true);
            return null;
        }
        finally
        {
            _attachmentBusy = false;
        }
    }
}
