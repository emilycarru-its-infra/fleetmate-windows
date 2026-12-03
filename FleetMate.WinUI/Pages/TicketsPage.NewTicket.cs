using FleetMate.Core.Models.Tickets;
using FleetMate.WinUI.Pages.Tickets;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Serilog;

namespace FleetMate.WinUI.Pages;

/// <summary>
/// New Ticket: the toolbar button opens <see cref="NewTicketDialog"/>, and the
/// ticket it creates goes to the top of the list and opens, as on the Mac.
/// </summary>
public sealed partial class TicketsPage
{
    private async void NewTicket_Click(object sender, RoutedEventArgs e) => await ShowNewTicketAsync();

    private async Task ShowNewTicketAsync()
    {
        if (!ViewModel.IsConfigured) return;
        var me = ViewModel.Me;
        if (me == null && !ViewModel.IsDemo && ViewModel.Tdx is { } tdx)
        {
            try { me = await tdx.GetMeAsync(); }
            catch (Exception ex) { Log.Warning(ex, "[tickets] Could not find the signed-in person for a new ticket"); }
        }

        var model = new NewTicketViewModel(ViewModel.IsDemo ? null : ViewModel.Tdx, me);
        var dialog = new NewTicketDialog(model) { XamlRoot = XamlRoot };
        if (await dialog.ShowAsync() != ContentDialogResult.Primary || model.Created is not { } created) return;

        ViewModel.Insert(created);
        ViewModel.Reveal(created.Id);
        await OpenTicketAsync(created);
        if (ViewModel.Rows.FirstOrDefault(r => r.Id == created.Id) is { } row) TicketList.ScrollIntoView(row);
        ShowAction(NewTicketDraft.CreatedMessage(created.Id, model.FailedAttachments),
            model.FailedAttachments.Count == 0 ? InfoBarSeverity.Success : InfoBarSeverity.Warning, open: true);
    }
}
