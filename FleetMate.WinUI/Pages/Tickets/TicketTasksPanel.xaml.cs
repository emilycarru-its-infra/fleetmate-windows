using System.Globalization;
using FleetMate.Core.Models.Tickets;
using FleetMate.Core.Services.Tickets;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Windows.System;
using Windows.UI.Core;
using Microsoft.UI.Input;

namespace FleetMate.WinUI.Pages.Tickets;

/// <summary>
/// The detail's Tasks section: draws <see cref="TicketTasksPanelModel"/> and
/// passes presses to it. It never changes anything on its own: every change
/// is the person's explicit Save, Complete, Add, Edit, Delete or Apply. The
/// page owns the dialogs (<see cref="Add"/>, <see cref="Edit"/> and
/// <see cref="ApplyTemplate"/> are raised for it). Task text is plain text.
/// </summary>
public sealed partial class TicketTasksPanel : UserControl
{
    // The section stays as the person left it from one ticket to the next.
    private static bool _expanded;

    private TicketTasksPanelModel? _model;
    private bool _rendering;
    private IReadOnlyList<TicketTaskItem>? _shownItems;

    public TicketTasksPanel()
    {
        InitializeComponent();
        TasksExpander.IsExpanded = _expanded;
    }

    /// <summary>Add Task was pressed; the page opens the editor.</summary>
    public event Action? Add;

    /// <summary>Edit was pressed for the selected task.</summary>
    public event Action? Edit;

    /// <summary>Apply Template was pressed.</summary>
    public event Action? ApplyTemplate;

    /// <summary>The section's model; null hides it.</summary>
    public TicketTasksPanelModel? Model
    {
        get => _model;
        set
        {
            if (ReferenceEquals(_model, value)) return;
            if (_model != null) _model.Changed -= OnModelChanged;
            _model = value;
            if (_model != null) _model.Changed += OnModelChanged;
            Render();
        }
    }

    /// <summary>Open or fold the section.</summary>
    public bool IsExpanded
    {
        get => TasksExpander.IsExpanded;
        set => TasksExpander.IsExpanded = value;
    }

    private static Visibility Show(bool visible) => visible ? Visibility.Visible : Visibility.Collapsed;

    private static Visibility ShowText(string? text) => string.IsNullOrWhiteSpace(text) ? Visibility.Collapsed : Visibility.Visible;

    private void OnModelChanged()
    {
        if (DispatcherQueue.HasThreadAccess) Render(); else DispatcherQueue.TryEnqueue(Render);
    }

    private void TasksExpander_Toggled(Expander sender, object args) => _expanded = sender.IsExpanded;

    private static void SetLine(TextBlock block, string? text)
    {
        block.Text = text ?? "";
        block.Visibility = ShowText(text);
    }

    private void Render()
    {
        if (_model is not { } m)
        {
            Visibility = Visibility.Collapsed;
            return;
        }
        _rendering = true;
        try
        {
            Visibility = Show(m.IsVisible);
            HeaderText.Text = m.Header;
            AutomationProperties.SetName(TasksExpander, m.Header);
            LoadRing.IsActive = m.IsLoading;
            LoadRing.Visibility = Show(m.IsLoading);
            SubmitRing.IsActive = m.IsSubmitting;
            SubmitRing.Visibility = Show(m.IsSubmitting);

            RefreshButton.IsEnabled = m.CanRefresh;
            AddButton.IsEnabled = m.CanAdd;
            ApplyButton.IsEnabled = m.CanApplyTemplate;
            SetLine(MessageText, m.Message);

            if (!ReferenceEquals(_shownItems, m.Items))
            {
                _shownItems = m.Items;
                TasksList.ItemsSource = m.Items;
            }
            TasksList.IsEnabled = m.CanSelect;
            var wanted = m.Items.FirstOrDefault(i => i.Id == m.SelectedTaskId);
            if (!ReferenceEquals(TasksList.SelectedItem, wanted)) TasksList.SelectedItem = wanted;

            RenderDetail(m);

            if (m.Result is { } result)
            {
                ResultBar.Severity = result.Kind switch
                {
                    TicketResultKind.Success => InfoBarSeverity.Success,
                    TicketResultKind.Failure => InfoBarSeverity.Warning,
                    _ => InfoBarSeverity.Informational,
                };
                ResultBar.Message = result.Text;
                ResultBar.IsOpen = true;
            }
            else
            {
                ResultBar.IsOpen = false;
            }
        }
        finally
        {
            _rendering = false;
        }
    }

    private void RenderDetail(TicketTasksPanelModel m)
    {
        if (m.Detail is not { } d)
        {
            DetailBorder.Visibility = Visibility.Collapsed;
            return;
        }
        DetailBorder.Visibility = Visibility.Visible;
        DetailTitle.Text = d.Title;
        DetailType.Text = d.TypeLine;
        DetailState.Text = d.StateLine;
        DetailResponsible.Text = d.ResponsibleLine;
        SetLine(DetailDates, d.DatesLine);
        SetLine(DetailEffort, d.EffortLine);
        SetLine(DetailPredecessor, d.PredecessorLine);
        DetailDescription.Body = TicketBodies.Parse(d.DescriptionHtml);
        DetailDescription.FallbackText = d.DescriptionText ?? "";
        DetailDescription.Visibility = Show(d.DescriptionText is not null);
        SetLine(DetailRestriction, d.RestrictionLine);
        SetLine(WaitingText, d.WaitingLine);

        EditDeletePanel.Visibility = Show(d.CanEditOrDelete);
        EditButton.IsEnabled = m.CanEditSelected;
        DeleteButton.IsEnabled = m.CanDeleteSelected;
        CompleteButton.Visibility = Show(d.ShowsComplete);
        CompleteButton.IsEnabled = m.CanComplete;
        SaveButton.IsEnabled = m.CanSave;

        if (PercentBox.Text != m.PercentText) PercentBox.Text = m.PercentText;
        if (TicketTaskInput.TryReadPercent(m.PercentText, out var percent) && (int)PercentSlider.Value != percent) PercentSlider.Value = percent;
        PercentBox.IsReadOnly = !m.IsProgressEditable;
        PercentSlider.IsEnabled = m.IsProgressEditable;
        if (UpdateCommentBox.Text != m.UpdateComment) UpdateCommentBox.Text = m.UpdateComment;
        UpdateCommentBox.IsReadOnly = !m.IsCommentEditable;
        if (PrivateBox.IsChecked != m.UpdatePrivate) PrivateBox.IsChecked = m.UpdatePrivate;

        FeedHeader.Text = m.FeedHeader;
        FeedRing.IsActive = m.IsFeedLoading;
        FeedRing.Visibility = Show(m.IsFeedLoading);
        SetLine(FeedMessage, m.FeedMessage);
        if (!ReferenceEquals(FeedList.ItemsSource, m.Feed)) FeedList.ItemsSource = m.Feed;
    }

    // MARK: - Input

    private void TasksList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_rendering || _model == null) return;
        _model.Select((TasksList.SelectedItem as TicketTaskItem)?.Id);
    }

    private void PercentSlider_ValueChanged(object sender, Microsoft.UI.Xaml.Controls.Primitives.RangeBaseValueChangedEventArgs e)
    {
        if (_rendering || _model == null) return;
        var percent = (int)Math.Round(e.NewValue);
        if (PercentBox.Text == percent.ToString(CultureInfo.InvariantCulture)) return;
        _model.SetPercent(percent);
        _rendering = true;
        PercentBox.Text = _model.PercentText;
        _rendering = false;
    }

    private void PercentBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (_rendering || _model == null) return;
        _model.PercentText = PercentBox.Text;
        if (!TicketTaskInput.TryReadPercent(PercentBox.Text, out var percent) || (int)PercentSlider.Value == percent) return;
        _rendering = true;
        PercentSlider.Value = percent;
        _rendering = false;
    }

    private void UpdateCommentBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (!_rendering && _model != null) _model.UpdateComment = UpdateCommentBox.Text;
    }

    private void PrivateBox_Changed(object sender, RoutedEventArgs e)
    {
        if (!_rendering && _model != null) _model.UpdatePrivate = PrivateBox.IsChecked == true;
    }

    /// <summary>Ctrl+Enter in the comment box saves, as it does in the other composers.</summary>
    private async void UpdateCommentBox_KeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key != VirtualKey.Enter
            || !InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Control).HasFlag(CoreVirtualKeyStates.Down)) return;
        e.Handled = true;
        await SaveAsync();
    }

    private async void Save_Click(object sender, RoutedEventArgs e) => await SaveAsync();

    private async Task SaveAsync()
    {
        if (_model == null) return;
        if (!await _model.SaveProgressAsync()) PercentBox.Focus(FocusState.Programmatic);
    }

    private async void Complete_Click(object sender, RoutedEventArgs e)
    {
        if (_model != null) await _model.CompleteAsync();
    }

    private async void Delete_Click(object sender, RoutedEventArgs e)
    {
        if (_model != null) await _model.DeleteSelectedAsync();
    }

    private void Add_Click(object sender, RoutedEventArgs e) => Add?.Invoke();

    private void Edit_Click(object sender, RoutedEventArgs e) => Edit?.Invoke();

    private void Apply_Click(object sender, RoutedEventArgs e) => ApplyTemplate?.Invoke();

    private async void Refresh_Click(object sender, RoutedEventArgs e)
    {
        if (_model != null) await _model.RefreshAsync();
    }
}
