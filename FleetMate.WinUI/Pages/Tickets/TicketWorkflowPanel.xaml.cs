using FleetMate.Core.Models.Tickets;
using FleetMate.Core.Services.Tickets;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;

namespace FleetMate.WinUI.Pages.Tickets;

/// <summary>
/// The detail's Workflow section: draws <see cref="TicketWorkflowPanelModel"/>
/// and passes presses to it. Everything that decides what is shown or what
/// can be pressed is the model's (and Core's), so the two apps agree; this
/// holds only the controls and focus. Workflow text is plain text.
/// </summary>
public sealed partial class TicketWorkflowPanel : UserControl
{
    private TicketWorkflowPanelModel? _model;
    private bool _rendering;
    private bool _confirmWasOpen;
    private bool _changeWasOpen;

    public TicketWorkflowPanel()
    {
        InitializeComponent();
        CommentsBox.RegisterPropertyChangedCallback(FleetMate.WinUI.Controls.BodyEditor.DraftProperty, (_, _) =>
        {
            if (!_rendering && _model != null) _model.ConfirmComments = CommentsBox.Draft;
        });
    }

    /// <summary>The section's model; null hides it.</summary>
    public TicketWorkflowPanelModel? Model
    {
        get => _model;
        set
        {
            if (ReferenceEquals(_model, value)) return;
            if (_model != null)
            {
                _model.Changed -= OnModelChanged;
                _model.ExpandRequested -= OnExpandRequested;
            }
            _model = value;
            if (_model != null)
            {
                _model.Changed += OnModelChanged;
                _model.ExpandRequested += OnExpandRequested;
            }
            Render();
        }
    }

    /// <summary>Open or fold the section.</summary>
    public bool IsExpanded
    {
        get => WorkflowExpander.IsExpanded;
        set => WorkflowExpander.IsExpanded = value;
    }

    public static Visibility ShowText(string? text) => string.IsNullOrWhiteSpace(text) ? Visibility.Collapsed : Visibility.Visible;

    private static Visibility Show(bool visible) => visible ? Visibility.Visible : Visibility.Collapsed;

    private void OnExpandRequested() => Run(() => WorkflowExpander.IsExpanded = true);

    private void OnModelChanged() => Run(Render);

    private void Run(Action action)
    {
        if (DispatcherQueue.HasThreadAccess) action(); else DispatcherQueue.TryEnqueue(() => action());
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
            SummaryText.Text = m.Summary;
            AutomationProperties.SetName(WorkflowExpander, m.Summary.Length > 0 ? $"Workflow, {m.Summary}" : "Workflow");
            LoadRing.IsActive = m.IsLoading;
            LoadRing.Visibility = Show(m.IsLoading);

            RefreshButton.IsEnabled = m.CanRefresh;
            RestartButton.IsEnabled = m.CanRestart;
            ChangeButton.IsEnabled = m.CanChange;
            ChangeButton.Content = m.ChangeLabel.Replace(" Workflow", "");
            AutomationProperties.SetName(ChangeButton, m.ChangeLabel.TrimEnd('…'));
            // Restart and Change only exist where a workflow list does.
            RestartButton.Visibility = Show(m.CanChangeAtAll);
            ChangeButton.Visibility = Show(m.CanChangeAtAll);

            HeaderPanel.Visibility = Show(m.HasWorkflow);
            NameText.Text = m.WorkflowName;
            StatusText.Text = m.WorkflowStatus;
            DescriptionText.Text = m.WorkflowDescription ?? "";
            DescriptionText.Visibility = ShowText(m.WorkflowDescription);
            MessageText.Text = m.Message ?? "";
            MessageText.Visibility = ShowText(m.Message);

            if (!ReferenceEquals(StepsList.ItemsSource, m.Steps)) StepsList.ItemsSource = m.Steps;
            StepsList.IsHitTestVisible = m.CanPressActions;
            StepsList.Opacity = m.CanPressActions ? 1 : 0.6;

            SendingPanel.Visibility = Show(m.SendingText != null);
            SendingText.Text = m.SendingText ?? "";

            ConfirmPanel.Visibility = Show(m.IsConfirmOpen);
            ConfirmPromptText.Text = m.ConfirmPrompt;
            ConfirmDetailText.Text = m.ConfirmDetail ?? "";
            ConfirmDetailText.Visibility = ShowText(m.ConfirmDetail);
            ConfirmButton.Content = m.ConfirmButtonLabel;
            ConfirmButton.IsEnabled = m.CanConfirm;
            ConfirmCancelButton.IsEnabled = m.CanCancelConfirm;
            if (CommentsBox.Draft != m.ConfirmComments) CommentsBox.Draft = m.ConfirmComments;
            CommentsBox.IsEnabled = m.CanEditComments;

            ChangePanel.Visibility = Show(m.IsChangeOpen);
            ChangePromptText.Text = m.ChangePrompt;
            ChangeNoteText.Text = m.ChangeNote ?? "";
            ChangeNoteText.Visibility = ShowText(m.ChangeNote);
            if (!ReferenceEquals(ChoiceBox.ItemsSource, m.Choices)) ChoiceBox.ItemsSource = m.Choices;
            if (!Equals(ChoiceBox.SelectedItem, m.SelectedChoice)) ChoiceBox.SelectedItem = m.SelectedChoice;
            ChoiceBox.IsEnabled = m.CanPickWorkflow;
            ChangeRing.IsActive = m.IsManaging;
            ChangeRing.Visibility = Show(m.IsManaging);
            ChangeContinueButton.IsEnabled = m.CanContinueChange;
            ChangeCancelButton.IsEnabled = m.CanCancelChange;

            if (m.Result is { } result)
            {
                ResultBar.Severity = result.IsError ? InfoBarSeverity.Warning : InfoBarSeverity.Success;
                ResultBar.Message = result.Text;
                ResultBar.IsOpen = true;
            }
            else
            {
                ResultBar.IsOpen = false;
            }

            // Focus follows what just opened, so the keyboard lands where the next step is.
            if (m.IsConfirmOpen && !_confirmWasOpen && m.CanEditComments) CommentsBox.FocusEditor();
            if (m.IsChangeOpen && !_changeWasOpen && m.CanPickWorkflow) ChoiceBox.Focus(FocusState.Programmatic);
            _confirmWasOpen = m.IsConfirmOpen;
            _changeWasOpen = m.IsChangeOpen && m.CanPickWorkflow;
        }
        finally
        {
            _rendering = false;
        }
    }

    private void SectionMenu_Opening(object? sender, object e)
    {
        if (_model is not { } m) return;
        MenuRefresh.IsEnabled = m.CanRefresh;
        MenuRestart.IsEnabled = m.CanRestart;
        MenuRestart.Visibility = Show(m.CanChangeAtAll);
        MenuChange.IsEnabled = m.CanChange;
        MenuChange.Text = m.ChangeLabel;
        MenuChange.Visibility = Show(m.CanChangeAtAll);
    }

    private async void Refresh_Click(object sender, RoutedEventArgs e)
    {
        if (_model != null) await _model.RefreshAsync();
    }

    private async void Restart_Click(object sender, RoutedEventArgs e)
    {
        if (_model != null) await _model.BeginRestartAsync();
    }

    private async void Change_Click(object sender, RoutedEventArgs e)
    {
        if (_model != null) await _model.BeginChangeAsync();
    }

    private async void Action_Click(object sender, RoutedEventArgs e)
    {
        if (_model != null && sender is FrameworkElement { Tag: WorkflowActionItem action }) await _model.PerformAsync(action);
    }

    /// <summary>Right-click or the Menu key on an action: the same action with a comment.</summary>
    private void Action_ContextRequested(UIElement sender, Microsoft.UI.Xaml.Input.ContextRequestedEventArgs args)
    {
        if (_model == null || sender is not FrameworkElement { Tag: WorkflowActionItem action } element) return;
        args.Handled = true;
        var item = new MenuFlyoutItem { Text = action.WithCommentHeader };
        item.Click += (_, _) => _model?.BeginWithComment(action);
        var menu = new MenuFlyout();
        menu.Items.Add(item);
        if (args.TryGetPosition(element, out var point)) menu.ShowAt(element, point); else menu.ShowAt(element);
    }

    /// <summary>Ctrl+Enter in the comments confirms the action, as Enter does elsewhere in the page.</summary>
    private async void CommentsBox_Submit(object? sender, EventArgs e)
    {
        CommentsBox.Flush();
        if (_model != null) await _model.ConfirmAsync();
    }

    private void ConfirmCancel_Click(object sender, RoutedEventArgs e) => _model?.CancelConfirm();

    private async void Confirm_Click(object sender, RoutedEventArgs e)
    {
        CommentsBox.Flush();
        if (_model != null) await _model.ConfirmAsync();
    }

    private void ChoiceBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_rendering && _model != null) _model.Select(ChoiceBox.SelectedItem as TdxWorkflowChoice);
    }

    private void ChangeCancel_Click(object sender, RoutedEventArgs e) => _model?.CancelChange();

    private async void ChangeContinue_Click(object sender, RoutedEventArgs e)
    {
        if (_model != null) await _model.ContinueChangeAsync();
    }
}
