using System.Text.Json;
using FleetMate.Core.Config;
using FleetMate.Core.Inventory;
using FleetMate.Core.Models.Inventory;

namespace FleetMate.Core.Services.Inventory;

/// <summary>
/// What a backend can do from the Inventory tab beyond reading. Snipe-IT does
/// all of it; Ledgine does what it has an equivalent for, and the apps show
/// the rest as unavailable rather than guessing. Mirrors InventoryAssetSource.swift.
/// </summary>
/// <param name="EditFields">Edit one field from the asset detail.</param>
/// <param name="ChangeStatus">Change the status from the detail's status picker.</param>
/// <param name="Reallocate">Check the asset in and out to another person (Re-Allocate).</param>
/// <param name="FieldOptions">Dropdown choices for list fields, from the backend's field definitions.</param>
/// <param name="BrowserSignIn">Browser sign-in, Snipe-IT's fallback when no audience is set.</param>
public sealed record InventoryCapabilities(
    bool EditFields, bool ChangeStatus, bool Reallocate, bool FieldOptions, bool BrowserSignIn)
{
    public static readonly InventoryCapabilities Snipe = new(true, true, true, true, true);
    public static readonly InventoryCapabilities Ledgine = new(true, true, true, true, false);
}

/// <summary>
/// One status an asset can be moved to. <paramref name="Id"/> is the backend's
/// own: a number on Snipe-IT, a UUID on Ledgine.
/// </summary>
public sealed record InventoryStatus(string Id, string Name)
{
    /// <summary>
    /// The status an asset has now, by Snipe-IT's id or by name (Ledgine's rows
    /// carry only the name); null when it is not in the list.
    /// </summary>
    public static InventoryStatus? Current(IEnumerable<InventoryStatus> statuses, SnipeStatusLabel? label)
    {
        if (label == null) return null;
        var list = statuses.ToList();
        return list.FirstOrDefault(s => s.Id == label.Id.ToString())
            ?? list.FirstOrDefault(s => s.Name.Length > 0 && s.Name == label.Name);
    }
}

/// <summary>Someone an asset can be handed to.</summary>
public sealed record InventoryPerson(string Id, string Name, string? Username = null, string? Department = null);

/// <summary>What an inventory query (wipe's --location and --model) resolved to.</summary>
public abstract record InventoryTargetLookup
{
    /// <summary>
    /// The serials found, and what was left out on the way: assets with no
    /// serial, and on Ledgine items that are retired, disposed or lost (or have
    /// no stage) and items recorded in a child of the location. Ledgine also
    /// names the location's full path and the model it matched; Snipe-IT
    /// leaves those null and the counts at zero.
    /// </summary>
    public sealed record Serials(
        IReadOnlyList<string> Values,
        int SkippedWithoutSerial,
        int LeftOutRetired = 0,
        int LeftOutChildLocations = 0,
        string? LocationPath = null,
        string? ModelName = null) : InventoryTargetLookup;

    /// <summary>No location matched the value given; Ledgine lists up to ten near misses.</summary>
    public sealed record NoLocation(string Value, IReadOnlyList<string> Candidates) : InventoryTargetLookup
    {
        public NoLocation(string value) : this(value, Array.Empty<string>()) { }
    }

    /// <summary>More than one Ledgine location matched exactly; up to ten of them.</summary>
    public sealed record AmbiguousLocation(string Value, IReadOnlyList<string> Candidates) : InventoryTargetLookup;

    /// <summary>No model matched the value given; Ledgine lists up to ten near misses.</summary>
    public sealed record NoModel(string Value, IReadOnlyList<string> Candidates) : InventoryTargetLookup
    {
        public NoModel(string value) : this(value, Array.Empty<string>()) { }
    }

    /// <summary>More than one Ledgine model matched exactly; up to ten of them.</summary>
    public sealed record AmbiguousModel(string Value, IReadOnlyList<string> Candidates) : InventoryTargetLookup;
}

/// <summary>
/// What the app's Inventory tab lists. Ledgine holds every kind of asset,
/// network ports and websites included; the tab is for computers and displays.
/// </summary>
public static class InventoryScope
{
    /// <summary>The Ledgine class names the tab shows, spelled as Ledgine names them.</summary>
    public static readonly IReadOnlySet<string> ClassNames =
        new HashSet<string>(StringComparer.Ordinal) { "Display", "Laptop", "Desktop" };
}

/// <summary>
/// Asset reads and the one write the apps and the wipe command make, on
/// whichever inventory backend is selected. Rows come back in the Snipe-IT
/// shape the views already render; Ledgine's are mapped into it
/// (<see cref="LedgineAssetMapping"/>), with the item's number as the asset id.
/// Failures throw.
/// </summary>
public interface IInventoryAssetSource
{
    InventoryBackend Backend { get; }
    bool IsConfigured { get; }
    InventoryCapabilities Capabilities { get; }

    /// <summary>The asset's page in the backend's own web app, when it has one.</summary>
    string? WebUrl(int assetId);

    /// <summary>The base address of the backend's web app, for links and files; null when unknown.</summary>
    string? WebBaseUrl { get; }

    /// <summary>Every asset the backend holds, whatever its kind.</summary>
    Task<List<SnipeAsset>> FetchAllAssetsAsync(bool forceRefresh = false);

    /// <summary>
    /// The assets the Inventory tab lists: on Ledgine only those in
    /// <see cref="InventoryScope.ClassNames"/>, filtered by the server.
    /// </summary>
    Task<List<SnipeAsset>> FetchInventoryAssetsAsync(bool forceRefresh = false);
    Task<SnipeAsset?> FetchAssetAsync(int id);
    Task<SnipeAsset?> FetchAssetByTagAsync(string tag);
    Task<SnipeAsset?> FetchAssetBySerialAsync(string serial);
    Task<List<SnipeAsset>> SearchAssetsAsync(string query, int limit);

    /// <summary>One asset's history, newest first.</summary>
    Task<List<SnipeActivity>> FetchHistoryAsync(int assetId);

    /// <summary>The inventory activity feed, newest first.</summary>
    Task<List<SnipeActivity>> FetchActivityAsync(int limit);

    /// <summary>
    /// Serials of the assets at a location and/or of a model, each given as a
    /// name (exact match preferred, else the first the search returned) or an id.
    /// </summary>
    Task<InventoryTargetLookup> TargetSerialsAsync(string? location, string? model);

    /// <summary>Write one field; returns an error message, or null when it was saved.</summary>
    Task<string?> UpdateFieldAsync(int assetId, string field, string value);

    /// <summary>The statuses the asset can take, in the backend's own order.</summary>
    Task<List<InventoryStatus>> StatusesAsync(int assetId);

    /// <summary>Move the asset to a status; returns an error message, or null when it was saved.</summary>
    Task<string?> ChangeStatusAsync(int assetId, string statusId);

    /// <summary>The choices of each list field on the asset, by the field name an edit writes.</summary>
    Task<Dictionary<string, List<string>>> FieldOptionsAsync(int assetId);

    Task<List<InventoryPerson>> SearchPeopleAsync(string query);

    /// <summary>
    /// Check the asset in when someone has it, then out to this person;
    /// returns an error message, or null when both were saved.
    /// </summary>
    Task<string?> ReallocateAsync(SnipeAsset asset, InventoryPerson person, string? note);
}

public static class InventoryAssetSources
{
    /// <summary>
    /// The source for the selected backend. <paramref name="snipe"/> is wrapped
    /// when Snipe-IT is selected, so an app keeps one Snipe-IT client; with
    /// Ledgine selected it is never used.
    /// </summary>
    public static IInventoryAssetSource Create(FleetMateConfig config, SnipeService? snipe = null,
        IInventoryTransport? ledgineTransport = null) =>
        config.UsesSnipeInventory
            ? new SnipeAssetSource(snipe ?? SnipeService.FromConfig(config))
            : new LedgineInventoryService(config, ledgineTransport);

    /// <summary>
    /// A failure in the words the Inventory tab and the CLI show: Snipe-IT's own
    /// reason, a sign-in that could not be had, or the message.
    /// </summary>
    public static string Describe(Exception ex, InventoryBackend backend) => ex switch
    {
        SnipeException snipe => snipe.Message,
        TaskCanceledException when backend == InventoryBackend.Ledgine => "Ledgine did not answer in time",
        HttpRequestException { StatusCode: not null } http when backend == InventoryBackend.Ledgine
            && LedgineReason(http.Message) is { } reason => reason,
        _ => SnipeService.Describe(ex),
    };

    /// <summary>Ledgine's own sentence for a refusal, without the JSON it came in; null when there is none.</summary>
    private static string? LedgineReason(string message)
    {
        var start = message.IndexOf('{');
        if (start < 0) return null;
        try
        {
            using var answer = JsonDocument.Parse(message[start..]);
            var detail = LedgineAssetMapping.Get(answer.RootElement, "detail");
            if (LedgineAssetMapping.Str(detail) is { } sentence) return sentence;
            if (detail is not { ValueKind: JsonValueKind.Array } list) return null;
            var problems = list.EnumerateArray()
                .Select(problem => LedgineAssetMapping.Str(LedgineAssetMapping.Get(problem, "msg")))
                .Where(problem => problem != null).ToList();
            return problems.Count > 0 ? string.Join("; ", problems) : null;
        }
        catch (JsonException) { return null; }
    }
}

/// <summary>
/// A device in the inventory by serial, then asset tag, then the first search
/// hit: the order the device lookup has always tried.
/// </summary>
public static class InventoryAssetLookup
{
    public static async Task<SnipeAsset?> FindAsync(string query, IInventoryAssetSource source) =>
        await source.FetchAssetBySerialAsync(query)
        ?? await source.FetchAssetByTagAsync(query)
        ?? (await source.SearchAssetsAsync(query, 500)).FirstOrDefault();
}

/// <summary>
/// Snipe-IT behind <see cref="IInventoryAssetSource"/>, with the calls and
/// matching the apps and the wipe command made before the switch existed.
/// </summary>
public sealed class SnipeAssetSource : IInventoryAssetSource
{
    public SnipeAssetSource(SnipeService snipe) => Snipe = snipe;

    /// <summary>The Snipe-IT client this wraps.</summary>
    public SnipeService Snipe { get; }

    public InventoryBackend Backend => InventoryBackend.Snipe;
    public bool IsConfigured => Snipe.IsConfigured;
    public InventoryCapabilities Capabilities => InventoryCapabilities.Snipe;
    public string? WebBaseUrl => string.IsNullOrEmpty(Snipe.BaseUrl) ? null : Snipe.BaseUrl;

    public string? WebUrl(int assetId) =>
        WebBaseUrl is { } web ? FleetMate.Core.Inventory.AssetDetailLayout.WebUrl(web, assetId) : null;

    public Task<List<SnipeAsset>> FetchAllAssetsAsync(bool forceRefresh = false) => Snipe.GetAssetsAsync(forceRefresh);
    public Task<List<SnipeAsset>> FetchInventoryAssetsAsync(bool forceRefresh = false) => Snipe.GetAssetsAsync(forceRefresh);
    public Task<SnipeAsset?> FetchAssetAsync(int id) => Snipe.GetAssetAsync(id);
    public Task<SnipeAsset?> FetchAssetByTagAsync(string tag) => Snipe.GetAssetByTagAsync(tag);
    public Task<SnipeAsset?> FetchAssetBySerialAsync(string serial) => Snipe.GetAssetBySerialAsync(serial);

    public async Task<List<SnipeAsset>> SearchAssetsAsync(string query, int limit) =>
        (await Snipe.GetAssetsAsync(search: query)).Take(limit).ToList();

    public Task<List<SnipeActivity>> FetchHistoryAsync(int assetId) => Snipe.GetAssetHistoryAsync(assetId);
    public Task<List<SnipeActivity>> FetchActivityAsync(int limit) => Snipe.GetActivityAsync(limit: limit);

    public async Task<InventoryTargetLookup> TargetSerialsAsync(string? location, string? model)
    {
        int? locationId = null;
        if (!string.IsNullOrEmpty(location))
        {
            if (int.TryParse(location, out var id)) locationId = id;
            else
            {
                var matches = await Snipe.GetLocationsAsync(search: location);
                var exact = matches.FirstOrDefault(l => string.Equals(l.Name, location, StringComparison.OrdinalIgnoreCase));
                locationId = exact?.Id ?? matches.FirstOrDefault()?.Id;
            }
            if (locationId == null) return new InventoryTargetLookup.NoLocation(location);
        }

        int? modelId = null;
        if (!string.IsNullOrEmpty(model))
        {
            if (int.TryParse(model, out var id)) modelId = id;
            else
            {
                var matches = await Snipe.GetModelsAsync(search: model);
                var exact = matches.FirstOrDefault(m => string.Equals(m.Name, model, StringComparison.OrdinalIgnoreCase));
                modelId = exact?.Id ?? matches.FirstOrDefault()?.Id;
            }
            if (modelId == null) return new InventoryTargetLookup.NoModel(model);
        }

        var assets = await Snipe.GetAssetsAsync(locationId: locationId, modelId: modelId);
        var serials = assets.Where(a => !string.IsNullOrWhiteSpace(a.Serial)).Select(a => a.Serial!).ToList();
        return new InventoryTargetLookup.Serials(serials, assets.Count - serials.Count);
    }

    public async Task<string?> UpdateFieldAsync(int assetId, string field, string value)
    {
        var response = await Snipe.PatchAssetFieldAsync(assetId, field, value);
        return response is { IsSuccess: true } ? null : response?.Messages ?? "no response";
    }

    public async Task<List<InventoryStatus>> StatusesAsync(int assetId) =>
        (await Snipe.GetStatusLabelsAsync()).Select(s => new InventoryStatus(s.Id.ToString(), s.Name)).ToList();

    public Task<string?> ChangeStatusAsync(int assetId, string statusId) => UpdateFieldAsync(assetId, "status_id", statusId);

    public async Task<Dictionary<string, List<string>>> FieldOptionsAsync(int assetId) =>
        AssetDetailLayout.ListboxOptions(await Snipe.GetFieldDefinitionsAsync());

    public async Task<List<InventoryPerson>> SearchPeopleAsync(string query) =>
        (await Snipe.GetUsersAsync(search: query)).Select(u => new InventoryPerson(u.Id.ToString(), u.Name, u.Username)).ToList();

    public Task<string?> ReallocateAsync(SnipeAsset asset, InventoryPerson person, string? note) =>
        AssetReallocation.RunAsync(Snipe, asset, int.Parse(person.Id), note);
}
