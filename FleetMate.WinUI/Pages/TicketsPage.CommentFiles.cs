using FleetMate.Core.Models.Tickets;
using FleetMate.WinUI.Shell;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Serilog;
using Windows.ApplicationModel.DataTransfer;
using Windows.Graphics.Imaging;
using Windows.Storage;

namespace FleetMate.WinUI.Pages;

/// <summary>
/// Files for a comment: the Attach… button, files dropped on the composer, and
/// Ctrl+V of copied files or of an image with no text. Text pastes as text. The
/// files wait on the draft and go up with Post (<see cref="CommentPostFlow"/>).
/// </summary>
public sealed partial class TicketsPage
{
    // The text box handles its own drops, so file drops are taken even when it
    // marked them handled; text drops still reach it.
    private void AttachComposeInput()
    {
        ComposePanel.AllowDrop = true;
        ComposePanel.AddHandler(DragOverEvent, new DragEventHandler(Compose_DragOver), handledEventsToo: true);
        ComposePanel.AddHandler(DropEvent, new DragEventHandler(Compose_Drop), handledEventsToo: true);
    }

    private async void AttachFiles_Click(object sender, RoutedEventArgs e) =>
        Detail.AttachCommentFiles(await FilePickers.PickFilesAsync());

    private void Compose_DragOver(object sender, DragEventArgs e)
    {
        if (!e.DataView.Contains(StandardDataFormats.StorageItems)) return;
        e.AcceptedOperation = DataPackageOperation.Copy;
        e.DragUIOverride.Caption = "Attach to the ticket";
        e.Handled = true;
    }

    private async void Compose_Drop(object sender, DragEventArgs e)
    {
        if (!e.DataView.Contains(StandardDataFormats.StorageItems)) return;
        e.Handled = true;
        var deferral = e.GetDeferral();
        try
        {
            var items = await e.DataView.GetStorageItemsAsync();
            Detail.AttachCommentFiles(items.OfType<StorageFile>().Select(f => f.Path));
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "[tickets] Could not read the dropped files");
            ShowAction($"Could not attach the dropped files: {ex.Message}", InfoBarSeverity.Warning);
        }
        finally
        {
            deferral.Complete();
        }
    }

    private async void CommentBox_Paste(object sender, TextControlPasteEventArgs e)
    {
        try
        {
            var data = Clipboard.GetContent();
            if (data.Contains(StandardDataFormats.StorageItems))
            {
                e.Handled = true;
                var items = await data.GetStorageItemsAsync();
                Detail.AttachCommentFiles(items.OfType<StorageFile>().Select(f => f.Path));
            }
            else if (data.Contains(StandardDataFormats.Bitmap) && !data.Contains(StandardDataFormats.Text))
            {
                e.Handled = true;
                if (await SavePastedImageAsync(data) is { } path) Detail.AttachCommentFiles(new[] { path });
            }
        }
        catch (Exception ex)
        {
            // The clipboard is shared with every app and can be locked or hold
            // data that will not decode; a failed paste must not lose the draft.
            Log.Warning(ex, "[tickets] Could not paste into the comment");
            ShowAction($"Could not paste: {ex.Message}", InfoBarSeverity.Warning);
        }
    }

    /// <summary>Write a pasted image to its own temporary folder as a PNG, named like a screenshot.</summary>
    private static async Task<string?> SavePastedImageAsync(DataPackageView data)
    {
        var reference = await data.GetBitmapAsync();
        using var source = await reference.OpenReadAsync();
        var decoder = await BitmapDecoder.CreateAsync(source);
        using var bitmap = await decoder.GetSoftwareBitmapAsync(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Straight);

        var folder = Path.Combine(Path.GetTempPath(), "FleetMate-Pasted", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        var path = Path.Combine(folder, CommentAttachments.PastedImageName(DateTime.Now));
        await using (var file = File.Create(path))
        using (var target = file.AsRandomAccessStream())
        {
            var encoder = await BitmapEncoder.CreateAsync(BitmapEncoder.PngEncoderId, target);
            encoder.SetSoftwareBitmap(bitmap);
            await encoder.FlushAsync();
        }
        return path;
    }
}
