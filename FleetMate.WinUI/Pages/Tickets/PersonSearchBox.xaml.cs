using FleetMate.Core.Models.Tickets;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Windows.System;

namespace FleetMate.WinUI.Pages.Tickets;

/// <summary>
/// A people search: type two letters of a name or email, pick from the
/// matches. One lookup per pause in typing; Up and Down move the highlight
/// from the search box, Enter picks, so the keyboard never leaves the box.
/// The requestor and contact flyouts and the New Ticket dialog use it.
/// </summary>
public sealed partial class PersonSearchBox : UserControl
{
    private CancellationTokenSource? _search;

    public PersonSearchBox()
    {
        InitializeComponent();
        Prompt = TicketPeopleRules.Prompt();
        StatusText.Text = Prompt;
    }

    /// <summary>The lookup; null until the host sets it.</summary>
    public Func<string, CancellationToken, Task<IReadOnlyList<TdxPerson>>>? Search { get; set; }

    /// <summary>What the box says before there is anything to look up.</summary>
    public string Prompt { get; set; }

    /// <summary>What the box says when there are people to pick.</summary>
    public string PickPrompt { get; set; } = "Up and Down move, Enter picks.";

    public double ResultsMaxHeight { get => Results.MaxHeight; set => Results.MaxHeight = value; }

    /// <summary>Names the box for the keyboard and for screen readers; <paramref name="id"/> is its automation id.</summary>
    public void Describe(string name, string id)
    {
        SearchBox.PlaceholderText = name;
        AutomationProperties.SetName(SearchBox, name);
        AutomationProperties.SetAutomationId(SearchBox, id);
        AutomationProperties.SetName(Results, "People");
        AutomationProperties.SetAutomationId(Results, id + "Results");
    }

    public event EventHandler<TdxPerson>? PersonPicked;

    /// <summary>Clear the box and put the caret in it.</summary>
    public void Reset()
    {
        _search?.Cancel();
        SearchBox.Text = "";
        Results.ItemsSource = null;
        Results.Visibility = Visibility.Collapsed;
        SetBusy(false);
        StatusText.Text = Prompt;
    }

    public void FocusSearch() => SearchBox.Focus(FocusState.Programmatic);

    private async void SearchBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        _search?.Cancel();
        var cts = _search = new CancellationTokenSource();
        var query = SearchBox.Text.Trim();
        if (!TicketPeopleRules.IsLongEnough(query))
        {
            Results.ItemsSource = null;
            Results.Visibility = Visibility.Collapsed;
            SetBusy(false);
            StatusText.Text = Prompt;
            return;
        }
        if (Search is not { } search) return;

        try
        {
            await Task.Delay(TicketPeopleRules.Debounce, cts.Token);
            SetBusy(true);
            StatusText.Text = "Searching…";
            var people = await search(query, cts.Token);
            if (cts.IsCancellationRequested) return;
            SetBusy(false);
            Results.ItemsSource = people;
            Results.Visibility = people.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
            if (people.Count > 0) Results.SelectedIndex = 0;
            StatusText.Text = TicketPeopleRules.ResultStatus(people.Count, PickPrompt);
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            if (cts.IsCancellationRequested) return;
            SetBusy(false);
            Results.ItemsSource = null;
            Results.Visibility = Visibility.Collapsed;
            StatusText.Text = $"Couldn't search TeamDynamix: {ex.Message}";
        }
    }

    private void SearchBox_KeyDown(object sender, KeyRoutedEventArgs e)
    {
        var count = Results.Items.Count;
        switch (e.Key)
        {
            case VirtualKey.Down when count > 0:
                Results.SelectedIndex = Math.Min(Results.SelectedIndex + 1, count - 1);
                Results.ScrollIntoView(Results.SelectedItem);
                e.Handled = true;
                break;
            case VirtualKey.Up when count > 0:
                Results.SelectedIndex = Math.Max(Results.SelectedIndex - 1, 0);
                Results.ScrollIntoView(Results.SelectedItem);
                e.Handled = true;
                break;
            case VirtualKey.Enter when Results.SelectedItem is TdxPerson person:
                e.Handled = true;
                PersonPicked?.Invoke(this, person);
                break;
        }
    }

    private void Results_ItemClick(object sender, ItemClickEventArgs e)
    {
        if (e.ClickedItem is TdxPerson person) PersonPicked?.Invoke(this, person);
    }

    private void SetBusy(bool busy)
    {
        Busy.IsActive = busy;
        Busy.Visibility = busy ? Visibility.Visible : Visibility.Collapsed;
    }
}
