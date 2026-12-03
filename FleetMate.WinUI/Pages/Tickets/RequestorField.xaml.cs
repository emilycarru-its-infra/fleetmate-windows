using FleetMate.Core.Models.Tickets;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace FleetMate.WinUI.Pages.Tickets;

/// <summary>The detail's Requestor value, with a flyout that picks a new requestor.</summary>
public sealed partial class RequestorField : UserControl
{
    public static readonly DependencyProperty DetailProperty = DependencyProperty.Register(
        nameof(Detail), typeof(TicketDetailViewModel), typeof(RequestorField),
        new PropertyMetadata(null, (d, _) => ((RequestorField)d).Bindings.Update()));

    public RequestorField()
    {
        InitializeComponent();
        Picker.Describe("Search people for the new requestor", "TicketsRequestorSearch");
        Picker.PickPrompt = "Pick the new requestor.";
        Picker.Search = (query, ct) => Detail?.People.SearchAsync(query, ct) ?? Task.FromResult<IReadOnlyList<TdxPerson>>(Array.Empty<TdxPerson>());
    }

    public TicketDetailViewModel? Detail
    {
        get => (TicketDetailViewModel?)GetValue(DetailProperty);
        set => SetValue(DetailProperty, value);
    }

    private void PickFlyout_Opening(object sender, object e)
    {
        Picker.Reset();
        Picker.FocusSearch();
    }

    private void Picker_PersonPicked(object? sender, TdxPerson person)
    {
        PickFlyout.Hide();
        Detail?.PickRequestor(person);
        ChangeButton.Focus(FocusState.Programmatic);
    }
}
