using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using FleetMate.Core.Config;
using FleetMate.Core.Inventory;
using FleetMate.Core.Models.Inventory;

namespace FleetMate.Core.Services.Inventory;

/// <summary>
/// Asset reads and field edits against Ledgine, for the Inventory tab, the
/// activity feed, the sign-in and status checks and the wipe command's
/// inventory query. Mirrors LedgineInventoryService.swift.
///
/// It signs in the way <c>fleetmate inventory</c> does on Ledgine: a bearer
/// token for <c>ledgine_oidc_audience</c> minted off the operator's own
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
    private readonly string? _webBase;

    public LedgineInventoryService(FleetMateConfig config, IInventoryTransport? transport = null)
    {
        _webBase = config.LedgineWebUrl;
        if (transport != null)
        {
            _transport = transport;
            return;
        }
        try
        {
            _transport = new InventoryApi(config, InventoryBackend.Ledgine);
            _ownsTransport = true;
        }
        catch (Exception ex)
        {
            // No URL, no audience or key, or an address that does not parse.
            _setupProblem = ex.Message;
        }
    }

    public InventoryBackend Backend => InventoryBackend.Ledgine;
    public bool IsConfigured => _transport != null;
    public InventoryCapabilities Capabilities => InventoryCapabilities.Ledgine;

    /// <summary>
    /// Ledgine's web lookup, which opens the item with this number. The web
    /// app is not always served beside the API, so the link needs
    /// <c>ledgine_web_url</c>; without it there is no "Open in" button rather
    /// than a guessed address.
    /// </summary>
    public string? WebUrl(int assetId) => WebUrl(_webBase, assetId);

    public string? WebBaseUrl => string.IsNullOrWhiteSpace(_webBase) ? null : _webBase.Trim();

    public static string? WebUrl(string? baseUrl, int assetId) =>
        string.IsNullOrWhiteSpace(baseUrl) ? null : $"{baseUrl.Trim().TrimEnd('/')}/lookup?q={assetId}";

    // MARK: Reads

    public async Task<List<SnipeAsset>> FetchAllAssetsAsync(bool forceRefresh = false) =>
        (await AllPagesAsync("items")).Select(LedgineAssetMapping.Asset).OfType<SnipeAsset>().ToList();

    /// <summary>
    /// Items are filtered by class id, so the names are looked up first. A
    /// class can exist in several domains; every one with the name counts.
    /// With no match this throws: a request without the filter would list
    /// every asset Ledgine holds.
    /// </summary>
    public async Task<List<SnipeAsset>> FetchInventoryAssetsAsync(bool forceRefresh = false)
    {
        var classes = (await AllPagesAsync("classes"))
            .Where(row => LedgineAssetMapping.Str(LedgineAssetMapping.Get(row, "name")) is { } name && InventoryScope.ClassNames.Contains(name))
            .Select(row => LedgineAssetMapping.Str(LedgineAssetMapping.Get(row, "id"))).OfType<string>()
            .Select(id => new KeyValuePair<string, string>("class", id)).ToList();
        if (classes.Count == 0)
            throw new InvalidOperationException($"Ledgine has no class named {string.Join(", ", InventoryScope.ClassNames.Order())}.");
        return (await AllPagesAsync("items", classes)).Select(LedgineAssetMapping.Asset).OfType<SnipeAsset>().ToList();
    }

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

    /// <summary>
    /// Wipe's --location and --model on Ledgine. A name must match exactly, so
    /// a near miss or a name shared by two locations or models stops the wipe
    /// with the candidates instead of picking one. Only items recorded at
    /// exactly the matched location are kept (not those in its child
    /// locations), and retired, disposed or lost items, or items with no
    /// stage, are left out. Every page is read; an error on any page throws,
    /// so a partial list is never returned.
    /// </summary>
    public async Task<InventoryTargetLookup> TargetSerialsAsync(string? location, string? model)
    {
        var query = new List<KeyValuePair<string, string>>();
        string? locationId = null, locationPath = null, modelName = null;

        if (!string.IsNullOrWhiteSpace(location))
        {
            var match = await MatchAsync(location, "locations", LocationNames, LocationLabel, LocationLabel);
            switch (match)
            {
                case Match.None none: return new InventoryTargetLookup.NoLocation(location, none.Candidates);
                case Match.Many many: return new InventoryTargetLookup.AmbiguousLocation(location, many.Candidates);
                case Match.One one:
                    locationId = one.Id;
                    locationPath = one.Label;
                    break;
            }
            query.Add(new("location", locationId!));
        }

        if (!string.IsNullOrWhiteSpace(model))
        {
            var match = await MatchAsync(model, "models", ModelNames, ModelCandidate, ModelName);
            switch (match)
            {
                case Match.None none: return new InventoryTargetLookup.NoModel(model, none.Candidates);
                case Match.Many many: return new InventoryTargetLookup.AmbiguousModel(model, many.Candidates);
                case Match.One one:
                    query.Add(new("model", one.Id));
                    modelName = one.Label;
                    break;
            }
        }

        var items = await AllPagesAsync("items", query);

        var childLocations = 0;
        if (locationId != null)
        {
            var exact = items.Where(i => string.Equals(ItemLocationId(i), locationId, StringComparison.OrdinalIgnoreCase)).ToList();
            childLocations = items.Count - exact.Count;
            items = exact;
        }

        var live = items.Where(i => IsLive(StatusValue(i, "stage"), StatusValue(i, "group"))).ToList();
        var retired = items.Count - live.Count;

        var serials = live.Select(i => LedgineAssetMapping.Str(LedgineAssetMapping.Get(i, "serial"))).OfType<string>().ToList();
        return new InventoryTargetLookup.Serials(serials, live.Count - serials.Count, retired, childLocations, locationPath, modelName);
    }

    private static readonly string[] LocationNames = { "name", "path" };
    private static readonly string[] ModelNames = { "name" };
    private const int MaxCandidates = 10;

    // Only the stages of a device in service: one with no stage, or a stage added to Ledgine later,
    // is left out. An item in storage can have an in-stock stage though it has left service; its
    // group, typed by hand, says so.
    private static bool IsLive(string? stage, string? group) =>
        stage is "ordered" or "in_stock" or "in_use" or "in_repair"
        && group?.ToLowerInvariant() is not ("archived" or "storage");

    private static string? StatusValue(JsonElement item, string name) =>
        LedgineAssetMapping.Str(LedgineAssetMapping.Get(LedgineAssetMapping.Get(item, "status"), name));

    private static string? ItemLocationId(JsonElement item) =>
        LedgineAssetMapping.Str(LedgineAssetMapping.Get(LedgineAssetMapping.Get(item, "location"), "id"))
        ?? LedgineAssetMapping.Str(LedgineAssetMapping.Get(item, "location_id"));

    private static string? LocationLabel(JsonElement row) =>
        LedgineAssetMapping.Str(LedgineAssetMapping.Get(row, "path")) ?? LedgineAssetMapping.Str(LedgineAssetMapping.Get(row, "name"));

    private static string? ModelName(JsonElement row) => LedgineAssetMapping.Str(LedgineAssetMapping.Get(row, "name"));

    private static string? ModelCandidate(JsonElement row)
    {
        var name = LedgineAssetMapping.Str(LedgineAssetMapping.Get(row, "name"));
        var maker = LedgineAssetMapping.Str(LedgineAssetMapping.Get(LedgineAssetMapping.Get(row, "manufacturer"), "name"));
        return name == null ? null : maker == null ? name : $"{name} ({maker})";
    }

    private abstract record Match
    {
        public sealed record One(string Id, string? Label) : Match;
        public sealed record None(IReadOnlyList<string> Candidates) : Match;
        public sealed record Many(IReadOnlyList<string> Candidates) : Match;
    }

    /// <summary>
    /// The one row of a collection whose name (or one of the given fields)
    /// equals the value, ignoring case and surrounding space, after reading
    /// every page of the search. A UUID is read directly instead: a 404 is
    /// no match, with no candidates, and any other error throws. Candidates
    /// are labelled with <paramref name="label"/>, the chosen row with
    /// <paramref name="chosen"/>.
    /// </summary>
    private async Task<Match> MatchAsync(string value, string collection, string[] fields,
        Func<JsonElement, string?> label, Func<JsonElement, string?> chosen)
    {
        var wanted = value.Trim();
        if (Guid.TryParse(wanted, out _))
            return await ObjectAsync($"{collection}/{wanted}") is { } direct
                ? new Match.One(LedgineAssetMapping.Str(LedgineAssetMapping.Get(direct, "id")) ?? wanted, chosen(direct))
                : new Match.None(Array.Empty<string>());

        var rows = await AllPagesAsync(collection, Query(("q", wanted)));
        var exact = rows.Where(row => fields.Any(field =>
            string.Equals(LedgineAssetMapping.Str(LedgineAssetMapping.Get(row, field))?.Trim(), wanted, StringComparison.OrdinalIgnoreCase))).ToList();

        static IReadOnlyList<string> Labels(IEnumerable<JsonElement> list, Func<JsonElement, string?> label) =>
            list.Select(label).OfType<string>().Take(MaxCandidates).ToList();

        return exact.Count switch
        {
            0 => new Match.None(Labels(rows, label)),
            1 when LedgineAssetMapping.Str(LedgineAssetMapping.Get(exact[0], "id")) is { } id => new Match.One(id, chosen(exact[0])),
            1 => new Match.None(Labels(rows, label)),
            _ => new Match.Many(Labels(exact, label)),
        };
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
        return await PatchAsync(assetId, body);
    }

    private async Task<string?> PatchAsync(int assetId, JsonObject body)
    {
        var transport = Ready();
        var current = await transport.SendAsync("GET", $"items/{assetId}");
        if (string.IsNullOrEmpty(current.ETag))
            return "Ledgine did not return a version for this item, so the change was not sent.";
        using var content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json");
        await transport.SendAsync("PATCH", $"items/{assetId}", content: content,
            headers: new Dictionary<string, string> { ["If-Match"] = current.ETag });
        return null;
    }

    /// <summary>The statuses of the item's own domain: another domain's cannot be set on it.</summary>
    public async Task<List<InventoryStatus>> StatusesAsync(int assetId)
    {
        if (await ObjectAsync($"items/{assetId}") is not { } item
            || LedgineAssetMapping.Str(LedgineAssetMapping.Get(item, "domain_id")) is not { } domain) return new();
        return Rows(await ListAsync("statuses", Query(("domain", domain))))
            .Select(row => (Id: LedgineAssetMapping.Str(LedgineAssetMapping.Get(row, "id")), Name: LedgineAssetMapping.Str(LedgineAssetMapping.Get(row, "name"))))
            .Where(row => row.Id != null)
            .Select(row => new InventoryStatus(row.Id!, row.Name ?? "Unknown")).ToList();
    }

    public Task<string?> ChangeStatusAsync(int assetId, string statusId) =>
        PatchAsync(assetId, new JsonObject { ["status_id"] = statusId });

    /// <summary>
    /// The select fields of the item's class, and the domain's own lists for
    /// usage, catalog and area.
    /// </summary>
    public async Task<Dictionary<string, List<string>>> FieldOptionsAsync(int assetId)
    {
        var options = new Dictionary<string, List<string>>();
        if (await ObjectAsync($"items/{assetId}") is not { } item) return options;
        if (LedgineAssetMapping.Str(LedgineAssetMapping.Get(item, "class_id")) is { } classId
            && await ObjectAsync($"classes/{classId}") is { } itemClass)
            LedgineAssetMapping.AddClassOptions(options, LedgineAssetMapping.Get(itemClass, "fields"));
        if (LedgineAssetMapping.Str(LedgineAssetMapping.Get(item, "domain_id")) is { } domainId
            && await ObjectAsync($"domains/{domainId}") is { } domain)
            LedgineAssetMapping.AddDomainOptions(options, LedgineAssetMapping.Get(domain, "config"));
        return options;
    }

    public async Task<List<InventoryPerson>> SearchPeopleAsync(string query)
    {
        var people = new List<InventoryPerson>();
        foreach (var row in Rows(await ListAsync("people", Query(("q", query), ("active", "true"), ("limit", PageSize.ToString())))))
        {
            string? Value(string name) => LedgineAssetMapping.Str(LedgineAssetMapping.Get(row, name));
            if (Value("id") is { } id && Value("name") is { } name)
                people.Add(new InventoryPerson(id, name, Value("username") ?? Value("email"), Value("department")));
        }
        return people;
    }

    /// <summary>
    /// The item is read first: Ledgine checks in only an item with an open
    /// loan, and the list may be older than the last checkout.
    /// </summary>
    public async Task<string?> ReallocateAsync(SnipeAsset asset, InventoryPerson person, string? note)
    {
        if (await ObjectAsync($"items/{asset.Id}") is not { } item) return "Ledgine no longer has this item.";
        var transport = Ready();
        async Task SendAsync(string step, JsonObject body)
        {
            using var content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json");
            await transport.SendAsync("POST", $"items/{asset.Id}/{step}", content: content);
        }
        if (LedgineAssetMapping.Get(item, "open_loan") is { ValueKind: JsonValueKind.Object })
        {
            try { await SendAsync("checkin", new JsonObject { ["note"] = AssetReallocation.DefaultNote }); }
            catch (Exception ex) { return $"Check-in failed: {InventoryAssetSources.Describe(ex, Backend)}"; }
        }
        var text = string.IsNullOrWhiteSpace(note) ? AssetReallocation.DefaultNote : note.Trim();
        try { await SendAsync("checkout", new JsonObject { ["person_id"] = person.Id, ["note"] = text }); }
        catch (Exception ex) { return $"Checkout failed: {InventoryAssetSources.Describe(ex, Backend)}"; }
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
            _setupProblem ?? "Ledgine is not configured: set ledgine_url and ledgine_oidc_audience.");

    private static string Limit(int limit) => Math.Clamp(limit, 1, PageSize).ToString();

    private static List<KeyValuePair<string, string>> Query(params (string Key, string Value)[] items) =>
        items.Select(i => new KeyValuePair<string, string>(i.Key, i.Value)).ToList();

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

    private static List<JsonElement> Rows(JsonElement list) =>
        list.ValueKind == JsonValueKind.Array ? list.EnumerateArray().ToList() : new();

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
