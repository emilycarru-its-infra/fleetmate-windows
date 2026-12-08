using Xunit;

namespace FleetMate.Tests;

public sealed class TicketInboxPopoverTests
{
    [Theory]
    [InlineData(360, 1600, true, 360)]
    [InlineData(360, 900, true, 266)]
    [InlineData(500, 1000, false, 482)]
    [InlineData(9999, 3000, false, 640)]
    [InlineData(10, 3000, false, 260)]
    public void SidebarWidthLeavesTheWorkspaceItsRoom(double preferred, double page, bool detail, double expected) =>
        Assert.Equal(expected, FleetMate.Core.Models.Tickets.TicketsToolbarRules.InboxSidebarWidth(preferred, page, detail));
}
