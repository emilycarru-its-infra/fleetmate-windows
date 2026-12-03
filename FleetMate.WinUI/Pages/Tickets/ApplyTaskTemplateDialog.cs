using FleetMate.Core.Services.Tickets;
using Microsoft.UI.Xaml.Controls;

namespace FleetMate.WinUI.Pages.Tickets;

/// <summary>
/// Apply a task template as a dialog. Apply reads the list again, then asks
/// in the form itself (a dialog cannot open a second one); the default of
/// every button is the safe one. The dialog cannot be closed from the re-read
/// until the apply answers, because what happened must be reported. The result
/// is on <see cref="ApplyTaskTemplateModel.Outcome"/>.
/// </summary>
internal sealed class ApplyTaskTemplateDialog : ContentDialog
{
    private readonly ApplyTaskTemplateForm _form;

    public ApplyTaskTemplateDialog(ApplyTaskTemplateModel model)
    {
        Model = model;
        _form = new ApplyTaskTemplateForm(model);
        model.Confirm = _form.ConfirmAsync;
        Title = model.WindowTitle;
        PrimaryButtonText = "Apply Template…";
        CloseButtonText = "Cancel";
        DefaultButton = ContentDialogButton.Close;
        IsPrimaryButtonEnabled = false;
        Content = _form;
        Resources["ContentDialogMaxWidth"] = 560d;
        Opened += async (_, _) => await _form.LoadAsync();
        model.Changed += () =>
        {
            if (DispatcherQueue.HasThreadAccess) Update(); else DispatcherQueue.TryEnqueue(Update);
        };
        PrimaryButtonClick += async (_, args) =>
        {
            var deferral = args.GetDeferral();
            try
            {
                if (!await model.ApplyAsync()) args.Cancel = true;
            }
            finally
            {
                deferral.Complete();
            }
        };
        Closing += (_, args) =>
        {
            if (args.Result == ContentDialogResult.Primary) return;
            // Esc while the confirmation is up goes back; while applying it does nothing.
            if (_form.IsConfirming)
            {
                args.Cancel = true;
                _form.CancelConfirm();
            }
            else if (model.IsApplying)
            {
                args.Cancel = true;
            }
        };
        Closed += (_, _) => model.Cancel();
    }

    public ApplyTaskTemplateModel Model { get; }

    private void Update() => IsPrimaryButtonEnabled = Model.CanApply && !_form.IsConfirming;
}
