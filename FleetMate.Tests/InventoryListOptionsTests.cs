using FleetMate.Core.Models.Inventory;
using Xunit;

namespace FleetMate.Tests;

public class InventoryListOptionsTests
{
    [Fact]
    public void EveryColumnShowsByDefault()
    {
        var columns = new InventoryColumns();
        Assert.Equal(InventoryColumns.All, columns.Visible);
        Assert.Contains("Location", InventoryColumns.All);
    }

    [Fact]
    public void HidingKeepsDisplayOrderAndTheLastColumnStays()
    {
        var columns = new InventoryColumns(new[] { "Serial", "Asset Tag" });
        Assert.Equal(new[] { "Asset Tag", "Serial" }, columns.Visible);

        Assert.True(columns.Set("Serial", false));
        Assert.False(columns.Set("Asset Tag", false));
        Assert.Equal(new[] { "Asset Tag" }, columns.Visible);

        Assert.True(columns.Set("Location", true));
        Assert.Equal(new[] { "Asset Tag", "Location" }, columns.Visible);
        Assert.False(columns.Set("Not A Column", true));
    }

    [Fact]
    public void SavedChoiceRoundTripsAndBadFilesFallBackToEverything()
    {
        var dir = Path.Combine(Path.GetTempPath(), "fm-inv-" + Guid.NewGuid().ToString("N"));
        var path = Path.Combine(dir, "inventory-columns.json");
        try
        {
            var columns = new InventoryColumns();
            columns.Set("Usage", false);
            columns.Set("Area", false);
            columns.Save(path);

            var loaded = InventoryColumns.Load(path);
            Assert.False(loaded.IsVisible("Usage"));
            Assert.False(loaded.IsVisible("Area"));
            Assert.True(loaded.IsVisible("Location"));

            File.WriteAllText(path, "{ not json");
            Assert.Equal(InventoryColumns.All, InventoryColumns.Load(path).Visible);
            Assert.Equal(InventoryColumns.All, InventoryColumns.Load(Path.Combine(dir, "missing.json")).Visible);

            // Unknown names (an older or newer build's columns) are dropped.
            File.WriteAllText(path, "[\"Retired Column\"]");
            Assert.Equal(InventoryColumns.All, InventoryColumns.Load(path).Visible);
        }
        finally
        {
            if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true);
        }
    }

    private static SnipeAsset At(string? location) =>
        new() { AssetTag = "T" + location, Location = location == null ? null : new SnipeRef { Name = location } };

    [Fact]
    public void LocationOptionsAreDistinctSortedAndDecoded()
    {
        var assets = new[] { At("Room B"), At("room a"), At("Room B"), At(null), At(""), At("Studio &amp; Lab") };
        Assert.Equal(new[] { "All", "room a", "Room B", "Studio & Lab" }, AssetLocationFilter.Options(assets));
    }

    [Fact]
    public void LocationFilterMatchesExactlyAndExcludesAssetsWithoutOne()
    {
        Assert.True(AssetLocationFilter.Matches(At("Room B"), "Room B"));
        Assert.False(AssetLocationFilter.Matches(At("Room B"), "Room A"));
        Assert.False(AssetLocationFilter.Matches(At(null), "Room A"));
        Assert.True(AssetLocationFilter.Matches(At(null), AssetLocationFilter.All));
        Assert.True(AssetLocationFilter.Matches(At(null), null));
    }
}

/// <summary>The Inventory detail's backend tooltips and which asset the detail follows in a multi-selection.</summary>
public class InventoryMultiSelectTests
{
    [Fact]
    public void TooltipsNameTheBackend()
    {
        Assert.Equal("Open in Ledgine", FleetMate.Core.Inventory.AssetDetailLayout.OpenToolTip("Ledgine"));
        Assert.Equal("Check the asset in and out to another person", FleetMate.Core.Inventory.AssetDetailLayout.ReAllocateToolTip(true, "Snipe-IT"));
        Assert.Equal("Re-allocation is not available from FleetMate on Ledgine yet", FleetMate.Core.Inventory.AssetDetailLayout.ReAllocateToolTip(false, "Ledgine"));
    }

    [Fact]
    public void TheDetailFollowsTheAssetJustClicked()
    {
        var show = FleetMate.Core.Inventory.AssetDetailLayout.DetailAfterSelection;
        Assert.Null(show(new int[0], new int[0], 1));
        Assert.Equal(4, show(new[] { 4 }, new[] { 4 }, null));
        Assert.Equal(7, show(new[] { 4, 5, 7 }, new[] { 5, 7 }, 4));
        Assert.Equal(4, show(new[] { 4, 5 }, new int[0], 4));
        Assert.Equal(5, show(new[] { 5, 6 }, new int[0], 4));
    }
}
