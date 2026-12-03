using FleetMate.Core.Models.Tickets;
using FleetMate.Core.Services.Tickets;
using FleetMate.WinUI.Pages.Tickets;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media;

namespace FleetMate.WinUI.Pages;

/// <summary>
/// QA capture of the Workflow and Tasks sections and of the task editor and
/// apply-template dialogs, on the first demo ticket. Dialogs are drawn as
/// their form on a card over a scrim, as the dialog lays it out.
/// </summary>
public sealed partial class TicketsPage
{
    private async Task ShowWorkflowTasksCaptureAsync(string view)
    {
        await OpenCapturedTicketAsync();
        AttachmentsPanel.IsExpanded = false;
        PeoplePanel.IsExpanded = false;
        WorkflowPanel.IsExpanded = view.StartsWith("detail-workflow", StringComparison.Ordinal);
        TasksPanel.IsExpanded = view != "detail-workflow" && view != "detail-workflow-change";
        for (var i = 0; i < 40 && (Detail.Workflow is not { IsLoading: false, HasWorkflow: true } || Detail.Tasks is not { IsLoading: false, Items.Count: > 0 }); i++)
            await Task.Delay(50);

        switch (view)
        {
            case "detail-workflow":
                await Task.Delay(300);
                WorkflowPanel.StartBringIntoView(new BringIntoViewOptions { AnimationDesired = false, VerticalAlignmentRatio = 0 });
                break;
            case "detail-workflow-change":
                if (Detail.Workflow is { } workflow) await workflow.BeginChangeAsync();
                await Task.Delay(300);
                WorkflowPanel.StartBringIntoView(new BringIntoViewOptions { AnimationDesired = false, VerticalAlignmentRatio = 1 });
                break;
            case "detail-tasks":
                Detail.Tasks?.Select(9002);
                await Task.Delay(500);
                TasksPanel.StartBringIntoView(new BringIntoViewOptions { AnimationDesired = false, VerticalAlignmentRatio = 0 });
                break;
            case "task-editor":
                if (Detail.Tasks is { } tasks)
                {
                    tasks.Select(9002);
                    if (tasks.BeginEdit() is { } editor)
                    {
                        await editor.LoadPredecessorsAsync();
                        ShowCaptureDialog("Edit Task", new TicketTaskEditorForm(editor), editor.SaveLabel);
                    }
                }
                break;
            case "apply-template":
            case "apply-template-confirm":
                if (Detail.Tasks?.BeginApplyTemplate() is { } apply)
                {
                    var form = new ApplyTaskTemplateForm(apply);
                    await form.LoadAsync();
                    apply.SelectedTemplateId = DemoTicketTasks.Templates[0].Id;
                    apply.RemoveExisting = true;
                    apply.NotifyChanged();
                    ShowCaptureDialog(apply.WindowTitle, form, "Apply Template…", closeIsDefault: true);
                    if (view == "apply-template-confirm")
                        _ = form.ConfirmAsync("Remove tasks and apply?",
                            TicketTaskInput.ApplyTemplatePrompt(DemoTicketTasks.Templates[0].Name, DemoTicketWorkflow.TicketId, removeExisting: true),
                            destructive: true);
                }
                break;
        }
    }

    /// <summary>A dialog's form on a dialog-sized card over a scrim.</summary>
    private void ShowCaptureDialog(string title, UIElement form, string primaryText, bool closeIsDefault = false)
    {
        var scroller = new ScrollViewer
        {
            Content = form,
            Padding = new Thickness(0, 0, 16, 0),
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            MaxHeight = Math.Max(240, PageRoot.ActualHeight - 190),
        };
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right };
        var primary = new Button { Content = primaryText };
        var close = new Button { Content = "Cancel" };
        var accent = (Style)Application.Current.Resources["AccentButtonStyle"];
        if (closeIsDefault) close.Style = accent; else primary.Style = accent;
        buttons.Children.Add(primary);
        buttons.Children.Add(close);
        var body = new StackPanel { Spacing = 16 };
        body.Children.Add(new TextBlock { Text = title, Style = (Style)Application.Current.Resources["SubtitleTextBlockStyle"] });
        body.Children.Add(scroller);
        body.Children.Add(buttons);
        var card = new Border
        {
            Style = (Style)Application.Current.Resources["CardStyle"],
            Padding = new Thickness(24),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Background = (Brush)Application.Current.Resources["ContentDialogBackground"],
            Child = body,
        };
        _captureOverlay = new Grid { Background = (Brush)Application.Current.Resources["SmokeFillColorDefaultBrush"] };
        _captureOverlay.Children.Add(card);
        Grid.SetRowSpan(_captureOverlay, 3);
        PageRoot.Children.Add(_captureOverlay);
    }
}
