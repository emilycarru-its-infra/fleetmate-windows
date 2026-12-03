using FleetMate.Core.Models.Tickets;
using FleetMate.WinUI.Shell;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace FleetMate.WinUI.Pages.Tickets;

/// <summary>The New Ticket fields; <see cref="NewTicketDialog"/> hosts them, and so does the QA capture.</summary>
public sealed partial class NewTicketForm : UserControl
{
    public NewTicketForm(NewTicketViewModel viewModel)
    {
        ViewModel = viewModel;
        InitializeComponent();
        RequestorSearch.Describe("Search people by name or email", "NewTicketRequestorSearch");
        RequestorSearch.PickPrompt = "Pick the requestor.";
        RequestorSearch.ResultsMaxHeight = 120;
        RequestorSearch.Search = ViewModel.SearchPeopleAsync;
        ResponsibleSearch.Describe("Search people by name or email", "NewTicketResponsibleSearch");
        ResponsibleSearch.PickPrompt = "Pick the responsible.";
        ResponsibleSearch.ResultsMaxHeight = 120;
        ResponsibleSearch.Search = ViewModel.SearchPeopleAsync;
    }

    public NewTicketViewModel ViewModel { get; }

    public void FocusTitle() => TitleBox.Focus(FocusState.Programmatic);

    private void Requestor_PersonPicked(object? sender, TdxPerson person)
    {
        ViewModel.PickRequestor(person);
        RequestorSearch.Reset();
    }

    private void Responsible_PersonPicked(object? sender, TdxPerson person)
    {
        ViewModel.PickResponsible(person);
        ResponsibleSearch.Reset();
    }

    private async void AddFiles_Click(object sender, RoutedEventArgs e) => ViewModel.AddFiles(await FilePickers.PickFilesAsync());

    private void RemoveFile_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: NewTicketFile file }) ViewModel.RemoveFile(file);
    }
}
