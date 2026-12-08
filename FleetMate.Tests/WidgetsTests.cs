using FleetMate.Core.Shared;
using FleetMate.Core.Models.Tickets;
using Xunit;

namespace FleetMate.Tests;

/// <summary>The per-tab Widgets section: row layout, treemap geometry, and which tabs get which data.</summary>
public class WidgetsTests
{
    [Fact]
    public void Rows_FillWidthWhileEachUnitStaysAtLeastMinimum()
    {
        // 1000px fits floor((1000+12)/(240+12)) = 4 units per row. Five
        // units need two rows, balanced two and three rather than three and
        // a stretched leftover.
        var rows = WidgetRowPacking.RowsFor(new[] { 1, 1, 1, 2 }, 1000);
        Assert.Equal(new[] { new[] { 0, 1 }, new[] { 2, 3 } }, rows.Select(r => r.ToArray()));

        Assert.Single(WidgetRowPacking.RowsFor(new[] { 1, 1, 2 }, 1000));
    }

    [Theory]
    [InlineData(1000)]
    [InlineData(1200)]
    [InlineData(600)]
    public void Rows_SingleRowKeepsTheTicketCardsTogetherWhereTheyWouldWrap(double width)
    {
        // The Tickets strip: the figures card and five charts.
        var units = new[] { 1, 1, 1, 1, 1, 1 };

        Assert.True(WidgetRowPacking.RowsFor(units, width).Count > 1);
        var row = Assert.Single(WidgetRowPacking.RowsFor(units, width, singleRow: true));
        Assert.Equal(new[] { 0, 1, 2, 3, 4, 5 }, row);
        Assert.Empty(WidgetRowPacking.RowsFor(Array.Empty<int>(), width, singleRow: true));
    }

    [Fact]
    public void Rows_NarrowWindowGivesOneCardPerRow()
    {
        var rows = WidgetRowPacking.RowsFor(new[] { 1, 2, 1 }, 300);
        Assert.Equal(3, rows.Count);
    }

    [Fact]
    public void Treemap_TilesCoverTheBoundsLargestFirst()
    {
        var slices = new[] { new ChartSlice("Windows", 60), new ChartSlice("macOS", 30), new ChartSlice("iOS", 10), new ChartSlice("None", 0) };
        var rects = TreemapLayout.Tiles(slices, 0, 0, 400, 100);

        Assert.Equal(new[] { "Windows", "macOS", "iOS" }, rects.Select(r => r.Slice.Label));
        Assert.Equal(40000, rects.Sum(r => r.Width * r.Height), 3);
        Assert.Equal(240, rects[0].Width, 3);
    }

    [Theory]
    [InlineData("Development", true)]
    [InlineData("Projects", true)]
    [InlineData("Devices", true)]
    [InlineData("Inventory", true)]
    [InlineData("Tickets", true)]
    [InlineData("Identity", false)]
    [InlineData("Manage", false)]
    public void OnlyFiveTabsHaveWidgets(string tab, bool expected) =>
        Assert.Equal(expected, WidgetTabs.HasWidgets(tab));

    [Theory]
    [InlineData("Devices", "Devices", true)]
    [InlineData("Devices", "Assets", false)]
    [InlineData("Projects", "Issues", true)]
    [InlineData("Development", "Runs", true)]
    [InlineData("Development", "Commits", true)]
    public void RedrawOnlyForTheTabsOwnData(string tab, string key, bool expected) =>
        Assert.Equal(expected, WidgetTabs.DependsOn(tab, key));

    [Theory]
    [InlineData("In Process", true)]
    [InlineData("New", true)]
    [InlineData(null, true)]
    [InlineData("Closed", false)]
    [InlineData("cancelled", false)]
    [InlineData("Canceled", false)]
    public void TicketIsActiveUnlessClosedByName(string? status, bool expected) =>
        Assert.Equal(expected, TicketStats.IsActiveByStatusName(status));

    [Theory]
    [InlineData("Resolved", true)]
    [InlineData("Completed", true)]
    [InlineData("closed", true)]
    [InlineData("Active", false)]
    [InlineData("New", false)]
    public void ResolvedWorkIsFinished(string state, bool expected) =>
        Assert.Equal(expected, FleetMate.Core.Models.Projects.ProjectsGraphCards.IsClosed(state));

    [Fact]
    public void CollapsedStateKeyMatchesMacOS() =>
        Assert.Equal("widgets.collapsed.Devices", WidgetVisibility.PersistenceKey("Devices"));
}
