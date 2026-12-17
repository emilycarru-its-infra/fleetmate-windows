using FleetMate.Core.Services.Tickets;
using Microsoft.UI.Xaml.Controls;

namespace FleetMate.WinUI.Pages.Tickets;

/// <summary>
/// Add or edit a task as a dialog. Save sends it; when nothing was sent and the
/// tasks on screen are still current, the dialog stays open with the reason, so
/// nothing typed is lost. Anything sent, or uncertain, closes it so the page
/// reloads before anything can be retried. The result is on
/// <see cref="TicketTaskEditorModel.Outcome"/>. It cannot be closed while a
/// save is in flight.
/// </summary>
internal sealed class TicketTaskEditorDialog : ContentDialog
{
    private readonly TicketTaskEditorForm _form;

    public TicketTaskEditorDialog(TicketTaskEditorModel model)
    {
        Model = model;
        _form = new TicketTaskEditorForm(model);
        Title = model.WindowTitle;
        PrimaryButtonText = model.SaveLabel;
        CloseButtonText = "Cancel";
        DefaultButton = ContentDialogButton.Primary;
        Content = new ScrollViewer { Content = _form, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Padding = new Microsoft.UI.Xaml.Thickness(0, 0, 16, 0) };
        // The default dialog is 548 wide; the form's two columns want a little more room.
        Resources["ContentDialogMaxWidth"] = 620d;
        Opened += async (_, _) =>
        {
            _form.FocusTitle();
            await model.LoadPredecessorsAsync();
        };
        model.Changed += () =>
        {
            if (DispatcherQueue.HasThreadAccess) IsPrimaryButtonEnabled = model.CanSave;
            else DispatcherQueue.TryEnqueue(() => IsPrimaryButtonEnabled = model.CanSave);
        };
        PrimaryButtonClick += async (_, args) =>
        {
            var deferral = args.GetDeferral();
            try
            {
                _form.Flush();
                if (!await model.SaveAsync()) args.Cancel = true;
            }
            finally
            {
                deferral.Complete();
            }
        };
        Closing += (_, args) =>
        {
            if (model.IsSaving && args.Result != ContentDialogResult.Primary) args.Cancel = true;
        };
    }

    public TicketTaskEditorModel Model { get; }
}
