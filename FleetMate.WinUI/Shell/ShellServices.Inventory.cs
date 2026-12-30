using FleetMate.Core.Config;
using FleetMate.Core.Inventory;
using FleetMate.Core.Knowledge;
using FleetMate.Core.Models;
using FleetMate.Core.Models.Inventory;
using FleetMate.Core.Services.Inventory;
using Serilog;

namespace FleetMate.WinUI.Shell;

/// <summary>
/// The Inventory tab's services: the selected
/// inventory backend (Snipe-IT or Ledgine), the assets the Inventory tab lists, every asset for search and Devices'
/// "missing from Inventory" check, and the Handbook the asset detail's Handbook card
/// searches. Demo mode serves <see cref="InventoryDemoData"/> and calls nothing.
///
/// <code>
/// App.Services.CacheChanged += key => { if (key == "Assets") Render(); };
/// await App.Services.LoadAssetsAsync(force: true);
/// </code>
/// </summary>
public sealed partial class ShellServices
{
    private Task? _assetsLoad;
    private List<SnipeAsset> _cachedAssets = new();
    private Task? _wholeInventoryLoad;
    private List<SnipeAsset> _wholeInventory = new();
    private DateTime _wholeInventoryLoadedAt;
    private List<InventoryStatus>? _statuses;
    private Dictionary<string, List<string>>? _listboxOptions;
    private HandbookIndex? _demoHandbook;

    /// <summary>
    /// Snipe-IT: null when no Snipe-IT address is configured, when another
    /// inventory backend is selected, and always in demo mode.
    /// </summary>
    public SnipeService? Snipe { get; private set; }

    /// <summary>
    /// The selected inventory backend's asset reads and field edits: Snipe-IT
    /// (wrapping <see cref="Snipe"/>) or Ledgine. Null when it has no address, and in demo mode.
    /// </summary>
    public IInventoryAssetSource? Inventory { get; private set; }

    /// <summary>
    /// What the selected backend can do beyond reading. Demo mode has Snipe-IT's shape.
    /// </summary>
    public InventoryCapabilities InventoryCapabilities => Inventory?.Capabilities ?? InventoryCapabilities.Snipe;

    /// <summary>The selected backend's name, for messages: Snipe-IT or Ledgine.</summary>
    public string InventoryName => Config.SelectedInventoryBackend.DisplayName();

    /// <summary>The Handbook, when its repository is configured; null in demo mode.</summary>
    public HandbookStore? Handbook { get; private set; }

    /// <summary>The Handbook pages to search: the live index, or demo mode's fictional pages.</summary>
    public HandbookIndex? HandbookIndex => _demoHandbook ?? (Handbook is { IsConfigured: true } store ? store.Index : null);

    /// <summary>Raised on the UI thread when the Handbook index changes.</summary>
    public event Action? HandbookChanged;

    /// <summary>The selected inventory is configured, or demo mode has fixtures, so the Inventory tab has something to show.</summary>
    public bool IsInventoryConfigured => Inventory is { IsConfigured: true } || DemoMode;

    /// <summary>
    /// The web address assets and files link to: Snipe-IT's, or Ledgine's when
    /// its web address is configured. Null when there is none.
    /// </summary>
    public string? InventoryWebUrl => Inventory?.WebBaseUrl ?? (DemoMode ? "https://inventory.example.com" : null);

    /// <summary>An asset's hand-off block, with the selected backend's link and commands.</summary>
    public Core.Shared.AgentContext AssetContext(SnipeAsset asset) =>
        Core.Shared.AgentContexts.Asset(asset, InventoryWebUrl, Inventory?.Backend ?? InventoryBackend.Snipe);

    /// <summary>The assets the Inventory tab lists (<see cref="InventoryScope"/>), once loaded. Replaced, never changed in place; <see cref="CacheChanged"/> raises "Assets".</summary>
    public List<SnipeAsset> CachedAssets
    {
        get => _cachedAssets;
        set { _cachedAssets = value; NotifyCacheChanged(InventoryGraphCards.CacheKey); }
    }

    /// <summary>The key <see cref="CacheChanged"/> raises when <see cref="WholeInventory"/> is read.</summary>
    public const string WholeInventoryKey = "WholeInventory";

    /// <summary>
    /// Every asset in the inventory, for Devices' "Missing from Inventory"
    /// check and search. Empty until <see cref="LoadWholeInventoryAsync"/> has
    /// read it; demo mode's fixture is the same list the tab shows.
    /// </summary>
    public IReadOnlyList<SnipeAsset> WholeInventory => DemoMode ? _cachedAssets : _wholeInventory;

    /// <summary>True when <see cref="LoadWholeInventoryAsync"/> would read, or is reading.</summary>
    public bool WholeInventoryNeedsLoad => !DemoMode && Inventory is { IsConfigured: true }
        && DateTime.UtcNow - _wholeInventoryLoadedAt >= TimeSpan.FromMinutes(5);

    /// <summary>
    /// Read every asset, at most every five minutes. Concurrent callers share
    /// one read. A failure keeps what was read before.
    /// </summary>
    public Task LoadWholeInventoryAsync()
    {
        if (!WholeInventoryNeedsLoad || Inventory is not { } inventory) return Task.CompletedTask;
        if (_wholeInventoryLoad is { IsCompleted: false } running) return running;
        return _wholeInventoryLoad = LoadWholeInventoryCoreAsync(inventory);
    }

    private async Task LoadWholeInventoryCoreAsync(IInventoryAssetSource inventory)
    {
        try
        {
            _wholeInventory = await inventory.FetchAllAssetsAsync();
            _wholeInventoryLoadedAt = DateTime.UtcNow;
            NotifyCacheChanged(WholeInventoryKey);
        }
        catch (Exception ex)
        {
            Log.Warning("[inventory] Failed to load the whole inventory: {Reason}", InventoryAssetSources.Describe(ex, inventory.Backend));
        }
    }

    /// <summary>Why the assets could not be loaded, or null.</summary>
    public string? AssetsLoadError { get; private set; }

    // MARK: - Links

    /// <summary>An asset a <c>fleetmate:</c> link asked for, waiting for the Inventory tab.</summary>
    public int? PendingAssetId { get; set; }

    /// <summary>Raised after an asset link is queued, for an Inventory tab that is already showing.</summary>
    public event Action? AssetLinkRequested;

    public void RequestAssetLink(int assetId)
    {
        PendingAssetId = assetId;
        AssetLinkRequested?.Invoke();
    }

    // MARK: - Demo mode

    /// <summary>Demo mode's fixture (registered in App): fictional assets, statuses and Handbook pages.</summary>
    public void SeedInventoryDemo()
    {
        _ui ??= Microsoft.UI.Dispatching.DispatcherQueue.GetForCurrentThread();
        _cachedAssets = InventoryDemoData.Assets(DateTime.Now);
        _statuses = InventoryDemoData.StatusLabels().Select(s => new InventoryStatus(s.Id.ToString(), s.Name)).ToList();
        _listboxOptions = new();
        _demoHandbook = InventoryDemoData.Handbook();
    }

    // MARK: - Loading

    /// <summary>
    /// Load the Inventory tab's assets into <see cref="CachedAssets"/>. Concurrent callers
    /// share one load; <paramref name="force"/> skips Snipe-IT's own cache.
    /// A failure is kept in <see cref="AssetsLoadError"/>, never thrown.
    /// </summary>
    public Task LoadAssetsAsync(bool force = false)
    {
        if (DemoMode || Inventory is not { IsConfigured: true } inventory) return Task.CompletedTask;
        if (_assetsLoad is { IsCompleted: false } running) return running;
        return _assetsLoad = LoadAssetsCoreAsync(inventory, force);
    }

    private async Task LoadAssetsCoreAsync(IInventoryAssetSource inventory, bool force)
    {
        using var loading = TrackCacheLoad(InventoryGraphCards.CacheKey);
        try
        {
            var assets = await inventory.FetchInventoryAssetsAsync(forceRefresh: force);
            PostToUi(() =>
            {
                AssetsLoadError = null;
                CachedAssets = assets;
            });
            Log.Information("Loaded {Count} assets", assets.Count);
        }
        catch (Exception ex)
        {
            var reason = InventoryAssetSources.Describe(ex, inventory.Backend);
            Log.Warning("[inventory] Failed to load assets: {Reason}", reason);
            PostToUi(() =>
            {
                AssetsLoadError = reason;
                NotifyCacheChanged(InventoryGraphCards.CacheKey);
            });
        }
    }

    /// <summary>
    /// One asset by id, from the cache or else the selected inventory; null when
    /// there is none. One the tab does not list is opened without joining the
    /// list, so its counts stay right.
    /// </summary>
    public async Task<SnipeAsset?> FindAssetAsync(int id)
    {
        if (CachedAssets.FirstOrDefault(a => a.Id == id) is { } cached) return cached;
        if (Inventory == null) return null;
        return await Inventory.FetchAssetAsync(id);
    }

    /// <summary>The asset's history, newest first; demo mode's fictional events.</summary>
    public async Task<List<SnipeHistoryEntry>> GetAssetHistoryAsync(SnipeAsset asset)
    {
        if (DemoMode) return InventoryDemoData.History(asset, DateTime.Now);
        if (Inventory == null) return new();
        var rows = await Inventory.FetchHistoryAsync(asset.Id);
        return rows.Select(SnipeHistory.ToEntry).ToList();
    }

    /// <summary>
    /// The statuses the asset can take; empty when they cannot be had.
    /// Snipe-IT's are the same for every asset and fetched once; Ledgine's
    /// belong to the asset's domain.
    /// </summary>
    public async Task<IReadOnlyList<InventoryStatus>> GetStatusesAsync(int assetId)
    {
        if (_statuses != null || Inventory is not { } inventory) return _statuses ?? new();
        List<InventoryStatus> statuses;
        try
        {
            statuses = await inventory.StatusesAsync(assetId);
        }
        catch (SnipeException)
        {
            // Logged by the service; the picker shows the status as text.
            return new List<InventoryStatus>();
        }
        if (inventory.Backend == InventoryBackend.Snipe) _statuses = statuses;
        return statuses;
    }

    /// <summary>List fields' choices, by the field an edit writes; Snipe-IT's are fetched once.</summary>
    public async Task<IReadOnlyDictionary<string, List<string>>> GetFieldOptionsAsync(int assetId)
    {
        if (_listboxOptions != null || Inventory is not { } inventory) return _listboxOptions ?? new();
        var options = await inventory.FieldOptionsAsync(assetId);
        if (inventory.Backend == InventoryBackend.Snipe) _listboxOptions = options;
        return options;
    }

    // MARK: - Lifetime

    /// <summary>Build Inventory's services from the configuration. Called from the constructor, on the UI thread.</summary>
    private void InitializeInventory(FleetMateConfig config)
    {
        if (config.IsSnipeConfigured)
        {
            try
            {
                Snipe = SnipeService.FromConfig(config);
                if (Snipe.MissingCredentialReason is { } missing)
                    Log.Warning("SnipeService initialized without a credential: {Reason}", missing);
                else
                    Log.Information("SnipeService initialized ({Auth})", Snipe.UsesOidc ? "Entra SSO" : "legacy API key");
                Inventory = new SnipeAssetSource(Snipe);
            }
            catch (Exception ex)
            {
                Log.Warning(ex, "Snipe-IT could not be set up");
            }
        }
        else if (!config.UsesSnipeInventory && !string.IsNullOrWhiteSpace(config.LedgineUrl))
        {
            // Ledgine, with the operator's own Entra token for its audience.
            // Nothing here reaches Snipe-IT.
            Inventory = InventoryAssetSources.Create(config);
            Log.Information("Ledgine inventory initialized ({State})", Inventory.IsConfigured ? "ready" : "missing its audience");
        }
    }

    private void StartInventory()
    {
        _ = LoadAssetsAsync();
        // The Handbook signs in with Azure DevOps, which the Development services hold.
        Handbook = new HandbookStore(Config, async () => DevOpsSsoService is { } sso ? await sso.GetValidTokenAsync() : null);
        Handbook.Changed += (_, _) => PostToUi(() => HandbookChanged?.Invoke());
        Handbook.Start();
    }

    private void DisposeInventory()
    {
        Handbook?.Stop();
        Snipe?.Dispose();
        (Inventory as IDisposable)?.Dispose();
    }
}
