using FleetMate.Core.Models.Tickets;
using Xunit;

namespace FleetMate.Tests;

/// <summary>How an outline row reads: its child-count hint and the fields the template shows.</summary>
public class TicketRowViewModelTests
{
    private static TicketRow Row(int childCount = 0, bool expanded = true) => new()
    {
        Ticket = new TdxTicket { Id = 1, Title = "Printer jam" },
        ChildCount = childCount,
        IsExpanded = expanded,
    };

    [Theory]
    [InlineData(1, "1 child ticket")]
    [InlineData(3, "3 child tickets")]
    public void ChildCountTooltipReadsNaturally(int count, string expected)
    {
        Assert.Equal(expected, TicketRowText.ChildCountTooltip(Row(childCount: count)));
    }

    [Fact]
    public void SurfacesAgeAndIdleTimeSeparately()
    {
        var ticket = new TdxTicket { Id = 1, DaysOld = 400, ModifiedDate = DateTime.UtcNow.AddDays(-3) };

        Assert.Equal("400d", ticket.AgeLabel());
        Assert.Equal("3d", ticket.LastActivityLabel());
    }
}

/// <summary>
/// The fold interactions the page performs on the shared collapse set. Exercised
/// through the Core helpers the page calls, since the page itself needs a
/// Dispatcher.
/// </summary>
public class TicketOutlineInteractionTests
{
    private static TdxTicket T(int id, int? parent = null) => new() { Id = id, ParentId = parent ?? 0 };

    private static readonly TdxTicket[] Sample =
    {
        T(1), T(2, 1), T(3, 2), T(4),
    };

    [Fact]
    public void TogglingAParentHidesAndRestoresItsSubtree()
    {
        var collapsed = new HashSet<int>();
        var tree = TicketHierarchy.Build(Sample);

        Assert.Equal(4, TicketHierarchy.Flatten(tree, collapsed).Count);

        collapsed.Add(1);
        Assert.Equal(new[] { 1, 4 }, TicketHierarchy.Flatten(tree, collapsed).Select(r => r.Id));

        collapsed.Remove(1);
        Assert.Equal(4, TicketHierarchy.Flatten(tree, collapsed).Count);
    }

    [Fact]
    public void ExpandingAncestorsRevealsADeepChild()
    {
        // A deep link to a child lands on nothing if an ancestor is folded, so
        // the page walks the parent chain and unfolds it first.
        var collapsed = new HashSet<int> { 1, 2 };
        var byId = Sample.ToDictionary(t => t.Id);

        var cursor = TicketHierarchy.ParentTicketId(byId[3]);
        var guard = new HashSet<int>();
        while (cursor is { } parentId && guard.Add(parentId))
        {
            collapsed.Remove(parentId);
            cursor = byId.TryGetValue(parentId, out var parent)
                ? TicketHierarchy.ParentTicketId(parent)
                : null;
        }

        var visible = TicketHierarchy.Flatten(TicketHierarchy.Build(Sample), collapsed).Select(r => r.Id);
        Assert.Contains(3, visible);
    }

    [Fact]
    public void RevealTerminatesOnACyclicParentChain()
    {
        // The same guard that stops Build recursing has to stop the reveal walk,
        // or a deep link into cyclic data hangs the UI thread.
        var cyclic = new[] { T(1, 2), T(2, 1) };
        var byId = cyclic.ToDictionary(t => t.Id);

        var collapsed = new HashSet<int> { 1, 2 };
        var cursor = TicketHierarchy.ParentTicketId(byId[1]);
        var guard = new HashSet<int>();
        var iterations = 0;

        while (cursor is { } parentId && guard.Add(parentId))
        {
            if (++iterations > 100) break;
            collapsed.Remove(parentId);
            cursor = byId.TryGetValue(parentId, out var parent)
                ? TicketHierarchy.ParentTicketId(parent)
                : null;
        }

        Assert.True(iterations <= 2);
    }

    [Fact]
    public void CollapseAllThenExpandAllRoundTrips()
    {
        var tree = TicketHierarchy.Build(Sample);

        var collapsed = TicketHierarchy.AllParentIds(tree);
        Assert.Equal(new[] { 1, 4 }, TicketHierarchy.Flatten(tree, collapsed).Select(r => r.Id));

        collapsed.Clear();
        Assert.Equal(4, TicketHierarchy.Flatten(tree, collapsed).Count);
    }

    [Fact]
    public void BoardColumnsNestWithinThemselves()
    {
        // Grouped by status, a child whose parent is in another column has no
        // parent to nest under and renders as a root — the honest reading.
        var open = new[] { T(1), T(2, 1) };
        var closed = new[] { T(3, 2) };

        var openRows = TicketHierarchy.Flatten(TicketHierarchy.Build(open), new HashSet<int>());
        var closedRows = TicketHierarchy.Flatten(TicketHierarchy.Build(closed), new HashSet<int>());

        Assert.Equal(new[] { 0, 1 }, openRows.Select(r => r.Depth));
        Assert.Equal(new[] { 0 }, closedRows.Select(r => r.Depth));
    }

    [Fact]
    public void CollapseStateIsSharedAcrossViews()
    {
        // One set, not one per view: switching modes must not silently
        // re-expand everything the operator folded.
        var collapsed = new HashSet<int> { 1 };

        var listRows = TicketHierarchy.Flatten(TicketHierarchy.Build(Sample), collapsed);
        var boardRows = TicketHierarchy.Flatten(
            TicketHierarchy.Build(Sample.Where(t => t.Id != 4)), collapsed);

        Assert.DoesNotContain(2, listRows.Select(r => r.Id));
        Assert.DoesNotContain(2, boardRows.Select(r => r.Id));
    }
}
