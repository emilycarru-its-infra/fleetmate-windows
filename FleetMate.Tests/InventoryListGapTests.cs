using FleetMate.Commands.Inventory;
using FleetMate.Core.Services.Inventory;
using Xunit;

namespace FleetMate.Tests;

/// <summary>
/// Snipe-IT's lists carry a count per row, a licence's product key and a store
/// order's shipment. Ledgine keeps each in a read of its own, and the inventory
/// command names them so nothing a Snipe-IT list showed is out of reach.
/// </summary>
public class InventoryListGapTests
{
    [Theory]
    [InlineData("people", "counts", "GET", "counts/person")]
    [InlineData("statuses", "counts", "GET", "counts/status")]
    [InlineData("categories", "counts", "GET", "counts/class")]
    [InlineData("people", "licenses", "GET", "license-seats?person_id={id}")]
    [InlineData("licenses", "product-key", "POST", "licenses/{id}/product-key")]
    [InlineData("store", "shipment", "POST", "store/approvals/{id}/shipment")]
    public void LedgineAnswersWhatASnipeListShowed(string group, string name, string method, string path) =>
        Assert.Equal((method, path), InventoryCommand.RouteFor(group, name, InventoryBackend.Ledgine));

    [Theory]
    [InlineData("people", "counts")]
    [InlineData("statuses", "counts")]
    [InlineData("categories", "counts")]
    [InlineData("licenses", "product-key")]
    public void SnipeHasNoSeparateReadForWhatItsListsCarry(string group, string name) =>
        Assert.Null(InventoryCommand.RouteFor(group, name, InventoryBackend.Snipe));

    [Fact]
    public void TheProductKeyIsNeverReadWithAGet()
    {
        // Ledgine records each reveal, so the key is a POST on one licence and
        // no list or show route may carry it.
        Assert.Equal("POST", InventoryCommand.RouteFor("licenses", "product-key", InventoryBackend.Ledgine)?.Method);
        Assert.Equal(("GET", "licenses"), InventoryCommand.RouteFor("licenses", "list", InventoryBackend.Ledgine));
    }

    [Fact]
    public void SnipeKeepsItsOwnShipmentAndLicenceRoutes()
    {
        Assert.Equal(("POST", "store-orders/{id}/shipment"), InventoryCommand.RouteFor("store", "shipment", InventoryBackend.Snipe));
        Assert.Equal(("GET", "users/{id}/licenses"), InventoryCommand.RouteFor("people", "licenses", InventoryBackend.Snipe));
    }
}
