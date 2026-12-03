using FleetMate.Core.Models.Tickets;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace FleetMate.WinUI.Pages.Tickets;

/// <summary>The detail's People section: contacts with add and remove, and the responsible group.</summary>
public sealed partial class TicketPeoplePanel : UserControl
{
    public static readonly DependencyProperty DetailProperty = DependencyProperty.Register(
        nameof(Detail), typeof(TicketDetailViewModel), typeof(TicketPeoplePanel),
        new PropertyMetadata(null, (d, _) => ((TicketPeoplePanel)d).Bindings.Update()));

    public TicketPeoplePanel()
    {
        InitializeComponent();
        Picker.Describe("Add a contact: search people", "TicketsContactSearch");
        Picker.PickPrompt = "Pick a person to add.";
        Picker.Search = (query, ct) => Detail?.People.SearchAsync(query, ct) ?? Task.FromResult<IReadOnlyList<TdxPerson>>(Array.Empty<TdxPerson>());
    }

    public TicketDetailViewModel? Detail
    {
        get => (TicketDetailViewModel?)GetValue(DetailProperty);
        set => SetValue(DetailProperty, value);
    }

    /// <summary>Open or fold the section.</summary>
    public bool IsExpanded
    {
        get => PeopleExpander.IsExpanded;
        set => PeopleExpander.IsExpanded = value;
    }

    public static string RemoveName(string name) => $"Remove {name} from the contacts";

    private void AddFlyout_Opening(object sender, object e)
    {
        Picker.Reset();
        Picker.FocusSearch();
    }

    private async void Picker_PersonPicked(object? sender, TdxPerson person)
    {
        AddFlyout.Hide();
        AddButton.Focus(FocusState.Programmatic);
        if (Detail is { } detail) await detail.AddContactAsync(person);
    }

    private async void RemoveContact_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: TdxPerson person } && Detail is { } detail) await detail.RemoveContactAsync(person);
    }
}
