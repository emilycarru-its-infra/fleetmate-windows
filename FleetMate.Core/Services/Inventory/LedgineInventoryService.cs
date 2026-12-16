using System.Net;
using System.Text;
using System.Text.Json;
using FleetMate.Core.Config;
using FleetMate.Core.Models.Inventory;

namespace FleetMate.Core.Services.Inventory;

/// <summary>
/// Asset reads and field edits against Ledgine, for the Inventory tab, the
/// activity feed, the sign-in and status checks and the wipe command's
/// inventory query. Mirrors LedgineInventoryService.swift.
///
/// It signs in the way <c>fleetmate inventory</c> does on Ledgine: a bearer
/// token for <c>cellarum_oidc_audience</c> minted off the operator's own
/// sign-in, or the scoped key when no audience is set. No other secret is
/// involved, and nothing here talks to Snipe-IT.
/// </summary>
public sealed class LedgineInventoryService : IInventoryAssetSource, IDisposable
{
    /// <summary>Ledgine lists at most this many rows a page.</summary>
    public const int PageSize = 500;

    private readonly IInventoryTransport? _transport;
    private readonly string? _setupProblem;
    private readonly bool _ownsTransport;

    public LedgineInventoryService(FleetMateConfig config, IInventoryTransport? transport = null)
    {
        if (transport != null)
        {
            _transport = transport;
            return;
        }
        try
        {
            _transport = new InventoryApi(config, InventoryBackend.Cellarum);
            _ownsTransport = true;
        }
        catch (Exception ex)
        {
            // No URL, no audience or key, or an address that does not parse.
            _setupProblem = ex.Message;
        }
    }

    public InventoryBackend Backend => InventoryBackend.Cellarum;
    public bool IsConfigured => _transport != null;
    public InventoryCapabilities Capabilities => InventoryCapabilities.Ledgine;

    /// <summary>
    /// No link: FleetMate knows Ledgine's API root, not where its web app is
    /// served, so it offers no "Open in" button rather than guess one.
    /// </summary>
    public string? WebUrl(int assetId) => null;

    public string? WebBaseUrl => null;

    // MARK: Reads

    public async Task<List<SnipeAsset>> FetchAllAssetsAsync(bool forceRefresh = false) =>
        (await AllPagesAsync("items")).Select(LedgineAssetMapping.Asset).OfType<SnipeAsset>().ToList();

    public async Task<SnipeAsset?> FetchAssetAsync(int id) =>
        await ObjectAsync($"items/{id}") is { } item ? LedgineAssetMapping.Asset(item) : null;

    public Task<SnipeAsset?> FetchAssetByTagAsync(string tag) => LookupAsync("tag", tag);

    public Task<SnipeAsset?> FetchAssetBySerialAsync(string serial) => LookupAsync("serial", serial);

    public async Task<List<SnipeAsset>> SearchAssetsAsync(string query, int limit) =>
        LedgineAssetMapping.Assets(await ListAsync("items", Query(("q", query), ("limit", Limit(limit)))));

    public async Task<List<SnipeActivity>> FetchHistoryAsync(int assetId) =>
        LedgineAssetMapping.Activities(await ListAsync($"items/{assetId}/events", Query(("limit", PageSize.ToString()))));

    public async Task<List<SnipeActivity>> FetchActivityAsync(int limit) =>
        LedgineAssetMapping.Activities(await ListAsync("events", Query(("subject_type", "item"), ("limit", Limit(limit)))));

    public async Task<InventoryTargetLookup> TargetSerialsAsync(string? location, string? model)
    {
        var query = new List<KeyValuePair<string, string>>();
        if (!string.IsNullOrEmpty(location))
        {
            if (await ResolveAsync(location, "locations", "name", "path") is not { } id)
                return new InventoryTargetLookup.NoLocation(location);
            query.Add(new("location", id));
        }
        if (!string.IsNullOrEmpty(model))
        {
            if (await ResolveAsync(model, "models", "name") is not { } id)
                return new InventoryTargetLookup.NoModel(model);
            query.Add(new("model", id));
        }
        var items = await AllPagesAsync("items", query);
        var serials = items.Select(i => LedgineAssetMapping.Str(LedgineAssetMapping.Get(i, "serial"))).OfType<string>().ToList();
        return new InventoryTargetLookup.Serials(serials, items.Count - serials.Count);
    }

    // MARK: Writes

    /// <summary>
    /// PATCH one field. Ledgine takes a change only with the item's current
    /// entity tag, so the item is read first and its ETag sent as If-Match.
    /// </summary>
    public async Task<string?> UpdateFieldAsync(int assetId, string field, string value)
    {
        if (LedgineAssetMapping.PatchBody(field, value) is not { } body)
            return "This field cannot be edited from FleetMate on Ledgine.";
        var transport = Ready();
        var current = await transport.SendAsync("GET", $"items/{assetId}");
        if (string.IsNullOrEmpty(current.ETag))
            return "Ledgine did not return a version for this item, so the change was not sent.";
        using var content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json");
        await transport.SendAsync("PATCH", $"items/{assetId}", content: content,
            headers: new Dictionary<string, string> { ["If-Match"] = current.ETag });
        return null;
    }

    // MARK: Sign-in and status

    /// <summary>Who the operator is to Ledgine (<c>GET me</c>): the sign-in and status probe.</summary>
    public async Task<string?> SignedInPersonAsync()
    {
        if (await ObjectAsync("me") is not { } me) return null;
        var person = LedgineAssetMapping.Get(me, "person");
        return LedgineAssetMapping.Str(LedgineAssetMapping.Get(person, "name"))
            ?? LedgineAssetMapping.Str(LedgineAssetMapping.Get(person, "email"));
    }

    /// <summary>
    /// Counts for <c>fleetmate status</c>: every item, those in use, in stock
    /// and retired (Ledgine's stages behind Snipe-IT's deployed, ready and
    /// archived), and the locations.
    /// </summary>
    public sealed record StatusCounts(int Total, int InUse, int InStock, int Retired, int Locations);

    public async Task<StatusCounts> StatusCountsAsync()
    {
        async Task<int> CountAsync(string path, params (string, string)[] filters)
        {
            var query = Query(filters);
            var response = await Ready().SendAsync("GET", path, query.Append(new KeyValuePair<string, string>("limit", "1")).ToList());
            return response.TotalCount ?? (await AllPagesAsync(path, query)).Count;
        }

        return new StatusCounts(
            await CountAsync("items"),
            await CountAsync("items", ("stage", "in_use")),
            await CountAsync("items", ("stage", "in_stock")),
            await CountAsync("items", ("stage", "retired"), ("stage", "disposed"), ("stage", "lost")),
            await CountAsync("locations"));
    }

    // MARK: Plumbing

    private IInventoryTransport Ready() =>
        _transport ?? throw new InvalidOperationException(
            _setupProblem ?? "Ledgine is not configured: set cellarum_url and cellarum_oidc_audience.");

    private static string Limit(int limit) => Math.Clamp(limit, 1, PageSize).ToString();

    private static List<KeyValuePair<string, string>> Query(params (string Key, string Value)[] items) =>
        items.Select(i => new KeyValuePair<string, string>(i.Key, i.Value)).ToList();

    /// <summary>
    /// A location or model id: the value itself when it is a UUID, else the row
    /// whose name matches exactly (ignoring case), else the first row the
    /// search returned.
    /// </summary>
    private async Task<string?> ResolveAsync(string value, string collection, params string[] names)
    {
        if (Guid.TryParse(value, out _)) return value;
        var rows = await ListAsync(collection, Query(("q", value), ("limit", PageSize.ToString())));
        if (rows.ValueKind != JsonValueKind.Array) return null;
        var all = rows.EnumerateArray().ToList();
        var exact = all.Cast<JsonElement?>().FirstOrDefault(row => names.Any(name =>
            string.Equals(LedgineAssetMapping.Str(LedgineAssetMapping.Get(row, name)), value, StringComparison.OrdinalIgnoreCase)));
        return LedgineAssetMapping.Str(LedgineAssetMapping.Get(exact ?? all.FirstOrDefault(), "id"));
    }

    private async Task<SnipeAsset?> LookupAsync(string key, string value) =>
        await ObjectAsync("items/lookup", Query((key, value))) is { } item ? LedgineAssetMapping.Asset(item) : null;

    /// <summary>One object, or null on 404.</summary>
    private async Task<JsonElement?> ObjectAsync(string path, List<KeyValuePair<string, string>>? query = null)
    {
        try
        {
            var response = await Ready().SendAsync("GET", path, query);
            return Parse(response.Data);
        }
        catch (HttpRequestException ex) when (ex.StatusCode == HttpStatusCode.NotFound)
        {
            return null;
        }
    }

    /// <summary>One page of a list, for the asset provider's reference lists.</summary>
    internal async Task<JsonElement> RecordsAsync(string path) =>
        await ListAsync(path, Query(("limit", PageSize.ToString())));

    private async Task<JsonElement> ListAsync(string path, List<KeyValuePair<string, string>> query)
    {
        var response = await Ready().SendAsync("GET", path, query);
        return Parse(response.Data);
    }

    /// <summary>Every row of a list, a page at a time, until a short page or the reported total.</summary>
    private async Task<List<JsonElement>> AllPagesAsync(string path, List<KeyValuePair<string, string>>? query = null)
    {
        var rows = new List<JsonElement>();
        var offset = 0;
        while (true)
        {
            var page = (query ?? new()).Concat(Query(("limit", PageSize.ToString()), ("offset", offset.ToString()))).ToList();
            var response = await Ready().SendAsync("GET", path, page);
            var list = Parse(response.Data);
            var count = 0;
            if (list.ValueKind == JsonValueKind.Array)
                foreach (var row in list.EnumerateArray()) { rows.Add(row); count++; }
            offset += count;
            if (count < PageSize) break;
            if (response.TotalCount is { } total && offset >= total) break;
        }
        return rows;
    }

    private static JsonElement Parse(byte[] data)
    {
        if (data.Length == 0) return default;
        using var document = JsonDocument.Parse(data);
        return document.RootElement.Clone();
    }

    /// <summary>Disposes the client it built; a transport handed in belongs to the caller.</summary>
    public void Dispose()
    {
        if (_ownsTransport) (_transport as IDisposable)?.Dispose();
    }
}
