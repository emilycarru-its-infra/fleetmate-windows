using FleetMate.Core.Models.Tickets;
using FleetMate.Core.Services.Tickets;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace FleetMate.WinUI.Pages.Tickets;

/// <summary>
/// The Apply Task Template fields over <see cref="ApplyTaskTemplateModel"/>;
/// <see cref="ApplyTaskTemplateDialog"/> hosts them, and so does the QA capture.
/// <see cref="ConfirmAsync"/> is the model's confirmation: it shows the
/// sentence in the form, and the answer is Go back unless the person chooses
/// the other button.
/// </summary>
public sealed partial class ApplyTaskTemplateForm : UserControl
{
    private readonly ApplyTaskTemplateModel _model;
    private IReadOnlyList<TaskTemplateChoice>? _shownTemplates;
    private TaskCompletionSource<bool>? _confirm;
    private bool _syncing;

    public ApplyTaskTemplateForm(ApplyTaskTemplateModel model)
    {
        _model = model;
        InitializeComponent();
        StartBox.ItemsSource = TicketTaskInput.StartOptions;
        StartBox.SelectedItem = model.StartOption;
        StartBox.SelectionChanged += (_, _) =>
        {
            if (StartBox.SelectedItem is TaskTemplateStartOption option) model.StartOption = option;
        };
        model.Changed += OnModelChanged;
        Unloaded += (_, _) => model.Changed -= OnModelChanged;
        Render();
    }

    /// <summary>The confirmation is on screen and waiting for an answer.</summary>
    public bool IsConfirming => _confirm != null;

    private void OnModelChanged()
    {
        if (DispatcherQueue.HasThreadAccess) Render(); else DispatcherQueue.TryEnqueue(Render);
    }

    private void Render()
    {
        _syncing = true;
        try
        {
            if (!ReferenceEquals(_shownTemplates, _model.Templates))
            {
                _shownTemplates = _model.Templates;
                TemplateBox.ItemsSource = _shownTemplates;
            }
            TemplateBox.SelectedValue = _model.SelectedTemplateId;
            TemplateBox.IsEnabled = _model.CanPickTemplate && !IsConfirming;
            ReloadButton.IsEnabled = _model.CanReload && !IsConfirming;
            LoadRing.IsActive = _model.IsBusy;
            LoadRing.Visibility = _model.IsBusy ? Visibility.Visible : Visibility.Collapsed;
            CatalogText.Text = _model.CatalogText;
            StatusText.Text = _model.Status;
            StartBox.IsEnabled = !_model.IsBusy && !IsConfirming;
            RemoveBox.IsEnabled = !_model.IsBusy && !IsConfirming;
            RemoveBox.IsChecked = _model.RemoveExisting;
            RemoveWarning.IsOpen = _model.ShowsRemoveWarning;
        }
        finally
        {
            _syncing = false;
        }
    }

    public async Task LoadAsync() => await _model.LoadCatalogAsync();

    /// <summary>Show <paramref name="message"/> and wait; true only when the person chose to go ahead.</summary>
    public Task<bool> ConfirmAsync(string title, string message, bool destructive)
    {
        var source = _confirm = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        ConfirmTitle.Text = title;
        ConfirmText.Text = message;
        ConfirmGoButton.Content = destructive ? "Remove tasks and apply" : "Apply template";
        if (destructive) ConfirmGoButton.Style = null;
        else ConfirmGoButton.Style = (Style)Application.Current.Resources["AccentButtonStyle"];
        ConfirmPanel.Visibility = Visibility.Visible;
        Render();
        // The safe choice has the focus, so Enter goes back.
        ConfirmBackButton.Focus(FocusState.Programmatic);
        return source.Task;
    }

    /// <summary>Answer a pending confirmation with Go back, as Esc does.</summary>
    public void CancelConfirm() => Finish(false);

    private void Finish(bool answer)
    {
        var source = _confirm;
        _confirm = null;
        ConfirmPanel.Visibility = Visibility.Collapsed;
        Render();
        source?.TrySetResult(answer);
    }

    private void ConfirmBack_Click(object sender, RoutedEventArgs e) => Finish(false);

    private void ConfirmGo_Click(object sender, RoutedEventArgs e) => Finish(true);

    private void TemplateBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_syncing) return;
        _model.SelectedTemplateId = TemplateBox.SelectedValue as int?;
        _model.NotifyChanged();
    }

    private async void Reload_Click(object sender, RoutedEventArgs e) => await _model.LoadCatalogAsync();

    private void RemoveBox_Changed(object sender, RoutedEventArgs e)
    {
        if (_syncing) return;
        _model.RemoveExisting = RemoveBox.IsChecked == true;
        _model.NotifyChanged();
    }
}
