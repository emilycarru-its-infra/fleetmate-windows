using FleetMate.Core.Models.Tickets;
using FleetMate.Core.Services.Tickets;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace FleetMate.WinUI.Pages.Tickets;

/// <summary>
/// The task editor's fields over <see cref="TicketTaskEditorModel"/>;
/// <see cref="TicketTaskEditorDialog"/> hosts them, and so does the QA
/// capture. Typed text goes to the model as it is typed; the model reads and
/// checks it on save. Dates and times keep the model's rules: a time is a
/// 24-hour <c>HH:mm</c>, and a date left unchanged to the minute is kept.
/// </summary>
public sealed partial class TicketTaskEditorForm : UserControl
{
    private readonly TicketTaskEditorModel _model;
    private CancellationTokenSource? _groupSearch;
    private IReadOnlyList<TaskPredecessorChoice>? _shownChoices;
    private bool _syncing;

    public TicketTaskEditorForm(TicketTaskEditorModel model)
    {
        _model = model;
        InitializeComponent();

        HeadingText.Text = model.Heading;
        _syncing = true;
        TitleBox.Text = model.Title;
        DescriptionEditor.OriginalHtml = model.DescriptionOriginalHtml;
        DescriptionEditor.RegisterPropertyChangedCallback(FleetMate.WinUI.Controls.BodyEditor.EditedHtmlProperty,
            (_, _) => { if (!_syncing) _model.DescriptionEditedHtml = DescriptionEditor.EditedHtml; });
        EstimateBox.Text = model.EstimateText;
        WithinBox.Text = model.WithinText;
        ShowDate(StartDay, StartTime, model.StartDay, model.StartTime);
        ShowDate(EndDay, EndTime, model.EndDay, model.EndTime);
        NotifyBox.IsChecked = model.Notify;
        _syncing = false;

        PersonSearch.Describe("Search people by name or email", "TicketsTaskPersonSearch");
        PersonSearch.PickPrompt = "Pick the responsible person.";
        PersonSearch.ResultsMaxHeight = 120;
        PersonSearch.Search = async (query, ct) => await model.SearchPeopleAsync(query, ct);

        model.Changed += OnModelChanged;
        Unloaded += (_, _) => model.Changed -= OnModelChanged;
        Render();
    }

    public void FocusTitle()
    {
        TitleBox.Focus(FocusState.Programmatic);
        TitleBox.SelectAll();
    }

    private static void ShowDate(CalendarDatePicker day, TextBox time, DateTime? value, string timeText)
    {
        day.Date = value is { } d ? new DateTimeOffset(DateTime.SpecifyKind(d.Date, DateTimeKind.Unspecified)) : null;
        time.Text = timeText;
    }

    private void OnModelChanged()
    {
        if (DispatcherQueue.HasThreadAccess) Render(); else DispatcherQueue.TryEnqueue(Render);
    }

    private void Render()
    {
        _syncing = true;
        try
        {
            PersonLabel.Text = _model.PersonLabel;
            GroupLabel.Text = _model.GroupLabel;
            AssignMeButton.IsEnabled = !_model.IsAssigningMe && !_model.IsSaving;
            EstimateHint.Text = _model.EstimateHint;
            StatusText.Text = _model.Status;
            SaveRing.IsActive = _model.IsSaving;
            SaveRing.Visibility = _model.IsSaving ? Visibility.Visible : Visibility.Collapsed;
            IsEnabled = !_model.IsSaving;
            if (_model.PredecessorHint != null) PredecessorHint.Text = _model.PredecessorHint;

            if (!ReferenceEquals(_shownChoices, _model.PredecessorChoices))
            {
                _shownChoices = _model.PredecessorChoices;
                PredecessorBox.ItemsSource = _shownChoices;
            }
            PredecessorBox.SelectedValue = _model.SelectedPredecessorId;
            PredecessorBox.IsEnabled = _model.CanPickPredecessor;

            // A cleared date empties its boxes; typing never rewrites them.
            if (_model.StartDay == null && StartDay.Date != null) ShowDate(StartDay, StartTime, null, "");
            if (_model.EndDay == null && EndDay.Date != null) ShowDate(EndDay, EndTime, null, "");
        }
        finally
        {
            _syncing = false;
        }
    }

    private void TitleBox_TextChanged(object sender, TextChangedEventArgs e) { if (!_syncing) _model.Title = TitleBox.Text; }

    /// <summary>Take what has been typed in the description into the model, before it is saved.</summary>
    public void Flush() => DescriptionEditor.Flush();

    private void EstimateBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (_syncing) return;
        _model.EstimateText = EstimateBox.Text;
        EstimateHint.Text = _model.EstimateHint;
    }

    private void WithinBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (_syncing) return;
        _model.WithinText = WithinBox.Text;
        EstimateHint.Text = _model.EstimateHint;
    }

    private void StartDay_DateChanged(CalendarDatePicker sender, CalendarDatePickerDateChangedEventArgs args) { if (!_syncing) _model.StartDay = args.NewDate?.Date; }

    private void StartTime_TextChanged(object sender, TextChangedEventArgs e) { if (!_syncing) _model.StartTime = StartTime.Text; }

    private void EndDay_DateChanged(CalendarDatePicker sender, CalendarDatePickerDateChangedEventArgs args) { if (!_syncing) _model.EndDay = args.NewDate?.Date; }

    private void EndTime_TextChanged(object sender, TextChangedEventArgs e) { if (!_syncing) _model.EndTime = EndTime.Text; }

    private void ClearStart_Click(object sender, RoutedEventArgs e) => _model.ClearStart();

    private void ClearEnd_Click(object sender, RoutedEventArgs e) => _model.ClearEnd();

    private void NotifyBox_Changed(object sender, RoutedEventArgs e) { if (!_syncing) _model.Notify = NotifyBox.IsChecked == true; }

    private async void AssignMe_Click(object sender, RoutedEventArgs e) => await _model.AssignMeAsync();

    private void ClearPerson_Click(object sender, RoutedEventArgs e) => _model.ClearPerson();

    private void PersonSearch_PersonPicked(object? sender, TdxPerson person)
    {
        _model.PickPerson(person);
        PersonSearch.Reset();
    }

    private void ClearGroup_Click(object sender, RoutedEventArgs e) => _model.ClearGroup();

    private async void GroupSearch_TextChanged(AutoSuggestBox sender, AutoSuggestBoxTextChangedEventArgs args)
    {
        if (args.Reason != AutoSuggestionBoxTextChangeReason.UserInput) return;
        _groupSearch?.Cancel();
        var cts = _groupSearch = new CancellationTokenSource();
        var text = sender.Text.Trim();
        if (!TicketPeopleRules.IsLongEnough(text))
        {
            sender.ItemsSource = null;
            return;
        }
        try
        {
            await Task.Delay(TicketPeopleRules.Debounce, cts.Token);
            var groups = await _model.SearchGroupsAsync(text, cts.Token);
            if (!cts.IsCancellationRequested) sender.ItemsSource = groups;
        }
        catch (OperationCanceledException) { }
    }

    private void GroupSearch_SuggestionChosen(AutoSuggestBox sender, AutoSuggestBoxSuggestionChosenEventArgs args)
    {
        if (args.SelectedItem is not TdxGroup group) return;
        _model.PickGroup(group);
        sender.ItemsSource = null;
        // The pick is shown above; the box is ready for another search.
        DispatcherQueue.TryEnqueue(() => sender.Text = "");
    }

    private void PredecessorBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_syncing && PredecessorBox.SelectedValue is int id) _model.SelectedPredecessorId = id;
    }
}
