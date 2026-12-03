using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace FleetMate.WinUI.Pages.Tickets;

/// <summary>
/// New Ticket as a dialog. Create Ticket sends it; when TeamDynamix refuses,
/// the dialog stays open with the reason, so nothing typed is lost. The
/// ticket, and any files that did not attach, are on <see cref="ViewModel"/>.
/// </summary>
internal sealed class NewTicketDialog : ContentDialog
{
    private readonly NewTicketForm _form;

    public NewTicketDialog(NewTicketViewModel viewModel)
    {
        ViewModel = viewModel;
        _form = new NewTicketForm(viewModel);
        Title = "New Ticket";
        PrimaryButtonText = "Create Ticket";
        CloseButtonText = "Cancel";
        DefaultButton = ContentDialogButton.Primary;
        Content = _form;
        // The default dialog is 548 wide; the form's two columns want a little more room.
        Resources["ContentDialogMaxWidth"] = 600d;
        Opened += async (_, _) =>
        {
            _form.FocusTitle();
            await viewModel.LoadChoicesAsync();
        };
        viewModel.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(NewTicketViewModel.IsBusy)) IsPrimaryButtonEnabled = !viewModel.IsBusy;
        };
        PrimaryButtonClick += async (_, args) =>
        {
            var deferral = args.GetDeferral();
            try
            {
                if (!await viewModel.CreateAsync()) args.Cancel = true;
            }
            finally
            {
                deferral.Complete();
            }
        };
    }

    public NewTicketViewModel ViewModel { get; }
}
