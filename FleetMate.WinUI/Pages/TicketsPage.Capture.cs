using FleetMate.Core.Config;
using FleetMate.Core.Models.Tickets;
using FleetMate.WinUI.Pages.Tickets;
using FleetMate.WinUI.Shell;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace FleetMate.WinUI.Pages;

/// <summary>
/// The QA capture's views of the Tickets tab beyond the list: the open ticket,
/// its People and Attachments, the comment composer with files and Notify, and
/// the New Ticket dialog. A dialog is drawn in a popup layer that a XAML render
/// does not include, so New Ticket is captured as its form on a card over a
/// scrim, laid out as the dialog lays it out. Every name and file is fictional.
/// </summary>
public sealed partial class TicketsPage : Shell.ICaptureViews
{
    private const int CapturedTicket = 204811;

    private Grid? _captureOverlay;
    private bool _captureTouched;

    public IReadOnlyList<string> CaptureViews { get; } = new[]
    {
        "detail", "detail-people", "detail-comment", "new-ticket", "new-ticket-more",
        "detail-workflow", "detail-workflow-change", "detail-tasks", "task-editor", "apply-template", "apply-template-confirm",
        "detail-feed-failed", "rich-body", "rich-table", "rich-feed", "rich-editor", "rich-composer",
        "inbox", "inbox-detail", "row-menu", "inbox-unread", "inbox-email", "inbox-comment",
    };

    public async Task ShowCaptureViewAsync(string view)
    {
        _captureTouched = true;
        RemoveCaptureOverlay();
        // The Inbox sidebar shows only in its own views, so the others read as they did before it existed.
        SetInboxVisible(view.StartsWith("inbox", StringComparison.Ordinal), moveFocus: false, persist: false);
        if (view is "inbox" or "inbox-detail" or "row-menu")
        {
            ResetInboxCapture();
            await ShowInboxCaptureViewAsync(view);
            return;
        }
        if (view is "inbox-unread" or "inbox-email" or "inbox-comment")
        {
            await ShowInboxParityCaptureViewAsync(view);
            return;
        }
        if (view.StartsWith("rich-", StringComparison.Ordinal))
        {
            await ShowRichCaptureViewAsync(view);
            return;
        }
        switch (view)
        {
            case "detail":
                await OpenCapturedTicketAsync();
                AttachmentsPanel.IsExpanded = false;
                PeoplePanel.IsExpanded = false;
                break;
            case "detail-people":
                await OpenCapturedTicketAsync();
                AttachmentsPanel.IsExpanded = true;
                PeoplePanel.IsExpanded = true;
                await Task.Delay(300);
                AttachmentsPanel.StartBringIntoView(new BringIntoViewOptions { AnimationDesired = false, VerticalAlignmentRatio = 0 });
                break;
            case "detail-feed-failed":
                await OpenCapturedTicketAsync();
                Detail.ShowFeedFailureForCapture();
                await Task.Delay(300);
                DetailScroller.UpdateLayout();
                ActivitySection.StartBringIntoView(new BringIntoViewOptions { AnimationDesired = false, VerticalAlignmentRatio = 0 });
                break;
            case "detail-comment":
                await OpenCapturedTicketAsync();
                AttachmentsPanel.IsExpanded = false;
                PeoplePanel.IsExpanded = false;
                Detail.CommentText = "Rolling the adapter driver back on one machine to confirm, screenshot attached.";
                if (Detail.CommentFiles.Count == 0)
                {
                    Detail.CommentFiles.Add(new PendingCommentAttachment(@"C:\Demo\Pictures\wifi-settings.png", "wifi-settings.png", 143_360));
                    Detail.CommentFiles.Add(new PendingCommentAttachment(@"C:\Demo\Documents\adapter-versions.csv", "adapter-versions.csv", 8_192));
                }
                Detail.IsComposeOpen = true;
                await Task.Delay(300);
                // The section, not the composer: the pinned header would cover the composer's top.
                ActivitySection.StartBringIntoView(new BringIntoViewOptions { AnimationDesired = false, VerticalAlignmentRatio = 0 });
                break;
            case "detail-workflow":
            case "detail-workflow-change":
            case "detail-tasks":
            case "task-editor":
            case "apply-template":
            case "apply-template-confirm":
                await ShowWorkflowTasksCaptureAsync(view);
                break;
            case "new-ticket":
            case "new-ticket-more":
                ResetCaptureState();
                _captureTouched = true;
                await ShowNewTicketCaptureAsync(scrollToEnd: view == "new-ticket-more");
                break;
        }
    }

    private async Task OpenCapturedTicketAsync()
    {
        var ticket = DemoTickets.Tickets.FirstOrDefault(t => t.Id == CapturedTicket) ?? DemoTickets.Tickets[0];
        ViewModel.Reveal(ticket.Id);
        await OpenTicketAsync(ticket);
        // The people load on their own; wait for them so the Notify list is whole.
        for (var i = 0; i < 20 && Detail.People.LoadedTicketId != ticket.Id; i++) await Task.Delay(50);
    }

    /// <summary>The New Ticket form on a dialog-sized card over a scrim, filled in with a fictional ticket.</summary>
    private async Task ShowNewTicketCaptureAsync(bool scrollToEnd)
    {
        var model = new NewTicketViewModel(null, DemoTickets.Me);
        await model.LoadChoicesAsync();
        model.Title = "Projector in studio B shows no signal";
        model.Description = "The HDMI input shows nothing since Monday.\nTried two cables and the other input.";
        model.SelectedType = 3;
        model.SelectedStatus = 1;
        model.SelectedPriority = 3;
        model.AddFiles(new[] { @"C:\Demo\Pictures\projector-input-menu.jpg", @"C:\Demo\Documents\room-booking.pdf" });

        var form = new NewTicketForm(model);
        var scroller = new ScrollViewer
        {
            Content = form,
            Padding = new Thickness(0, 0, 16, 0),
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            MaxHeight = Math.Max(240, PageRoot.ActualHeight - 190),
        };
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right };
        buttons.Children.Add(new Button { Content = "Create Ticket", Style = (Style)Application.Current.Resources["AccentButtonStyle"] });
        buttons.Children.Add(new Button { Content = "Cancel" });
        var body = new StackPanel { Spacing = 16 };
        body.Children.Add(new TextBlock { Text = "New Ticket", Style = (Style)Application.Current.Resources["SubtitleTextBlockStyle"] });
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

        if (scrollToEnd)
        {
            scroller.UpdateLayout();
            scroller.ChangeView(null, scroller.ScrollableHeight, null, disableAnimation: true);
        }
    }

    private void RemoveCaptureOverlay()
    {
        if (_captureOverlay == null) return;
        PageRoot.Children.Remove(_captureOverlay);
        _captureOverlay = null;
    }

    /// <summary>Leave the page as a visitor finds it after a QA capture touched it.</summary>
    private void ResetCaptureState()
    {
        if (!_captureTouched) return;
        _captureTouched = false;
        RemoveCaptureOverlay();
        SetInboxVisible(UserPreferences.TicketsInboxSidebarVisible, moveFocus: false, persist: false);
        ResetInboxCapture();
        CloseTicket();
        Detail.CommentFiles.Clear();
        Detail.CommentText = "";
        Detail.IsComposeOpen = false;
    }

    /// <summary>
    /// The Inbox sidebar alone, beside an open ticket, and a row's right-click
    /// menu. A flyout is drawn in a popup layer a XAML render leaves out, so
    /// the menu is shown as its own presenter on the list, built by the same
    /// code the real menu uses.
    /// </summary>
    private async Task ShowInboxCaptureViewAsync(string view)
    {
        if (view != "inbox-detail") CloseTicket();
        if (view == "inbox-detail") await OpenCapturedTicketAsync();
        SetInboxVisible(view != "row-menu", moveFocus: false, persist: false);
        if (view == "row-menu")
        {
            var ticket = DemoTickets.Tickets.First(t => t.Id == CapturedTicket);
            var presenter = new MenuFlyoutPresenter { Background = (Brush)Application.Current.Resources["SolidBackgroundFillColorSecondaryBrush"], HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(220, 120, 0, 0) };
            foreach (var item in BuildTicketMenu(ticket, TicketList)) presenter.Items.Add(item);
            _captureOverlay = new Grid { Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent) };
            _captureOverlay.Children.Add(presenter);
            Grid.SetRowSpan(_captureOverlay, 3);
            PageRoot.Children.Add(_captureOverlay);
        }
        await Task.Delay(400);
        UpdateLayout();
    }

    /// <summary>The formatted-body views: the description, its editor and a comment being written.</summary>
    private async Task ShowRichCaptureViewAsync(string view)
    {
        var ticket = DemoTickets.Tickets.First(t => t.Id == DemoTickets.FormattedId);
        // Opened again after the failed-activity view, so that failure does not show here.
        if (Detail.Ticket?.Id != ticket.Id || !_detailOpen || Detail.FeedFailed) await OpenTicketAsync(ticket);
        await Task.Delay(300);

        var editing = view == "rich-editor";
        if (Detail.IsEditingDescription != editing)
        {
            if (editing) Detail.EditDescriptionCommand.Execute(null);
            else Detail.CancelDescriptionCommand.Execute(null);
        }
        var composing = view == "rich-composer";
        if (composing)
        {
            Detail.CommentText = TdxComposerBody.DraftFrom(TdxRichBody.Parse(
                "<p>Thanks, rolling the driver back on <strong>one machine</strong> first.</p><ul><li>Check <code>ipconfig /all</code></li><li>Confirm the <a href=\"https://docs.example.org/driver\">driver version</a></li></ul>")!);
        }
        if (Detail.IsComposeOpen != composing) Detail.ToggleComposeCommand.Execute(null);
        await Task.Delay(500);
        UpdateLayout();

        var target = view switch
        {
            "rich-table" => Find(DetailScroller, e => AutomationProperties.GetName(e).StartsWith("Table,", StringComparison.Ordinal)),
            "rich-body" => DescriptionBodyView,
            "rich-editor" => DescriptionEditor,
            "rich-feed" or "rich-composer" => ActivitySection,
            _ => null,
        };
        DetailScroller.UpdateLayout();
        var offset = target is null ? 0 : Math.Max(0, target.TransformToVisual(DetailScroller).TransformPoint(new Windows.Foundation.Point(0, 0)).Y
            + DetailScroller.VerticalOffset - 60);
        DetailScroller.ChangeView(null, offset, null, disableAnimation: true);
        await Task.Delay(500);
    }

    private static FrameworkElement? Find(DependencyObject root, Func<FrameworkElement, bool> match)
    {
        for (var index = 0; index < VisualTreeHelper.GetChildrenCount(root); index++)
        {
            var child = VisualTreeHelper.GetChild(root, index);
            if (child is FrameworkElement element && match(element)) return element;
            if (Find(child, match) is { } found) return found;
        }
        return null;
    }
}
