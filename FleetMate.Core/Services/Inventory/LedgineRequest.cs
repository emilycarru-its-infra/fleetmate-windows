using System.Text.Json;

namespace FleetMate.Core.Services.Inventory;

/// <summary>
/// What a Ledgine request needs and Snipe-IT's does not: the domain a list is
/// read in, and the version a change is made to.
/// </summary>
public static class LedgineRequest
{
    /// <summary>The operations Ledgine refuses without the version of the record they change.</summary>
    public static readonly IReadOnlySet<string> ChangesAVersion =
        new HashSet<string>(StringComparer.Ordinal) { "assets update", "maintenances update", "files delete" };

    /// <summary>
    /// The id of the domain named by its slug, name or id; with no name, the
    /// only one the person sees.
    /// </summary>
    public static async Task<string> DomainIdAsync(string? name, IInventoryTransport api)
    {
        var wanted = (name ?? "").Trim();
        if (Guid.TryParse(wanted, out _)) return wanted;
        var answer = await api.SendAsync("GET", "domains");
        using var document = JsonDocument.Parse(answer.Data);
        var domains = document.RootElement.ValueKind != JsonValueKind.Array
            ? new List<(string Id, string Slug, string Name)>()
            : document.RootElement.EnumerateArray()
                .Select(row => (Id: Text(row, "id"), Slug: Text(row, "slug"), Name: Text(row, "name")))
                .Where(row => row.Id is not null && row.Slug is not null)
                .Select(row => (Id: row.Id!, Slug: row.Slug!, Name: row.Name ?? row.Slug!))
                .ToList();
        if (domains.Count == 0)
            throw new ArgumentException("Ledgine gives you no domain yet. An administrator adds you to one.");
        var slugs = string.Join(", ", domains.Select(domain => domain.Slug).Order(StringComparer.Ordinal));
        if (wanted.Length == 0)
            return domains.Count == 1
                ? domains[0].Id
                : throw new ArgumentException($"Say which domain with --domain. Yours: {slugs}.");
        var found = domains.Where(domain => domain.Slug.Equals(wanted, StringComparison.OrdinalIgnoreCase))
            .Concat(domains.Where(domain => domain.Name.Equals(wanted, StringComparison.OrdinalIgnoreCase)))
            .Select(domain => domain.Id).FirstOrDefault();
        return found ?? throw new ArgumentException($"Ledgine shows you no domain '{wanted}'. Yours: {slugs}.");
    }

    /// <summary>
    /// <paramref name="path"/> with its <c>{domain}</c> filled in. A domain
    /// already given in <paramref name="query"/> is used as it is.
    /// </summary>
    public static async Task<string> FillDomainAsync(string path, IReadOnlyList<KeyValuePair<string, string>> query,
        string? name, IInventoryTransport api)
    {
        if (!path.Contains("{domain}")) return path;
        foreach (var parameter in new[] { "domain_id", "domain" })
            if (query.Any(item => item.Key == parameter))
                return path.Replace($"?{parameter}={{domain}}", "");
        return path.Replace("{domain}", InventoryApi.Escape(await DomainIdAsync(name, api)));
    }

    /// <summary>The headers for a change to <paramref name="path"/>: the version the record has now.</summary>
    public static async Task<Dictionary<string, string>> VersionHeadersAsync(string path, IInventoryTransport api)
    {
        var current = await api.SendAsync("GET", path);
        return string.IsNullOrEmpty(current.ETag)
            ? throw new ArgumentException($"Ledgine returned no version for {path}, so nothing was changed.")
            : new Dictionary<string, string> { ["If-Match"] = current.ETag };
    }

    private static string? Text(JsonElement row, string name) =>
        row.ValueKind == JsonValueKind.Object && row.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;
}
