using System.Diagnostics;
using FleetMate.Core.Models.Tickets;
using FleetMate.Core.Services.Tickets;
using FleetMate.WinUI.Shell;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Serilog;

namespace FleetMate.WinUI.Pages.Tickets;

/// <summary>
/// The detail's Attachments section. Open goes only to the viewable types
/// (<see cref="TicketAttachments.CanOpen"/>) and only with the downloaded mark
/// in place, so Windows applies the checks it would to a browser download;
/// nothing is ever run. Save asks where, starting in Downloads, and marks the
/// copy as downloaded.
/// </summary>
public sealed partial class TicketAttachmentsPanel : UserControl
{
    public static readonly DependencyProperty DetailProperty = DependencyProperty.Register(
        nameof(Detail), typeof(TicketDetailViewModel), typeof(TicketAttachmentsPanel),
        new PropertyMetadata(null, (d, _) => ((TicketAttachmentsPanel)d).Bindings.Update()));

    public TicketAttachmentsPanel() => InitializeComponent();

    public TicketDetailViewModel? Detail
    {
        get => (TicketDetailViewModel?)GetValue(DetailProperty);
        set => SetValue(DetailProperty, value);
    }

    /// <summary>Open or fold the section.</summary>
    public bool IsExpanded
    {
        get => AttachmentsExpander.IsExpanded;
        set => AttachmentsExpander.IsExpanded = value;
    }

    private async void OpenAttachment_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { Tag: TicketAttachmentItem item } || Detail is not { } detail || !item.CanOpen) return;

        var path = await detail.StageAsync(item);
        if (path == null) return;
        if (TicketAttachmentFiles.OpenRefusal(path, item.Name) is { } refusal)
        {
            detail.Say(refusal, error: true);
            return;
        }

        try
        {
            Process.Start(new ProcessStartInfo(path) { UseShellExecute = true, Verb = "open" });
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "[tickets] Could not open attachment {Name}", item.Name);
            detail.Say($"Could not open {item.Name}: {ex.Message}", error: true);
        }
    }

    private async void SaveAttachment_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { Tag: TicketAttachmentItem item } || Detail is not { } detail) return;
        if (!detail.CanDownload)
        {
            detail.Say("Demo data has no files to download.");
            return;
        }

        var destination = await FilePickers.PickSavePathAsync(
            TicketAttachments.SafeFileName(item.Attachment), TicketAttachmentFiles.SaveExtension(item.Attachment));
        if (destination == null) return;

        var path = await detail.StageAsync(item);
        if (path == null) return;
        try
        {
            TicketAttachmentFiles.SaveCopy(path, destination, App.Services.Config.Tdx?.BaseUrl);
            detail.Say($"Saved {item.Name}");
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "[tickets] Could not save attachment {Name}", item.Name);
            detail.Say($"Could not save {item.Name}: {ex.Message}", error: true);
        }
    }
}
