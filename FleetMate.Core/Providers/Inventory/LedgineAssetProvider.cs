using FleetMate.Core.Config;
using FleetMate.Core.Models.Inventory;
using FleetMate.Core.Services.Inventory;

namespace FleetMate.Core.Providers.Inventory;

/// <summary>
/// Ledgine items through the unified <see cref="IAssetProvider"/> interface,
/// over the same <see cref="LedgineInventoryService"/> the apps and the CLI
/// use. Mirrors LedgineAssetProvider.swift.
/// </summary>
public sealed class LedgineAssetProvider : IAssetProvider
{
    private readonly LedgineInventoryService _service;

    public string ProviderId => "ledgine";
    public string ProviderName => "Ledgine";
    public bool IsEnabled => _service.IsConfigured;

    public LedgineAssetProvider(FleetMateConfig config, IInventoryTransport? transport = null) =>
        _service = new LedgineInventoryService(config, transport);

    public async Task<bool> AuthenticateAsync(CancellationToken ct = default)
    {
        try
        {
            await _service.SignedInPersonAsync();
            return true;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return false;
        }
    }

    public async Task<List<UnifiedAsset>> ListAssetsAsync(AssetFilter? filter = null, CancellationToken ct = default)
    {
        var assets = string.IsNullOrWhiteSpace(filter?.SearchQuery)
            ? await _service.FetchAllAssetsAsync()
            : await _service.SearchAssetsAsync(filter!.SearchQuery!, LedgineInventoryService.PageSize);
        return assets.Select(ToUnified).ToList();
    }

    public async Task<UnifiedAsset?> GetAssetAsync(string assetId, CancellationToken ct = default) =>
        int.TryParse(assetId, out var number) && await _service.FetchAssetAsync(number) is { } asset ? ToUnified(asset) : null;

    public async Task<UnifiedAsset?> GetAssetByTagAsync(string assetTag, CancellationToken ct = default) =>
        await _service.FetchAssetByTagAsync(assetTag) is { } asset ? ToUnified(asset) : null;

    public async Task<List<UnifiedAsset>> SearchAssetsAsync(string query, CancellationToken ct = default) =>
        (await _service.SearchAssetsAsync(query, LedgineInventoryService.PageSize)).Select(ToUnified).ToList();

    /// <summary>The mapped item as a unified asset; its id is the item's number.</summary>
    public static UnifiedAsset ToUnified(SnipeAsset a) => new()
    {
        Id = a.Id.ToString(),
        ProviderId = "ledgine",
        AssetTag = a.AssetTag,
        Name = a.Name,
        Serial = a.Serial,
        ModelName = a.Model?.Name,
        CategoryName = a.Category?.Name,
        StatusLabel = a.StatusLabel?.Name,
        AssignedTo = a.AssignedTo?.Name,
        LocationName = a.Location?.Name ?? a.RtdLocation?.Name,
        PurchaseDate = DateTime.TryParse(a.PurchaseDate?.Date, out var pd) ? pd : null,
        PurchaseCost = decimal.TryParse(a.PurchaseCost, System.Globalization.NumberStyles.Number,
            System.Globalization.CultureInfo.InvariantCulture, out var pc) ? pc : null,
        Notes = a.Notes,
        CustomFields = a.CustomFields?.ToDictionary(kv => kv.Key, kv => kv.Value?.Value ?? ""),
    };
}

/// <summary>The asset provider for the selected inventory backend.</summary>
public static class InventoryAssetProviders
{
    /// <summary>Snipe-IT by default; Ledgine when <c>inventory_backend</c> is ledgine or cellarum.</summary>
    public static IAssetProvider Create(FleetMateConfig config, IInventoryTransport? ledgineTransport = null) =>
        config.UsesSnipeInventory
            ? new SnipeAssetProvider(SnipeService.FromConfig(config))
            : new LedgineAssetProvider(config, ledgineTransport);
}
