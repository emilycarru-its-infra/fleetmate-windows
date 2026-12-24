using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using FleetMate.Core.Config;
using FleetMate.Core.Services.Activity;

namespace FleetMate.Core.Services.Inventory;

/// <summary>
/// The inventory system FleetMate's inventory operations run against.
/// Snipe-IT (the fork) is the system of record until Ledgine replaces it.
/// Switching is one setting, <c>inventory_backend</c>; the operation names the
/// CLI and agents use stay the same on either side. Ledgine was called
/// Cellarum, so <c>cellarum</c> stays the stored value and <c>ledgine</c> is
/// accepted for it. Mirrors InventoryApi.swift.
/// </summary>
public enum InventoryBackend
{
    Snipe,
    Cellarum,
}

public static class InventoryBackends
{
    public static string DisplayName(this InventoryBackend backend) =>
        backend == InventoryBackend.Snipe ? "Snipe-IT" : "Ledgine";

    public static string Key(this InventoryBackend backend) =>
        backend == InventoryBackend.Snipe ? "snipe" : "cellarum";

    /// <summary>
    /// Reads a setting or option value: <c>snipe</c> (also <c>snipe-it</c>,
    /// <c>snipeit</c> or nothing) or <c>cellarum</c> (also <c>ledgine</c>).
    /// Null for anything else.
    /// </summary>
    public static InventoryBackend? Parse(string? value) => (value ?? "").Trim().ToLowerInvariant() switch
    {
        "" or "snipe" or "snipe-it" or "snipeit" => InventoryBackend.Snipe,
        "cellarum" or "ledgine" => InventoryBackend.Cellarum,
        _ => null,
    };

    /// <summary>The configured backend; Snipe-IT when nothing is set.</summary>
    public static InventoryBackend Configured(FleetMateConfig config) =>
        Parse(config.InventoryBackend) ?? throw new InvalidOperationException(
            $"Unknown inventory_backend '{(config.InventoryBackend ?? "").Trim().ToLowerInvariant()}'. Use snipe, or ledgine (also written cellarum).");
}

/// <summary>
/// Sends one request to an inventory backend's REST API. <see cref="InventoryApi"/>
/// is the real one; tests answer with a fake, so no live inventory is ever called.
/// A non-2xx answer throws an <see cref="HttpRequestException"/> carrying the status.
/// </summary>
public interface IInventoryTransport
{
    InventoryBackend Backend { get; }

    Task<InventoryApi.Response> SendAsync(string method, string path,
        IReadOnlyList<KeyValuePair<string, string>>? query = null, HttpContent? content = null,
        IReadOnlyDictionary<string, string>? headers = null, CancellationToken ct = default);
}

/// <summary>
/// Raw, authenticated access to the active inventory backend's REST API.
/// Snipe-IT authenticates with an Entra bearer token for <c>snipe_oidc_audience</c>
/// or the API key; Ledgine with a bearer token for <c>ledgine_oidc_audience</c>
/// or a scoped key sent as X-API-Key.
/// </summary>
public sealed class InventoryApi : IInventoryTransport, IDisposable
{
    public InventoryBackend Backend { get; }
    public string Root { get; }
    private readonly HttpClient _client;

    /// <summary>
    /// One answer. <paramref name="ETag"/> is the entity tag Ledgine requires
    /// back as If-Match on a change; <paramref name="TotalCount"/> the row count
    /// a paged list reports in X-Total-Count, when it does.
    /// </summary>
    public sealed record Response(int Status, byte[] Data, string? ContentType, string? ETag = null, int? TotalCount = null);

    public InventoryApi(FleetMateConfig config, InventoryBackend? backend = null)
    {
        Backend = backend ?? InventoryBackends.Configured(config);
        string? baseUrl, audience, apiKey;
#pragma warning disable CS0618 // the Snipe key stays a fallback until every machine has an audience
        if (Backend == InventoryBackend.Snipe)
        {
            (baseUrl, audience, apiKey) = (config.SnipeUrl, config.SnipeOidcAudience, config.SnipeApiKey);
        }
#pragma warning restore CS0618
        else
        {
            (baseUrl, audience, apiKey) = (config.CellarumUrl, config.CellarumOidcAudience, config.CellarumApiKey);
        }

        var url = ServiceUri.Normalize(baseUrl);
        if (url.Length == 0)
            throw new InvalidOperationException(
                $"{Backend.DisplayName()} is not configured: set {(Backend == InventoryBackend.Snipe ? "snipe_url" : "ledgine_url")}.");
        if (!url.EndsWith("/api/v1", StringComparison.Ordinal)) url += "/api/v1";
        Root = url;

        var usesOidc = !string.IsNullOrWhiteSpace(audience);
        var settings = Backend == InventoryBackend.Snipe ? "snipe" : "ledgine";
        if (!usesOidc && string.IsNullOrWhiteSpace(apiKey))
            throw new InvalidOperationException(
                $"{Backend.DisplayName()} is not configured: set {settings}_oidc_audience or {settings}_api_key.");

        // Redirects are not followed: a redirect to another host would carry
        // the API key (or bearer) with it. An inventory API never needs one.
        static HttpClientHandler NoRedirects() => new() { AllowAutoRedirect = false };
        _client = usesOidc
            ? new HttpClient(new ActivityLogHandler("Inventory", new EntraBearerHandler(audience!) { InnerHandler = NoRedirects() }))
            : new HttpClient(new ActivityLogHandler("Inventory", NoRedirects()));
        _client.Timeout = TimeSpan.FromSeconds(120);
        _client.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        if (!usesOidc)
        {
            if (Backend == InventoryBackend.Snipe)
                _client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", apiKey);
            else
                _client.DefaultRequestHeaders.Add("X-API-Key", apiKey);
        }
    }

    /// <summary>
    /// Send one request. <paramref name="path"/> is relative to the API root and may
    /// carry a query string. A non-2xx answer throws; so does Snipe-IT's 200 answer
    /// whose body says <c>"status": "error"</c>, which is how it reports refusals.
    /// </summary>
    public async Task<Response> SendAsync(string method, string path,
        IReadOnlyList<KeyValuePair<string, string>>? query = null, HttpContent? content = null,
        IReadOnlyDictionary<string, string>? headers = null, CancellationToken ct = default)
    {
        if (path.StartsWith('/') || path.Contains("://")
            || path.Split('?')[0].Split('/').Any(part => part is ".." or "."))
            throw new ArgumentException($"Not a relative API path: {path}");

        var url = $"{Root}/{path}";
        if (query is { Count: > 0 })
        {
            var extra = string.Join("&", query.Select(item =>
                $"{Uri.EscapeDataString(item.Key)}={Uri.EscapeDataString(item.Value)}"));
            url += (url.Contains('?') ? "&" : "?") + extra;
        }

        using var request = new HttpRequestMessage(new HttpMethod(method.ToUpperInvariant()), url) { Content = content };
        foreach (var (name, value) in headers ?? new Dictionary<string, string>())
            request.Headers.TryAddWithoutValidation(name, value);
        using var response = await _client.SendAsync(request, ct);
        var data = await response.Content.ReadAsByteArrayAsync(ct);
        var status = (int)response.StatusCode;
        var text = Encoding.UTF8.GetString(data);
        if (status is < 200 or >= 300)
            throw new HttpRequestException($"HTTP {status}: {Truncate(text)}", null, response.StatusCode);
        if (Backend == InventoryBackend.Snipe && IsSnipeRefusal(data))
            throw new InvalidOperationException($"The request was refused: {Truncate(text)}");
        var etag = response.Headers.ETag?.ToString()
            ?? (response.Headers.TryGetValues("ETag", out var tags) ? tags.FirstOrDefault() : null);
        int? total = response.Headers.TryGetValues("X-Total-Count", out var counts)
            && int.TryParse(counts.FirstOrDefault(), out var count) ? count : null;
        return new Response(status, data, response.Content.Headers.ContentType?.ToString(), etag, total);
    }

    /// <summary>
    /// Attach a file to a record. Snipe-IT takes a multipart upload on the record;
    /// Ledgine takes base64 bytes on /attachments and needs the holding domain.
    /// </summary>
    public async Task<Response> UploadAsync(string file, string snipeRecord, string cellarumRecord, string id,
        string? notes, string? domain, CancellationToken ct = default)
    {
        var bytes = await File.ReadAllBytesAsync(file, ct);
        var name = Path.GetFileName(file);
        var mediaType = MediaType(Path.GetExtension(file));
        if (Backend == InventoryBackend.Snipe)
        {
            var form = new MultipartFormDataContent($"FleetMate-{Guid.NewGuid()}");
            if (notes is not null) form.Add(new StringContent(notes), "notes");
            var part = new ByteArrayContent(bytes);
            part.Headers.ContentType = new MediaTypeHeaderValue(mediaType);
            form.Add(part, "file[]", name.Replace("\"", ""));
            return await SendAsync("POST", $"{snipeRecord}/{Escape(id)}/files", content: form, ct: ct);
        }

        var fields = new Dictionary<string, object?>
        {
            ["record_kind"] = cellarumRecord,
            ["record_id"] = id,
            ["filename"] = name,
            ["media_type"] = mediaType,
            ["content_base64"] = Convert.ToBase64String(bytes),
        };
        if (domain is not null) fields["domain_id"] = domain;
        if (notes is not null) fields["notes"] = notes;
        var json = new StringContent(JsonSerializer.Serialize(fields), Encoding.UTF8, "application/json");
        return await SendAsync("POST", "attachments", content: json, ct: ct);
    }

    public static string Escape(string value) => Uri.EscapeDataString(value);

    private static bool IsSnipeRefusal(byte[] data)
    {
        try
        {
            using var document = JsonDocument.Parse(data);
            return document.RootElement.ValueKind == JsonValueKind.Object
                && document.RootElement.TryGetProperty("status", out var status)
                && status.ValueKind == JsonValueKind.String && status.GetString() == "error";
        }
        catch (JsonException)
        {
            return false;
        }
    }

    private static string Truncate(string text) => text.Length > 2000 ? text[..2000] : text;

    internal static string MediaType(string extension) => extension.TrimStart('.').ToLowerInvariant() switch
    {
        "pdf" => "application/pdf",
        "png" => "image/png",
        "jpg" or "jpeg" => "image/jpeg",
        "gif" => "image/gif",
        "webp" => "image/webp",
        "txt" or "log" => "text/plain",
        "csv" => "text/csv",
        "json" => "application/json",
        "doc" => "application/msword",
        "docx" => "application/vnd.openxmlformats-officedocument.wordprocessingml.document",
        "xls" => "application/vnd.ms-excel",
        "xlsx" => "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet",
        "zip" => "application/zip",
        _ => "application/octet-stream",
    };

    public void Dispose() => _client.Dispose();
}
