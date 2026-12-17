using FleetMate.Core.Config;
using FleetMate.Core.Models.Tickets;
using FleetMate.Core.Navigation;
using FleetMate.WinUI.Pages.Tickets;
using FleetMate.WinUI.Shell;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;

namespace FleetMate.WinUI.Pages;

/// <summary>
/// The Inbox sidebar: the comments that notified the signed-in person, beside
/// the list. The envelope button in the toolbar shows or hides it (remembered,
/// and shared with the other app of the same edition), a click on a row opens
/// its ticket at that comment and marks that ticket's comments read, and the
/// row's menu, the Unread Only toggle and the email under a row (a chevron) are
/// here too. What it holds and how it stays current are
/// <see cref="TicketInboxViewModel"/> and Core's scanner; the background
/// helper keeps scanning with the window closed. The Inbox itself is the
/// app's one (<see cref="InboxHost"/>), running from launch; the page shows it
/// and keeps only its own state, such as the sidebar and the open email.
/// </summary>
public sealed partial class TicketsPage : Shell.IPageCommands
{
    private const double SplitterWidth = 12;

    private bool _inboxVisible = UserPreferences.TicketsInboxSidebarVisible;
    private double _inboxWidth = UserPreferences.TicketsInboxSidebarWidth ?? TicketsToolbarRules.InboxSidebarDefaultWidth;

    public TicketInboxViewModel Inbox { get; }

    /// <summary>Start the Inbox for the signed-in person and show the sidebar as last left.</summary>
    private void AttachInbox()
    {
        InboxHost.OfferPerson(ViewModel.Me);
        ApplyInboxSidebar(persist: false);
    }

    /// <summary>Ctrl+Alt+3 shows or hides the Inbox and puts focus where the person will work.</summary>
    bool Shell.IPageCommands.Execute(AppShortcut shortcut)
    {
        if (shortcut != AppShortcut.ShowInbox) return false;
        SetInboxVisible(!_inboxVisible, moveFocus: true);
        return true;
    }

    private void InboxToggle_Click(object sender, RoutedEventArgs e) => SetInboxVisible(InboxToggle.IsChecked == true, moveFocus: true);

    /// <summary>Show or hide the sidebar; <paramref name="persist"/> remembers it for the next launch.</summary>
    private void SetInboxVisible(bool visible, bool moveFocus, bool persist = true)
    {
        _inboxVisible = visible;
        if (persist) UserPreferences.SetTicketsInboxSidebarVisible(visible);
        ApplyInboxSidebar(persist);
        if (!moveFocus) return;
        if (visible) InboxList.Focus(FocusState.Programmatic); else InboxToggle.Focus(FocusState.Programmatic);
    }

    private void ApplyInboxSidebar(bool persist)
    {
        InboxToggle.IsChecked = _inboxVisible;
        InboxUnreadOnlyToggle.IsChecked = Inbox.UnreadOnly;
        InboxCard.Visibility = Show(_inboxVisible);
        InboxSplitter.Visibility = Show(_inboxVisible);
        Inbox.SetSidebarVisible(_inboxVisible);
        FitColumns(ActualWidth);
    }

    /// <summary>
    /// Narrow the sidebar for the window without changing the width that was
    /// dragged. Returns the width it and its splitter take from the page.
    /// </summary>
    private double FitInbox(double total)
    {
        if (!_inboxVisible)
        {
            InboxColumn.MinWidth = 0;
            InboxColumn.MaxWidth = double.PositiveInfinity;
            InboxColumn.Width = new GridLength(0);
            InboxSplitterColumn.Width = new GridLength(0);
            return 0;
        }
        InboxColumn.MinWidth = TicketsToolbarRules.InboxSidebarMinWidth;
        InboxColumn.MaxWidth = TicketsToolbarRules.InboxSidebarMaxWidth;
        var width = TicketsToolbarRules.InboxSidebarWidth(_inboxWidth, total, _detailOpen);
        InboxColumn.Width = new GridLength(width);
        InboxSplitterColumn.Width = GridLength.Auto;
        return width + SplitterWidth;
    }

    /// <summary>A drag ended: keep the width, so the next launch and a wider window return to it.</summary>
    private void InboxSplitter_PointerCaptureLost(object sender, PointerRoutedEventArgs e)
    {
        if (!_inboxVisible || InboxColumn.ActualWidth <= 0) return;
        _inboxWidth = Math.Clamp(InboxColumn.ActualWidth, TicketsToolbarRules.InboxSidebarMinWidth, TicketsToolbarRules.InboxSidebarMaxWidth);
        UserPreferences.SetTicketsInboxSidebarWidth(_inboxWidth);
        FitColumns(ActualWidth);
    }

    private void InboxRefresh_Click(object sender, RoutedEventArgs e) => Inbox.Refresh();

    private async void InboxMarkAllRead_Click(object sender, RoutedEventArgs e) => await Inbox.MarkAllReadAsync();

    private void InboxUnreadOnly_Click(object sender, RoutedEventArgs e) => Inbox.SetUnreadOnly(InboxUnreadOnlyToggle.IsChecked == true);

    private void InboxEmailToggle_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: InboxRowItem row }) Inbox.ToggleEmail(row);
    }

    private void InboxLoadImages_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: InboxRowItem row }) row.LoadRemoteImages();
    }

    /// <summary>
    /// Open the comment's ticket at that comment, even when the filters hide the
    /// ticket, fetching one not loaded.
    /// </summary>
    private async void InboxList_ItemClick(object sender, ItemClickEventArgs e)
    {
        if (e.ClickedItem is not InboxRowItem row) return;
        var id = row.Item.TicketId;
        try
        {
            var ticket = ViewModel.Loaded.FirstOrDefault(t => t.Id == id) ?? (Reader is { } reader ? await reader.Ticket(id) : null);
            if (ticket == null)
            {
                ShowAction($"Ticket {id} could not be opened.", InfoBarSeverity.Warning, open: true);
                return;
            }
            Inbox.NoteOpened(row);
            ViewModel.Reveal(id);
            await OpenTicketAsync(ticket);
            await FocusInboxCommentAsync(id, row.Item.FeedId);
        }
        catch (Exception ex)
        {
            ShowAction($"Error opening ticket #{id}: {ex.Message}", InfoBarSeverity.Warning, open: true);
        }
    }

    /// <summary>The row's menu, as on the Mac: read state first, then Mark All as Read, then Copy Ticket Number.</summary>
    private void InboxRow_ContextRequested(UIElement sender, ContextRequestedEventArgs args)
    {
        if (sender is not FrameworkElement { Tag: InboxRowItem row } element) return;
        args.Handled = true;
        var menu = new MenuFlyout();
        foreach (var item in BuildInboxMenu(row)) menu.Items.Add(item);
        if (args.TryGetPosition(element, out var point)) menu.ShowAt(element, point);
        else menu.ShowAt(element);
    }

    private IEnumerable<MenuFlyoutItemBase> BuildInboxMenu(InboxRowItem row)
    {
        yield return row.IsRead
            ? InboxMenuItem("Mark as Unread", "TicketsInboxMarkUnread", true, async () => await Inbox.MarkUnreadAsync(row))
            : InboxMenuItem("Mark as Read", "TicketsInboxMarkRead", true, async () => await Inbox.MarkReadAsync(row));
        yield return InboxMenuItem("Mark All as Read", "TicketsInboxMenuMarkAllRead", Inbox.CanMarkAllRead, async () => await Inbox.MarkAllReadAsync());
        yield return new MenuFlyoutSeparator();
        yield return InboxMenuItem("Copy Ticket Number", "TicketsInboxCopyNumber", true,
            () => { Copy(row.Item.TicketId.ToString(), "Ticket number copied"); return Task.CompletedTask; });
    }

    private static MenuFlyoutItem InboxMenuItem(string text, string automationId, bool enabled, Func<Task> run)
    {
        var item = new MenuFlyoutItem { Text = text, IsEnabled = enabled };
        AutomationProperties.SetAutomationId(item, automationId);
        item.Click += async (_, _) => await run();
        return item;
    }
}
