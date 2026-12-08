using FleetMate.Core.Config;
using FleetMate.Core.Models.Tickets;
using FleetMate.Core.Services.Tickets;
using FleetMate.Core.Shared;
using FleetMate.WinUI.Pages.Tickets;
using FleetMate.WinUI.Shell;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Serilog;

namespace FleetMate.WinUI.Pages;

/// <summary>
/// The right-click menu of ticket rows and board cards, as FleetMate.GUI has
/// it: the detail pane's actions without opening the ticket first. The order,
/// the enabled states and the edition rules are Core's
/// <see cref="TicketMenuPlan"/>. Assign to Me, Unassign, Status and Priority
/// save at once; Reassign, Set Parent and Create Parent open the ticket and
/// its flyout; Restart and Change Workflow open the ticket and ask once its
/// workflow is on screen. Copy and Send to Agent are absent in an edition
/// with no agent terminal. The menu opens on right click and, on a focused
/// row, with Shift+F10 or the Menu key.
/// </summary>
public sealed partial class TicketsPage
{
    /// <summary>TeamDynamix's statuses and priorities, once fetched; the loaded tickets fill in until then.</summary>
    private IReadOnlyDictionary<int, string>? _statusChoices;
    private IReadOnlyDictionary<int, string>? _priorityChoices;

    /// <summary>
    /// Send to Agent on the open ticket's header, and rows that drag out as
    /// their agent block. An edition with no agent terminal has neither.
    /// </summary>
    private void AttachAgentHandOff()
    {
        if (!AppEdition.Current.HasAgentTerminal)
        {
            AgentButton.Visibility = Visibility.Collapsed;
            return;
        }
        AgentHandOff.AttachButton(AgentButton,
            () => Detail.Ticket is { } open ? AgentContexts.Ticket(open, TicketUrl(open.Id)) : null);
        AgentHandOff.AttachDrag(TicketList,
            item => item is TicketListItem row ? AgentContexts.Ticket(row.Ticket, TicketUrl(row.Id)) : null);
    }

    private async Task WarmTicketChoicesAsync()
    {
        if (ViewModel.Tdx is not { } service || ViewModel.IsDemo) return;
        try
        {
            _statusChoices = new Dictionary<int, string>(await service.GetStatusesAsync());
            _priorityChoices = new Dictionary<int, string>(await service.GetPrioritiesAsync());
        }
        catch (Exception ex)
        {
            Log.Debug(ex, "[tickets] Could not load statuses and priorities for the ticket menu");
        }
    }

    private void Row_ContextRequested(UIElement sender, ContextRequestedEventArgs args)
    {
        if (sender is not FrameworkElement { Tag: TicketListItem row } element) return;
        args.Handled = true;
        var menu = new MenuFlyout();
        foreach (var item in BuildTicketMenu(row.Ticket, element)) menu.Items.Add(item);
        if (args.TryGetPosition(element, out var point)) menu.ShowAt(element, point);
        else menu.ShowAt(element);
    }

    /// <summary>The menu's items for one ticket; the cached copy is the freshest the list has.</summary>
    private List<MenuFlyoutItemBase> BuildTicketMenu(TdxTicket rowTicket, FrameworkElement anchor)
    {
        var ticket = ViewModel.Loaded.FirstOrDefault(t => t.Id == rowTicket.Id) ?? rowTicket;
        if (_statusChoices == null || _priorityChoices == null) _ = WarmTicketChoicesAsync();

        var loaded = ViewModel.Loaded;
        var plan = TicketMenuPlan.Build(
            ticket,
            ViewModel.Me?.Uid,
            !AppEdition.Current.HasAgentTerminal,
            canWrite: ViewModel.Tdx != null && !ViewModel.IsDemo,
            hasWebUrl: App.Services.Config.Tdx?.GetTicketWebUrl(ticket.Id) != null,
            TicketMenuPlan.Known(_statusChoices, loaded.Select(t => ((int?)t.StatusId, t.StatusName))),
            TicketMenuPlan.Known(_priorityChoices, loaded.Select(t => (t.PriorityId, t.PriorityName))));

        var items = new List<MenuFlyoutItemBase>();
        foreach (var entry in plan) items.Add(ToMenuItem(entry, ticket, anchor));
        if (TicketsToolbarRules.ShowsFoldControls(ViewModel.ViewMode))
        {
            items.Add(new MenuFlyoutSeparator());
            items.Add(Item("Expand All", null, "TicketMenu_ExpandAll", true, ViewModel.ExpandAll));
            items.Add(Item("Collapse All", null, "TicketMenu_CollapseAll", true, ViewModel.CollapseAll));
        }
        return items;
    }

    private MenuFlyoutItemBase ToMenuItem(TicketMenuEntry entry, TdxTicket ticket, FrameworkElement anchor)
    {
        if (entry.IsSeparator) return new MenuFlyoutSeparator();

        // As on the Mac, the open ticket's unsaved picks hold off the menu's
        // immediate saves, so neither change overwrites the other.
        var heldBack = Detail.HasEdits && Detail.Ticket?.Id == ticket.Id
            && entry.Command is TicketMenuCommand.Status or TicketMenuCommand.Priority
                or TicketMenuCommand.AssignToMe or TicketMenuCommand.Unassign;
        var enabled = entry.IsEnabled && !heldBack;

        if (entry.Choices is { } choices)
        {
            var field = entry.Command == TicketMenuCommand.Status ? TicketDetailFields.Status : TicketDetailFields.Priority;
            var sub = new MenuFlyoutSubItem { Text = entry.Header, IsEnabled = enabled };
            AutomationProperties.SetAutomationId(sub, entry.AutomationId);
            foreach (var choice in choices)
            {
                // Checkable, so screen readers hear which value is current; the
                // menu is rebuilt each time it opens, so a click never leaves it toggled.
                var pick = new ToggleMenuFlyoutItem { Text = choice.Name, IsChecked = choice.IsCurrent };
                AutomationProperties.SetAutomationId(pick, $"{entry.AutomationId}_{choice.Id}");
                pick.Click += async (_, _) => await UpdateTicketFieldAsync(ticket.Id, field, choice.Id);
                sub.Items.Add(pick);
            }
            return sub;
        }
        return Item(entry.Header, Glyph(entry.Command), entry.AutomationId, enabled,
            () => ExecuteTicketMenu(entry.Command!.Value, ticket, anchor));
    }

    private static MenuFlyoutItem Item(string text, string? glyph, string automationId, bool enabled, Action action)
    {
        var item = new MenuFlyoutItem { Text = text, IsEnabled = enabled };
        if (glyph != null) item.Icon = new FontIcon { Glyph = glyph };
        AutomationProperties.SetAutomationId(item, automationId);
        item.Click += (_, _) => action();
        return item;
    }

    private static string? Glyph(TicketMenuCommand? command) => command switch
    {
        TicketMenuCommand.OpenInWeb => "",
        TicketMenuCommand.CopyNumber or TicketMenuCommand.CopyTitle => "",
        TicketMenuCommand.CopyLink => "",
        TicketMenuCommand.AssignToMe => "",
        TicketMenuCommand.Reassign => "",
        TicketMenuCommand.Unassign => "",
        TicketMenuCommand.SetParent => "",
        TicketMenuCommand.CreateParent => "",
        TicketMenuCommand.Refresh => "",
        TicketMenuCommand.CopyForAgent => AgentContextLabels.CopyGlyph,
        TicketMenuCommand.SendToAgent => AgentContextLabels.SendGlyph,
        TicketMenuCommand.RestartWorkflow => "",
        TicketMenuCommand.ChangeWorkflow => "",
        _ => null,
    };

    private async void ExecuteTicketMenu(TicketMenuCommand command, TdxTicket ticket, FrameworkElement anchor)
    {
        switch (command)
        {
            case TicketMenuCommand.OpenInWeb:
                await OpenInBrowserAsync(ticket.Id);
                break;
            case TicketMenuCommand.CopyNumber:
                Copy(ticket.Id.ToString(), "Ticket number copied");
                break;
            case TicketMenuCommand.CopyLink:
                CopyLink(ticket.Id);
                break;
            case TicketMenuCommand.CopyTitle:
                Copy(ticket.Title ?? "", "Ticket title copied");
                break;
            case TicketMenuCommand.AssignToMe:
                if (ViewModel.Me is { Uid: { } uid } me) await SetResponsibleAsync(ticket.Id, uid, me.DisplayName);
                break;
            case TicketMenuCommand.Unassign:
                await SetResponsibleAsync(ticket.Id, null, null);
                break;
            case TicketMenuCommand.Reassign:
                await OpenTicketWithFlyoutAsync(ticket, ReassignButton);
                break;
            case TicketMenuCommand.SetParent:
            case TicketMenuCommand.CreateParent:
                await OpenTicketWithFlyoutAsync(ticket, ParentButton);
                break;
            case TicketMenuCommand.RestartWorkflow:
                await RequestWorkflowChangeAsync(ticket, TicketWorkflowChangeKind.Restart);
                break;
            case TicketMenuCommand.ChangeWorkflow:
                await RequestWorkflowChangeAsync(ticket, TicketWorkflowChangeKind.Replace);
                break;
            case TicketMenuCommand.Refresh:
                await RefreshTicketAsync(ticket.Id);
                break;
            case TicketMenuCommand.CopyForAgent:
                AgentHandOff.Copy([AgentContexts.Ticket(ticket, TicketUrl(ticket.Id))], anchor);
                break;
            case TicketMenuCommand.SendToAgent:
                AgentHandOff.Send([AgentContexts.Ticket(ticket, TicketUrl(ticket.Id))], anchor);
                break;
        }
    }

    private static string? TicketUrl(int ticketId) => App.Services.Config.Tdx?.GetTicketWebUrl(ticketId);

    /// <summary>The ticket's detail with one of its flyouts open, once the pane has laid out.</summary>
    private async Task OpenTicketWithFlyoutAsync(TdxTicket ticket, Button button)
    {
        if (Detail.Ticket?.Id != ticket.Id || !_detailOpen) await OpenTicketAsync(ticket);
        // The flyout waits for the menu to close and the pane to lay out, so it is not dismissed as it opens.
        await Task.Delay(120);
        if (Detail.Ticket?.Id != ticket.Id || !button.IsEnabled) return;
        button.StartBringIntoView();
        button.Flyout?.ShowAt(button);
    }

    /// <summary>Re-fetch one ticket into the list, and into the detail pane when it is open there.</summary>
    private async Task RefreshTicketAsync(int ticketId)
    {
        if (ViewModel.Tdx is not { } service || ViewModel.IsDemo) return;
        var fresh = await service.GetTicketAsync(ticketId);
        if (fresh == null)
        {
            ShowAction($"Could not reload #{ticketId}. See the log for the response.", InfoBarSeverity.Warning, open: true);
            return;
        }
        ViewModel.Replace(fresh);
        if (Detail.Ticket?.Id == ticketId) await OpenTicketAsync(fresh);
    }

    // MARK: - Writes from the menu

    /// <summary>
    /// Save one field at once from the menu (Status or Priority), as the Mac's
    /// menu does, then redraw the list and, when open there, the detail pane.
    /// Nothing is sent when the ticket already holds the value. The detail
    /// pane's own pickers wait for Save instead.
    /// </summary>
    private async Task UpdateTicketFieldAsync(int ticketId, string field, object value)
    {
        if (ViewModel.Tdx is not { } service || ViewModel.IsDemo) return;
        var basis = Detail.Ticket?.Id == ticketId ? Detail.Ticket : ViewModel.Loaded.FirstOrDefault(t => t.Id == ticketId);
        var update = TicketDetailFields.Change(basis, field, value);
        if (update == null) return;

        var label = TicketDetailFields.Label(field);
        var updated = await service.UpdateTicketAsync(ticketId, update);
        if (updated == null)
        {
            ShowAction($"TeamDynamix did not accept the {label} of #{ticketId}. See the log for the response.", InfoBarSeverity.Warning, open: true);
            return;
        }
        await TicketChangedAsync(updated, $"Changed the {label} of #{ticketId}");
    }

    /// <summary>
    /// Make <paramref name="uid"/> the ticket's responsible, or clear it with
    /// null. The PATCH sends no notification.
    /// </summary>
    private async Task SetResponsibleAsync(int ticketId, Guid? uid, string? name)
    {
        if (ViewModel.Tdx is not { } service || ViewModel.IsDemo) return;
        // TDX clears the responsible on an empty UID, as the board drop does.
        var updated = await service.UpdateTicketAsync(ticketId, new Dictionary<string, object?>
        {
            ["ResponsibleUid"] = uid?.ToString() ?? "",
        });
        if (updated == null)
        {
            ShowAction("TeamDynamix did not accept the change. See the log for the response.", InfoBarSeverity.Warning, open: true);
            return;
        }
        await TicketChangedAsync(updated, uid == null ? "Unassigned" : $"Reassigned to {updated.ResponsibleFullName ?? name}");
    }

    /// <summary>A write landed: the list and board redraw, and the open ticket shows the new copy.</summary>
    private async Task TicketChangedAsync(TdxTicket updated, string done)
    {
        ViewModel.Replace(updated);
        if (Detail.Ticket?.Id == updated.Id && Reader is { } reader) await Detail.OpenAsync(reader, updated);
        if (Detail.Ticket?.Id == updated.Id) ShowAction(done, InfoBarSeverity.Success);
    }
}
