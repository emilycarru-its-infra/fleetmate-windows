#nullable disable warnings
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using FleetMate.Core.Converters;
using FleetMate.Core.Models.Tickets;
using FleetMate.Core.Services;
using Serilog;
using FleetMate.Core.Services.Activity;

namespace FleetMate.Core.Services.Tickets;

/// <summary>
/// TeamDynamix (TDX) service for ticket management
/// Uses JWT authentication via SSO, username/password, or BEID
/// </summary>
public class TdxService : IDisposable, ITicketWorkflowApi, ITicketWorkflowAssignmentApi, ITicketInboxApi
{
    private readonly HttpClient _client;
    private readonly TdxConfig _config;
    private readonly HttpMessageHandler? _imageHandler;
    private TdxBodyImageLoader? _images;
    public string InboxServiceUrl => _config.GetTicketsUrl();
    private readonly JsonSerializerOptions _jsonOptions;
    // The service-account token cache is gone with the service account itself —
    // the operator's SSO token in _ssoToken is the only credential now.
    
    // SSO authentication state
    private string? _ssoToken;
    private DateTime _ssoTokenExpiry = DateTime.MinValue;
    // The token and its expiry as one value, so a caller that must act as the
    // operator captures both at once without racing SetSsoToken.
    private volatile SsoSession? _ssoSession;
    private sealed record SsoSession(string Token, DateTime ExpiryUtc);
    private string? _ssoUserId;
    private string? _ssoUserName;

    // Reference data caches
    private readonly Dictionary<int, string> _statusCache = new();
    private readonly Dictionary<int, string> _typeCache = new();
    private readonly Dictionary<int, string> _priorityCache = new();
    private DateTime _refDataExpiry = DateTime.MinValue;
    private readonly TimeSpan _cacheDuration;
    
    /// <summary>
    /// Returns true if SSO authentication is active and valid
    /// </summary>
    public bool IsSsoAuthenticated => !string.IsNullOrEmpty(_ssoToken) && DateTime.UtcNow < _ssoTokenExpiry;
    
    /// <summary>
    /// The authenticated SSO user's display name
    /// </summary>
    public string? AuthenticatedUserName => IsSsoAuthenticated ? _ssoUserName : null;
    
    /// <summary>
    /// The authenticated SSO user's ID
    /// </summary>
    public string? AuthenticatedUserId => IsSsoAuthenticated ? _ssoUserId : null;
    
    /// <summary>
    /// True when TDX is configured but nobody is signed in. SSO is the only way
    /// in, so an unauthenticated TDX is always waiting on a sign-in.
    /// </summary>
    public bool RequiresSsoLogin => _config.SsoEnabled && !IsSsoAuthenticated;

    /// <summary>
    /// Always true where TDX is configured — there is no other credential to try.
    /// </summary>
    public bool ShouldAttemptSso => _config.SsoEnabled;

    public TdxService(TdxConfig config) : this(config, null) { }

    /// <summary>
    /// The window's saved sign-in, when this service may reuse it. The
    /// command line sets this so a ticket command runs on the session FleetMate
    /// already holds instead of a fresh silent SSO each time. The window
    /// restores its session itself and leaves this unset.
    /// </summary>
    public TdxSessionCache? SharedSession { get; set; }

    /// <summary>
    /// Sessions another app saves that this service may adopt but never clears:
    /// the other edition's. See <see cref="ReloadSharedSessionAsync"/>.
    /// </summary>
    public IReadOnlyList<TdxSessionCache> PeerSessions { get; set; } = Array.Empty<TdxSessionCache>();

    /// <summary>
    /// The window's sign-in chain, when this service runs in one: called with
    /// <c>urgent</c> false when a request finds no usable token, and true after
    /// a 401. It runs one silent attempt (or joins the one running) when its
    /// policy allows, and reports whether a usable token is now held. Without
    /// it, the command line's HTTP Negotiate sign-in is tried instead.
    /// </summary>
    public Func<bool, Task<bool>>? Renewer { get; set; }

    /// <summary>
    /// Raised, on whatever thread found it, when a session another process
    /// saved replaced the token held.
    /// </summary>
    public event Action<TdxSession>? SharedSessionAdopted;

    /// <summary>Raised, on whatever thread saw it, when TeamDynamix refused the token held.</summary>
    public event Action? TokenRejected;

    /// <summary>The Windows account a saved session must belong to; tests replace it.</summary>
    internal Func<CancellationToken, Task<string?>> ExpectedAddressResolver { get; set; } =
        ct => TdxSsoIdentity.ResolveWindowsUpnAsync(ct);

    /// <summary>The clock adoption decisions read; tests replace it.</summary>
    internal Func<DateTime> UtcNow { get; set; } = () => DateTime.UtcNow;

    private readonly SemaphoreSlim _reloadGate = new(1, 1);
    private readonly SemaphoreSlim _recoverGate = new(1, 1);
    private readonly Dictionary<TdxSessionCache, DateTime?> _seenWrites = new();
    private readonly HashSet<string> _rejectedTokens = new(StringComparer.Ordinal);
    private static readonly AsyncLocal<bool> InsideSignIn = new();

    /// <summary>
    /// Marks the code that runs inside a sign-in attempt, until disposed. A
    /// request made there that finds no token, or gets a 401, does not start
    /// another attempt, which would wait on the one it is part of.
    /// </summary>
    public static IDisposable BeginSignIn()
    {
        var previous = InsideSignIn.Value;
        InsideSignIn.Value = true;
        return new SignInScope(previous);
    }

    private sealed class SignInScope(bool previous) : IDisposable
    {
        public void Dispose() => InsideSignIn.Value = previous;
    }

    /// <summary>Tests pass a handler that answers in place of TeamDynamix.</summary>
    internal TdxService(TdxConfig config, HttpMessageHandler? handler)
    {
        _config = config;
        _imageHandler = handler;
        _cacheDuration = TimeSpan.FromMinutes(config.CacheMinutes);

        var baseUrl = ServiceUri.Normalize(config.BaseUrl);
        if (!baseUrl.EndsWith("/TDWebApi", StringComparison.OrdinalIgnoreCase))
            baseUrl += "/TDWebApi";
        // A 401 marks the token bad, recovers once and re-sends the request
        // once (see RecoverFromUnauthorizedAsync).
        _client = new HttpClient(new TdxReauthHandler(RecoverFromUnauthorizedAsync)
        {
            InnerHandler = new ActivityLogHandler("Tickets", handler),
        })
        {
            BaseAddress = new Uri(baseUrl + "/"),
            Timeout = TimeSpan.FromSeconds(60)
        };

        Log.Information("TDX configuration: BaseUrl={BaseUrl} AppId={AppId}", config.BaseUrl, config.AppId);

        _jsonOptions = new JsonSerializerOptions
        {
            PropertyNameCaseInsensitive = true
        };
        // TDX response contracts contain several legacy fields whose wire type
        // varies by application/version (for example enum values as numbers).
        _jsonOptions.Converters.Add(new StringOrNumberConverter());
        _jsonOptions.Converters.Add(new FlexibleBooleanConverter());
    }

    #region Authentication
    
    /// <summary>
    /// Set SSO token from external SSO login flow
    /// </summary>
    public void SetSsoToken(string token, DateTime expiry, string? userId = null, string? userName = null)
    {
        _ssoToken = token;
        _ssoTokenExpiry = expiry;
        _ssoSession = string.IsNullOrEmpty(token) ? null : new SsoSession(token, expiry);
        _ssoUserId = userId;
        _ssoUserName = userName;
        Log.Information("TDX SSO token set for user: {UserName}", userName ?? "(unknown)");
    }
    
    /// <summary>
    /// Authenticate and get JWT bearer token
    /// </summary>
    private async Task<string?> GetAccessTokenAsync()
    {
        // The operator's own SSO token is the only credential. If it is valid,
        // use it; if it is not, there is nothing to fall back to, and saying so
        // is the honest answer.
        //
        // There used to be a service-account chain here — loginadmin with a
        // BEID/WebServicesKey pair, then a username/password login, both sourced
        // from config, environment or Key Vault. It made every TDX action look
        // like it came from one shared identity, which is exactly what an audit
        // trail must not do. It also silently masked SSO failures: a broken
        // sign-in still "worked", so nobody noticed until attribution mattered.
        //
        // Another process (the inbox helper, or the other edition) may have
        // saved a newer session than the one held here; take it first. Only a
        // changed file is read, so this costs two timestamp checks per call.
        await ReloadSharedSessionAsync();
        if (!string.IsNullOrEmpty(_ssoToken) && DateTime.UtcNow < _ssoTokenExpiry)
        {
            return _ssoToken;
        }

        // In the window, its own chain renews: one attempt at a time, on its
        // backoff, with the hidden browser after HTTP Negotiate.
        if (Renewer is { } renew)
        {
            if (!InsideSignIn.Value && await renew(false) && CurrentSsoToken is { } renewed) return renewed;
            Log.Warning("[tdx] No TDX credential — sign in to TeamDynamix");
            return null;
        }

        // Try the silent SSO chain — Negotiate/Kerberos into loginsso — before
        // giving up. On a domain-joined machine this needs no interaction.
        if (await TrySilentHttpSignInAsync()) return _ssoToken;

        Log.Warning("[tdx] No TDX credential — sign in to TeamDynamix. " +
                    "There is no service account to fall back to by design.");
        return null;
    }

    /// <summary>The command line's own sign-in: HTTP Negotiate into loginsso, with the identity check.</summary>
    private async Task<bool> TrySilentHttpSignInAsync()
    {
        if (string.IsNullOrEmpty(_config.BaseUrl)) return false;
        try
        {
            var sso = new TdxSsoService(_config.BaseUrl);
            var result = await sso.TrySilentSsoAsync();
            if (result.Success && !string.IsNullOrEmpty(result.Token) && !IsRejected(result.Token))
            {
                SetSsoToken(result.Token, result.Expiry, result.UserEmail, result.UserName);
                Log.Information("[tdx] Acquired a TDX token via silent SSO as {User}",
                    result.UserName ?? "(unknown)");
                return true;
            }
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "[tdx] Silent SSO failed");
        }
        return false;
    }

    /// <summary>
    /// Adopt a session another process saved, when it passes the same identity
    /// check a live sign-in makes (this Windows account, this tenant, and a
    /// token that still carries that address) and outlasts the token held; see
    /// <see cref="TdxSessionPolicy.ShouldAdopt"/>. Only files written since the
    /// last look are read, unless <paramref name="force"/>. A session known to
    /// be another account's or tenant's is removed from this edition's own
    /// file; the other edition's file is only ever read.
    /// </summary>
    /// <returns>True when the token held was replaced.</returns>
    public async Task<bool> ReloadSharedSessionAsync(bool force = false, CancellationToken ct = default)
    {
        var stores = new List<TdxSessionCache>();
        if (SharedSession is { } own) stores.Add(own);
        stores.AddRange(PeerSessions);
        if (stores.Count == 0) return false;
        // Requests arriving together leave the read to the first.
        if (!await _reloadGate.WaitAsync(0, ct)) return false;
        try
        {
            var candidates = new List<(TdxSessionCache Store, TdxSession Session)>();
            foreach (var store in stores)
            {
                var written = store.LastWriteUtc;
                if (!force && _seenWrites.TryGetValue(store, out var seen) && seen == written) continue;
                _seenWrites[store] = written;
                if (written == null || store.Load() is not { } session || string.IsNullOrEmpty(session.Token)) continue;
                if (IsRejected(session.Token)) continue;
                candidates.Add((store, session));
            }
            if (candidates.Count == 0) return false;

            var expected = await ExpectedAddressResolver(ct);
            var policy = new TdxSessionPolicy(UtcNow);
            foreach (var (store, session) in candidates.OrderByDescending(c => c.Session.ExpiryUtc))
            {
                var verified = TdxSsoIdentity.Verify(session.Token, expected);
                // Removed only when it is known to be someone else's or another
                // tenant's. An address that cannot be resolved, or a session that
                // has merely run low, is left alone.
                if (ReferenceEquals(store, SharedSession) && expected != null
                    && (!session.BelongsTo(expected, _config.BaseUrl) || !verified.Success))
                {
                    Log.Information("[tdx] Saved session is not this account's or tenant's; removing it");
                    store.Clear();
                    continue;
                }

                var held = _ssoSession;
                if (!policy.ShouldAdopt(session, expected, _config.BaseUrl, verified.Success, held?.Token, held?.ExpiryUtc))
                    continue;

                SetSsoToken(session.Token, session.ExpiryUtc, verified.UserEmail, session.UserName ?? verified.UserName);
                if (session.VerifiedMe is { } me) RememberMe(me);
                Log.Information("[tdx] Adopted a saved session for {User}, expiring {Expiry:u}",
                    session.UserName ?? "(unknown)", session.ExpiryUtc);
                SharedSessionAdopted?.Invoke(session);
                return true;
            }
            return false;
        }
        finally
        {
            _reloadGate.Release();
        }
    }

    private bool IsRejected(string token)
    {
        lock (_rejectedTokens) return _rejectedTokens.Contains(token);
    }

    /// <summary>
    /// TeamDynamix answered 401 to <paramref name="rejectedToken"/>. The token
    /// is marked bad and dropped, and when <paramref name="retry"/> a fresher
    /// saved session or one silent sign-in is tried, once. Returns the token to
    /// re-send the request with, or null to leave the 401 standing.
    /// </summary>
    internal async Task<string?> RecoverFromUnauthorizedAsync(string rejectedToken, bool retry, CancellationToken ct)
    {
        MarkRejected(rejectedToken);
        if (!retry || InsideSignIn.Value) return null;

        await _recoverGate.WaitAsync(ct);
        try
        {
            // Another request may have recovered while this one waited.
            if (CurrentSsoToken is { } current && current != rejectedToken) return current;
            if (await ReloadSharedSessionAsync(force: true, ct) && CurrentSsoToken is { } adopted) return adopted;
            if (Renewer is { } renew) return await renew(true) ? CurrentSsoToken : null;
            return await TrySilentHttpSignInAsync() ? CurrentSsoToken : null;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "[tdx] Recovering from a refused token failed");
            return null;
        }
        finally
        {
            _recoverGate.Release();
        }
    }

    /// <summary>Drop a token TeamDynamix refused, so neither this process nor its saved session offers it again.</summary>
    private void MarkRejected(string token)
    {
        lock (_rejectedTokens) _rejectedTokens.Add(token);
        if (SharedSession is { } own && own.Load() is { } saved && saved.Token == token) own.Clear();
        if (_ssoSession?.Token != token) return;

        _ssoToken = null;
        _ssoTokenExpiry = DateTime.MinValue;
        _ssoSession = null;
        Log.Warning("[tdx] TeamDynamix refused the signed-in token; dropping it");
        TokenRejected?.Invoke();
    }

    private async Task<bool> SetAuthorizationAsync()
    {
        var token = await GetAccessTokenAsync();
        if (string.IsNullOrEmpty(token))
        {
            return false;
        }

        _client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return true;
    }

    #endregion

    #region Assets

    /// <summary>
    /// Search for assets (partial results)
    /// </summary>
    public async Task<List<TdxAsset>> SearchAssetsAsync(string? searchText = null, int maxResults = 50)
    {
        if (!await SetAuthorizationAsync())
        {
            return new List<TdxAsset>();
        }

        try
        {
            var externalIdSearch = new TdxAssetSearchRequest
            {
                ExternalIds = string.IsNullOrWhiteSpace(searchText)
                    ? null
                    : new List<string> { searchText },
                MaxResults = maxResults
            };

            var assets = await PostAssetSearchAsync(externalIdSearch);
            if (assets.Count == 0 && !string.IsNullOrWhiteSpace(searchText))
            {
                var textSearch = new TdxAssetSearchRequest
                {
                    SearchText = searchText,
                    MaxResults = maxResults
                };

                assets = await PostAssetSearchAsync(textSearch);
            }

            return assets;
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Failed to search TDX assets");
            return new List<TdxAsset>();
        }
    }

    private async Task<List<TdxAsset>> PostAssetSearchAsync(TdxAssetSearchRequest request)
    {
        var url = _config.GetAssetsUrl("search");
        var content = new StringContent(JsonSerializer.Serialize(request, _jsonOptions), Encoding.UTF8, "application/json");
        var response = await _client.PostAsync(url, content);

        if (!response.IsSuccessStatusCode)
        {
            var error = await response.Content.ReadAsStringAsync();
            Log.Warning("TDX asset search failed: {Status} - {Error}", response.StatusCode, error);
            return new List<TdxAsset>();
        }

        var rawJson = await response.Content.ReadAsStringAsync();
        var assets = ParseAssetResponse(rawJson);
        if (assets.Count == 0)
        {
            var requestJson = JsonSerializer.Serialize(request, _jsonOptions);
            Log.Warning("TDX asset search returned no results. Request: {Request} Response: {Response}", requestJson, rawJson);
        }

        return assets;
    }

    private List<TdxAsset> ParseAssetResponse(string rawJson)
    {
        if (string.IsNullOrWhiteSpace(rawJson))
        {
            return new List<TdxAsset>();
        }

        using var doc = JsonDocument.Parse(rawJson);
        var root = doc.RootElement;

        if (root.ValueKind == JsonValueKind.Array)
        {
            var assets = JsonSerializer.Deserialize<List<TdxAsset>>(rawJson, _jsonOptions);
            return assets ?? new List<TdxAsset>();
        }

        if (root.ValueKind == JsonValueKind.Object)
        {
            foreach (var propertyName in new[] { "Items", "Assets", "Results", "Data", "Value" })
            {
                if (root.TryGetProperty(propertyName, out var property))
                {
                    if (property.ValueKind == JsonValueKind.Array)
                    {
                        var assets = JsonSerializer.Deserialize<List<TdxAsset>>(property.GetRawText(), _jsonOptions);
                        if (assets != null)
                        {
                            return assets;
                        }
                    }

                    if (property.ValueKind == JsonValueKind.Object)
                    {
                        var asset = JsonSerializer.Deserialize<TdxAsset>(property.GetRawText(), _jsonOptions);
                        if (asset != null)
                        {
                            return new List<TdxAsset> { asset };
                        }
                    }
                }
            }

            var singleAsset = JsonSerializer.Deserialize<TdxAsset>(rawJson, _jsonOptions);
            if (singleAsset != null)
            {
                return new List<TdxAsset> { singleAsset };
            }
        }

        return new List<TdxAsset>();
    }

    /// <summary>
    /// Get an asset by ID
    /// </summary>
    public async Task<TdxAsset?> GetAssetAsync(int assetId)
    {
        if (!await SetAuthorizationAsync())
        {
            return null;
        }

        try
        {
            var url = _config.GetAssetsUrl(assetId.ToString());
            var response = await _client.GetAsync(url);

            if (!response.IsSuccessStatusCode)
            {
                var error = await response.Content.ReadAsStringAsync();
                Log.Warning("TDX asset lookup failed: {Status} - {Error}", response.StatusCode, error);
                return null;
            }

            return await response.Content.ReadFromJsonAsync<TdxAsset>(_jsonOptions);
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Failed to get TDX asset");
            return null;
        }
    }

    #endregion

    #region Tickets

    /// <summary>
    /// Performs a strict, read-only ticket probe for desktop diagnostics.
    /// Unlike the user-facing list methods, this never converts authentication,
    /// transport, or HTTP failures into an indistinguishable empty result.
    /// </summary>
    public async Task<int> VerifyTicketAccessAsync()
    {
        if (!await SetAuthorizationAsync())
            throw new UnauthorizedAccessException("TeamDynamix SSO did not provide a bearer token");

        var search = new TicketSearchRequest { MaxResults = 1 };
        var content = new StringContent(JsonSerializer.Serialize(search, _jsonOptions), Encoding.UTF8, "application/json");
        var response = await _client.PostAsync(_config.GetTicketsUrl("search"), content);
        if (!response.IsSuccessStatusCode)
        {
            var body = (await response.Content.ReadAsStringAsync()).Trim();
            if (body.Length > 300) body = body[..300] + "…";
            throw new HttpRequestException(
                $"TeamDynamix ticket probe returned {(int)response.StatusCode} {response.ReasonPhrase}: {body}",
                null, response.StatusCode);
        }

        var tickets = await response.Content.ReadFromJsonAsync<List<TdxTicket>>(_jsonOptions);
        return tickets?.Count ?? 0;
    }

    /// <summary>
    /// Search for tickets
    /// </summary>
    public async Task<List<TdxTicket>> SearchTicketsAsync(TicketSearchRequest? search = null, int maxResults = 50)
    {
        if (!await SetAuthorizationAsync())
        {
            return new List<TdxTicket>();
        }

        try
        {
            search ??= new TicketSearchRequest();
            search.MaxResults = maxResults;

            var url = _config.GetTicketsUrl("search");
            var content = new StringContent(JsonSerializer.Serialize(search, _jsonOptions), Encoding.UTF8, "application/json");

            var response = await _client.PostAsync(url, content);

            if (!response.IsSuccessStatusCode)
            {
                var error = await response.Content.ReadAsStringAsync();
                Log.Warning("Failed to search tickets: {Status} - {Error}", response.StatusCode, error);
                return new List<TdxTicket>();
            }

            var tickets = await response.Content.ReadFromJsonAsync<List<TdxTicket>>(_jsonOptions);
            Log.Debug("Found {Count} tickets", tickets?.Count ?? 0);
            return tickets ?? new List<TdxTicket>();
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Failed to search tickets");
            return new List<TdxTicket>();
        }
    }

    /// <summary>
    /// Get a specific ticket by ID
    /// </summary>
    public async Task<TdxTicket?> GetTicketAsync(int ticketId)
    {
        if (!await SetAuthorizationAsync())
        {
            return null;
        }

        try
        {
            var url = _config.GetTicketsUrl(ticketId.ToString());
            var response = await _client.GetAsync(url);

            if (!response.IsSuccessStatusCode)
            {
                var error = await response.Content.ReadAsStringAsync();
                Log.Warning("Failed to get ticket {Id}: {Status} - {Error}", ticketId, response.StatusCode, error);
                return null;
            }

            return await response.Content.ReadFromJsonAsync<TdxTicket>(_jsonOptions);
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Failed to get ticket {Id}", ticketId);
            return null;
        }
    }

    /// <summary>
    /// Create a new ticket
    /// </summary>
    /// <remarks>
    /// TDX takes the notification choices as query parameters, not body fields;
    /// in the payload they silently notify nobody.
    /// </remarks>
    public async Task<TdxTicket?> CreateTicketAsync(
        CreateTicketRequest request, bool notifyRequestor = false, bool notifyResponsible = false)
    {
        if (!await SetAuthorizationAsync())
        {
            return null;
        }

        try
        {
            // Apply defaults from config
            request.TypeId = request.TypeId > 0 ? request.TypeId : _config.DefaultTypeId ?? 0;
            request.SourceId ??= _config.DefaultSourceId;
            request.PriorityId ??= _config.DefaultPriorityId;
            request.StatusId ??= _config.DefaultStatusId;
            request.AccountId ??= _config.DefaultAccountId;

            if (request.TypeId <= 0)
            {
                Log.Error("TypeId is required to create a ticket");
                return null;
            }

            var url = _config.GetTicketsUrl()
                + $"?NotifyRequestor={(notifyRequestor ? "true" : "false")}"
                + $"&NotifyResponsible={(notifyResponsible ? "true" : "false")}"
                + "&AllowRequestorCreation=false";
            var content = new StringContent(JsonSerializer.Serialize(request, _jsonOptions), Encoding.UTF8, "application/json");

            var response = await _client.PostAsync(url, content);

            if (!response.IsSuccessStatusCode)
            {
                var error = await response.Content.ReadAsStringAsync();
                Log.Error("Failed to create ticket: {Status} - {Error}", response.StatusCode, error);
                return null;
            }

            var ticket = await response.Content.ReadFromJsonAsync<TdxTicket>(_jsonOptions);
            Log.Information("Created ticket {Id}: {Title}", ticket?.Id, ticket?.Title);
            return ticket;
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Failed to create ticket");
            return null;
        }
    }

    /// <summary>
    /// Convert a sparse set of field updates into an RFC 6902 JSON Patch document.
    ///
    /// TDX's PATCH takes a JsonPatchDocument — an <em>array</em> of operations —
    /// not an object of field/value pairs. Posting the bare object is what
    /// produced:
    ///   "patch must not be null. Errors: The JsonPatchDocument was malformed
    ///    and could not be parsed."
    ///
    /// A null value is preserved as an explicit JSON null rather than dropped:
    /// clearing a field is a legitimate edit, and silently omitting it would
    /// turn "unset the assignee" into a no-op that reports success.
    /// </summary>
    /// <summary>
    /// The PATCH TeamDynamix accepts: a JSON Patch document (an array of
    /// operations) sent as plain <c>application/json</c>. The API refuses
    /// <c>application/json-patch+json</c> with 415, the media type RFC 6902
    /// names, which is what every Windows ticket edit sent until now. There is
    /// no POST fallback: POST to a ticket is the full-update route and would
    /// read an operations array as a ticket.
    /// </summary>
    internal HttpRequestMessage BuildPatchRequest(string url, List<Dictionary<string, object?>> patch) => new(HttpMethod.Patch, url)
    {
        Content = new StringContent(JsonSerializer.Serialize(patch, _jsonOptions), Encoding.UTF8, "application/json"),
    };

    internal static List<Dictionary<string, object?>> ToJsonPatch(IDictionary<string, object?> updates)
    {
        return updates
            .OrderBy(kv => kv.Key, StringComparer.Ordinal)
            .Select(kv => new Dictionary<string, object?>
            {
                ["op"] = "replace",
                // RFC 6902 pointers are /-prefixed, and ~ and / inside a field
                // name have to be escaped or the pointer silently addresses
                // something else.
                ["path"] = "/" + kv.Key.Replace("~", "~0").Replace("/", "~1"),
                ["value"] = kv.Value,
            })
            .ToList();
    }

    /// <summary>
    /// Update a ticket. <paramref name="updates"/> is a sparse map of field name
    /// to new value; it is sent as a JSON Patch document.
    /// <paramref name="notifyNewResponsible"/> asks TDX to email whoever the
    /// change makes responsible.
    /// </summary>
    public async Task<TdxTicket?> UpdateTicketAsync(int ticketId, IDictionary<string, object?> updates, bool notifyNewResponsible = false)
    {
        if (!await SetAuthorizationAsync())
        {
            return null;
        }

        if (updates.Count == 0)
        {
            Log.Debug("No changes for ticket {Id}; skipping the PATCH", ticketId);
            return await GetTicketAsync(ticketId);
        }

        try
        {
            var url = _config.GetTicketsUrl(ticketId.ToString());
            if (notifyNewResponsible) url += "?notifyNewResponsible=true";
            var patch = ToJsonPatch(updates);
            Log.Information("TDX PATCH ticket {Id} fields: {Fields}",
                ticketId, string.Join(", ", updates.Keys.OrderBy(k => k, StringComparer.Ordinal)));

            using var request = BuildPatchRequest(url, patch);
            using var response = await _client.SendAsync(request);

            if (!response.IsSuccessStatusCode)
            {
                var error = await response.Content.ReadAsStringAsync();
                Log.Warning("Failed to update ticket {Id}: {Status} - {Error}", ticketId, response.StatusCode, error);
                return null;
            }

            var ticket = await response.Content.ReadFromJsonAsync<TdxTicket>(_jsonOptions);
            Log.Debug("Updated ticket {Id}", ticketId);
            return ticket;
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Failed to update ticket {Id}", ticketId);
            return null;
        }
    }

    /// <summary>
    /// Set a ticket's parent. TDX takes the parent only through the full
    /// update, which replaces the ticket, so the current ticket is fetched and
    /// echoed back with the new ParentID. Pass null to clear the parent.
    /// </summary>
    public async Task<TdxTicket?> SetParentAsync(int ticketId, int? parentId)
    {
        if (!await SetAuthorizationAsync()) return null;

        try
        {
            var url = _config.GetTicketsUrl(ticketId.ToString());
            using var current = await _client.GetAsync(url);
            if (!current.IsSuccessStatusCode)
            {
                Log.Warning("Set parent: could not read ticket {Id}: {Status}", ticketId, current.StatusCode);
                return null;
            }
            using var doc = JsonDocument.Parse(await current.Content.ReadAsStringAsync());
            var body = TdxFullUpdate.Build(doc.RootElement, new Dictionary<string, object?> { ["ParentID"] = parentId });

            var content = new StringContent(JsonSerializer.Serialize(body, _jsonOptions), Encoding.UTF8, "application/json");
            var response = await _client.PostAsync(url, content);
            if (!response.IsSuccessStatusCode)
            {
                var error = await response.Content.ReadAsStringAsync();
                Log.Warning("Failed to set parent of ticket {Id}: {Status} - {Error}", ticketId, response.StatusCode, error);
                return null;
            }
            return await response.Content.ReadFromJsonAsync<TdxTicket>(_jsonOptions);
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Failed to set parent of ticket {Id}", ticketId);
            return null;
        }
    }

    /// <summary>
    /// Attach a file to a ticket: <c>POST /api/{appId}/tickets/{id}/attachments</c>,
    /// with the file as multipart form data. Returns false when TDX refuses it.
    /// </summary>
    public async Task<bool> UploadAttachmentAsync(int ticketId, string fileName, byte[] content)
    {
        try
        {
            await UploadAttachmentOrThrowAsync(ticketId, fileName, content);
            return true;
        }
        catch (TdxUploadException)
        {
            return false;
        }
    }

    /// <summary>
    /// Upload a file to a ticket, saying why when it does not land.
    ///
    /// TDX's feed endpoint takes no attachments, so a comment's files go to the
    /// ticket itself, the same place the web UI puts them, and appear in its
    /// Attachments list. <paramref name="isPrivate"/> hides the file from the
    /// client portal. Returns the attachment record when TDX sends one back.
    /// </summary>
    /// <exception cref="TdxUploadException">The file did not reach the ticket.</exception>
    public async Task<TdxAttachment?> UploadAttachmentOrThrowAsync(
        int ticketId, string fileName, byte[] content, string? mimeType = null,
        bool isPrivate = false, CancellationToken ct = default)
    {
        if (!await SetAuthorizationAsync())
            throw new TdxUploadException(fileName, (int)HttpStatusCode.Unauthorized);

        var form = new TdxMultipartForm(fileName, content, mimeType);
        var url = _config.GetTicketsUrl($"{ticketId}/attachments") + $"?isPrivate={(isPrivate ? "true" : "false")}";
        using var request = new HttpRequestMessage(HttpMethod.Post, url)
        {
            Content = new ByteArrayContent(form.Body),
        };
        request.Content.Headers.TryAddWithoutValidation("Content-Type", form.ContentType);
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));

        HttpResponseMessage response;
        try
        {
            response = await _client.SendAsync(request, ct);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "Failed to attach a file to ticket {Id}", ticketId);
            throw new TdxUploadException(fileName, 0, inner: ex);
        }

        using (response)
        {
            var body = await response.Content.ReadAsStringAsync(ct);
            if (!response.IsSuccessStatusCode)
            {
                Log.Warning("Failed to attach a file to ticket {Id}: {Status}", ticketId, (int)response.StatusCode);
                throw new TdxUploadException(fileName, (int)response.StatusCode, body);
            }

            // The record is a convenience: a success whose body does not
            // decode still means the file landed.
            try { return JsonSerializer.Deserialize<TdxAttachment>(body, _jsonOptions); }
            catch (JsonException) { return null; }
        }
    }

    /// <summary>
    /// The bytes of one attachment: <c>GET /api/attachments/{id}/content</c>.
    /// Null when TDX refuses it or the session is not signed in.
    /// </summary>
    public async Task<byte[]?> DownloadAttachmentAsync(Guid attachmentId, CancellationToken ct = default)
    {
        if (!await SetAuthorizationAsync()) return null;

        try
        {
            var response = await _client.GetAsync(_config.GetApiUrl($"attachments/{attachmentId}/content"), ct);
            if (!response.IsSuccessStatusCode)
            {
                Log.Warning("Failed to download attachment {Id}: {Status}", attachmentId, response.StatusCode);
                return null;
            }
            return await response.Content.ReadAsByteArrayAsync(ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Log.Error(ex, "Failed to download attachment {Id}", attachmentId);
            return null;
        }
    }

    /// <summary>
    /// Fetch an image a ticket body refers to: on the TeamDynamix host with the
    /// session, anywhere else anonymously and only from a public https host
    /// (<see cref="TdxBodyImageLoader"/>). The caller decides whether the
    /// person agreed to load images from other sites.
    /// </summary>
    /// <exception cref="TdxBodyImageException">The image was refused or could not be read.</exception>
    public Task<TdxBodyImageData> FetchBodyImageAsync(Uri url, CancellationToken ct = default) =>
        (_images ??= new TdxBodyImageLoader(_client.BaseAddress, GetAccessTokenAsync, _imageHandler)).FetchAsync(url, ct);

    /// <summary>
    /// Download an attachment into its own temporary folder, keeping the file
    /// name so the right app opens it. Each attachment gets a folder of its own
    /// so two files with the same name never overwrite each other.
    /// </summary>
    public async Task<string?> StageAttachmentAsync(TdxAttachment attachment, CancellationToken ct = default)
    {
        var bytes = await DownloadAttachmentAsync(attachment.Id, ct);
        if (bytes == null) return null;

        var folder = Path.Combine(Path.GetTempPath(), "FleetMate-Attachments", attachment.Id.ToString("N"));
        Directory.CreateDirectory(folder);
        var path = Path.Combine(folder, TicketAttachments.SafeFileName(attachment));
        await File.WriteAllBytesAsync(path, bytes, ct);
        // Marked as downloaded, so Windows treats it as it would a browser
        // download: SmartScreen, Protected View and the open prompt all apply.
        MarkOfTheWeb.Apply(path, _config.BaseUrl);
        return path;
    }

    /// <summary>
    /// Get feed entries (comments) for a ticket.
    /// </summary>
    /// <param name="includeReplies">
    /// Hydrate threaded replies. One extra request per threaded entry and none
    /// for the rest; pass false for a faster first paint.
    /// </param>
    public async Task<List<TdxFeedEntry>> GetTicketFeedAsync(int ticketId, bool includeReplies = true)
    {
        if (!await SetAuthorizationAsync())
        {
            return new List<TdxFeedEntry>();
        }

        try
        {
            var url = _config.GetTicketsUrl($"{ticketId}/feed");
            var response = await _client.GetAsync(url);

            if (!response.IsSuccessStatusCode)
            {
                var error = await response.Content.ReadAsStringAsync();
                Log.Warning("Failed to get feed for ticket {Id}: {Status} - {Error}", ticketId, response.StatusCode, error);
                return new List<TdxFeedEntry>();
            }

            var feed = await response.Content.ReadFromJsonAsync<List<TdxFeedEntry>>(_jsonOptions)
                       ?? new List<TdxFeedEntry>();

            return includeReplies ? await HydrateRepliesAsync(feed) : feed;
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Failed to get feed for ticket {Id}", ticketId);
            return new List<TdxFeedEntry>();
        }
    }

    /// <summary>
    /// Replace entries that have unloaded replies with copies carrying them.
    ///
    /// The ticket feed collection reports RepliesCount but always sends
    /// <c>Replies: []</c>, so without this every thread renders as nothing.
    /// </summary>
    private async Task<List<TdxFeedEntry>> HydrateRepliesAsync(List<TdxFeedEntry> feed)
    {
        var pending = feed.Where(e => e.HasUnloadedReplies).ToList();
        if (pending.Count == 0) return feed;

        Log.Debug("[tdx] Hydrating replies for {Count} feed entries", pending.Count);

        var loaded = await Task.WhenAll(pending.Select(async entry =>
        {
            var full = await GetFeedEntryAsync(entry.Id);
            return (entry.Id, Replies: full?.ReplyList.ToList() ?? new List<TdxFeedEntry>());
        }));

        var byId = loaded
            .Where(x => x.Replies.Count > 0)
            .ToDictionary(x => x.Id, x => x.Replies);

        return feed
            .Select(entry => byId.TryGetValue(entry.Id, out var replies) ? entry.WithReplies(replies) : entry)
            .ToList();
    }

    /// <summary>
    /// Fetch one feed entry from the tenant-level Feed API, which is the only
    /// endpoint that carries reply bodies.
    /// </summary>
    public async Task<TdxFeedEntry?> GetFeedEntryAsync(int feedEntryId)
    {
        if (!await SetAuthorizationAsync()) return null;

        try
        {
            var response = await _client.GetAsync(_config.GetApiUrl($"feed/{feedEntryId}"));
            if (!response.IsSuccessStatusCode)
            {
                Log.Debug("[tdx] Feed entry {Id} returned {Status}", feedEntryId, response.StatusCode);
                return null;
            }

            return await response.Content.ReadFromJsonAsync<TdxFeedEntry>(_jsonOptions);
        }
        catch (Exception ex)
        {
            Log.Debug(ex, "[tdx] Failed to fetch feed entry {Id}", feedEntryId);
            return null;
        }
    }

    /// <summary>
    /// Reply inside a comment's thread: <c>POST /api/feed/{id}/replies</c>,
    /// the route TeamDynamix 12.3 added (OpenAPI operation <c>Feed_AddReply</c>),
    /// which FleetMate for Mac uses. The body is the only field, so a reply
    /// cannot notify anyone or be private on its own. Threads are one level
    /// deep: replying to a reply means posting to its parent's id.
    ///
    /// Before 12.3 there was no such route (<c>OPTIONS /api/feed/{id}</c>
    /// answered <c>GET,DELETE</c>, and the ticket feed POST ignored every
    /// parent-id field), which is why quoting into a new comment came first.
    /// A site still on an older version answers 404, and the message says so.
    /// </summary>
    /// <param name="isHtml">The text is already HTML the body model wrote, and is sent as it is.</param>
    /// <exception cref="TdxFeedReplyException">The reply was not accepted.</exception>
    public async Task<TdxFeedEntry?> ReplyToFeedEntryAsync(int entryId, string plainText, bool isHtml = false)
    {
        if (string.IsNullOrWhiteSpace(plainText))
            throw new TdxFeedReplyException(entryId, null, "A reply needs some text.");
        if (!await SetAuthorizationAsync())
            throw new TdxFeedReplyException(entryId, 401, TdxFeedReplyException.Describe(System.Net.HttpStatusCode.Unauthorized));

        var request = isHtml ? TdxFeedReplyRequest.FromHtml(plainText.Trim()) : TdxFeedReplyRequest.FromPlainText(plainText.Trim());
        var url = _config.GetApiUrl($"feed/{entryId}/replies");
        var content = new StringContent(JsonSerializer.Serialize(request, _jsonOptions), Encoding.UTF8, "application/json");

        HttpResponseMessage response;
        try
        {
            response = await _client.PostAsync(url, content);
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Failed to reply to feed entry {Id}", entryId);
            throw new TdxFeedReplyException(entryId, null, TdxFeedReplyException.Describe(null), ex);
        }

        using (response)
        {
            if (!response.IsSuccessStatusCode)
            {
                var error = await response.Content.ReadAsStringAsync();
                Log.Warning("Failed to reply to feed entry {Id}: {Status} - {Error}", entryId, response.StatusCode, error);
                throw new TdxFeedReplyException(entryId, (int)response.StatusCode, TdxFeedReplyException.Describe(response.StatusCode));
            }

            Log.Debug("Replied to feed entry {Id}", entryId);
            try
            {
                return await response.Content.ReadFromJsonAsync<TdxFeedEntry>(_jsonOptions);
            }
            catch (Exception ex)
            {
                // Posted, but the answer did not read; a refresh shows it.
                Log.Debug(ex, "[tdx] Reply to {Id} posted; response did not decode", entryId);
                return null;
            }
        }
    }

    /// <summary>
    /// Delete a threaded reply: <c>DELETE /api/feed/{id}/replies/{replyId}</c>,
    /// the route FleetMate for Mac uses (TeamDynamix 12.3 and later).
    /// TeamDynamix replaces the reply's text with a deletion notice, and it
    /// cannot be restored. It needs one of the Delete feed-entry permissions.
    /// </summary>
    /// <exception cref="TdxFeedReplyException">The reply was not deleted.</exception>
    public async Task DeleteFeedReplyAsync(int entryId, int replyId)
    {
        if (!await SetAuthorizationAsync())
            throw new TdxFeedReplyException(entryId, 401, TdxFeedReplyException.DescribeDelete(System.Net.HttpStatusCode.Unauthorized));

        var url = _config.GetApiUrl(TdxFeedReplyRequest.DeletePath(entryId, replyId));
        HttpResponseMessage response;
        try
        {
            response = await _client.DeleteAsync(url);
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Failed to delete reply {ReplyId} on feed entry {Id}", replyId, entryId);
            throw new TdxFeedReplyException(entryId, null, TdxFeedReplyException.DescribeDelete(null), ex);
        }

        using (response)
        {
            if (!response.IsSuccessStatusCode)
            {
                var error = await response.Content.ReadAsStringAsync();
                Log.Warning("Failed to delete reply {ReplyId} on feed entry {Id}: {Status} - {Error}", replyId, entryId, response.StatusCode, error);
                throw new TdxFeedReplyException(entryId, (int)response.StatusCode, TdxFeedReplyException.DescribeDelete(response.StatusCode));
            }
            Log.Debug("Deleted reply {ReplyId} on feed entry {Id}", replyId, entryId);
        }
    }

    /// <summary>
    /// Post a top-level comment on a ticket, returning the created feed entry.
    ///
    /// Throws rather than reporting failure as a <c>false</c> return: a
    /// swallowed failure here looks exactly like a successful post the feed has
    /// not caught up with yet, so the operator retypes a comment that was in
    /// fact rejected.
    /// </summary>
    /// <exception cref="TdxCommentException">The comment was not accepted.</exception>
    public async Task<TdxFeedEntry?> AddCommentAsync(
        int ticketId, string comment, bool isPrivate = false,
        bool isRichHtml = false, IReadOnlyCollection<string>? notify = null)
    {
        if (!await SetAuthorizationAsync())
        {
            throw new TdxCommentException(ticketId, "not authenticated to TeamDynamix");
        }

        var request = new CreateFeedEntryRequest
        {
            Comments = comment,
            IsPrivate = isPrivate,
            IsRichHtml = isRichHtml,
            Notify = notify is { Count: > 0 } ? notify.ToList() : null,
        };

        var url = _config.GetTicketsUrl($"{ticketId}/feed");
        var content = new StringContent(
            JsonSerializer.Serialize(request, _jsonOptions), Encoding.UTF8, "application/json");

        HttpResponseMessage response;
        try
        {
            response = await _client.PostAsync(url, content);
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Failed to add comment to ticket {Id}", ticketId);
            throw new TdxCommentException(ticketId, ex.Message, ex);
        }

        if (!response.IsSuccessStatusCode)
        {
            var error = await response.Content.ReadAsStringAsync();
            Log.Warning("Failed to add comment to ticket {Id}: {Status} - {Error}",
                ticketId, response.StatusCode, error);
            throw new TdxCommentException(ticketId, $"{(int)response.StatusCode}: {error}");
        }

        Log.Debug("Added comment to ticket {Id}", ticketId);
        return await response.Content.ReadFromJsonAsync<TdxFeedEntry>(_jsonOptions);
    }

    #endregion

    #region Ticket people

    /// <summary>The people listed as contacts on a ticket (the web UI's People tab).</summary>
    /// <exception cref="TdxRequestException">TeamDynamix did not answer with the list.</exception>
    public Task<List<TdxPerson>> GetTicketContactsAsync(int ticketId, CancellationToken ct = default) =>
        GetJsonOrThrowAsync<List<TdxPerson>>(_config.GetTicketsUrl($"{ticketId}/contacts"), "read ticket contacts", ct);

    /// <summary>Add a person to a ticket's contacts.</summary>
    /// <exception cref="TdxRequestException">The contact was not added.</exception>
    public Task AddTicketContactAsync(int ticketId, Guid uid, CancellationToken ct = default) =>
        SendOrThrowAsync(HttpMethod.Post, _config.GetTicketsUrl($"{ticketId}/contacts/{uid}"), "add a contact", ct);

    /// <summary>Remove a person from a ticket's contacts.</summary>
    /// <exception cref="TdxRequestException">The contact was not removed.</exception>
    public Task RemoveTicketContactAsync(int ticketId, Guid uid, CancellationToken ct = default) =>
        SendOrThrowAsync(HttpMethod.Delete, _config.GetTicketsUrl($"{ticketId}/contacts/{uid}"), "remove a contact", ct);

    /// <summary>The members of a group, each carrying whether group notifications reach them.</summary>
    /// <exception cref="TdxRequestException">TeamDynamix did not answer with the members.</exception>
    public Task<List<TdxPerson>> GetGroupMembersAsync(int groupId, CancellationToken ct = default) =>
        GetJsonOrThrowAsync<List<TdxPerson>>(_config.GetApiUrl($"groups/{groupId}/members"), "read group members", ct);

    /// <summary>One person by UID.</summary>
    /// <exception cref="TdxRequestException">TeamDynamix did not answer with the person.</exception>
    public Task<TdxPerson> GetPersonAsync(Guid uid, CancellationToken ct = default) =>
        GetJsonOrThrowAsync<TdxPerson>(_config.GetPeopleUrl(uid.ToString()), "read a person", ct);

    /// <summary>
    /// Search tickets, throwing on failure. <see cref="SearchTicketsAsync"/>
    /// reports a failure as no tickets, which a caller that records how far it
    /// got would read as "nothing changed".
    /// </summary>
    /// <exception cref="TdxRequestException">The search failed.</exception>
    public Task<List<TdxTicket>> SearchTicketsOrThrowAsync(TicketSearchRequest search, CancellationToken ct = default) =>
        SendJsonOrThrowAsync<List<TdxTicket>>(HttpMethod.Post, _config.GetTicketsUrl("search"), search, "search tickets", ct);

    public Task<TdxTicket> GetTicketOrThrowAsync(int ticketId, CancellationToken ct = default) =>
        GetJsonOrThrowAsync<TdxTicket>(_config.GetTicketsUrl(ticketId.ToString()), "read the ticket", ct);

    public Task<TdxFeedEntry> GetFeedEntryOrThrowAsync(int entryId, CancellationToken ct = default) =>
        GetJsonOrThrowAsync<TdxFeedEntry>(_config.GetApiUrl($"feed/{entryId}"), "read the comment thread", ct);

    /// <summary>A ticket's feed without reply hydration, throwing on failure.</summary>
    /// <exception cref="TdxRequestException">The feed was not read.</exception>
    public Task<List<TdxFeedEntry>> GetTicketFeedOrThrowAsync(int ticketId, CancellationToken ct = default) =>
        GetJsonOrThrowAsync<List<TdxFeedEntry>>(_config.GetTicketsUrl($"{ticketId}/feed"), "read the ticket feed", ct);

    /// <summary>
    /// A ticket's feed with its replies, throwing when the feed cannot be read,
    /// so the pane can say so and offer Retry instead of showing an empty one.
    /// </summary>
    /// <exception cref="TdxRequestException">The feed was not read.</exception>
    public async Task<List<TdxFeedEntry>> GetTicketFeedWithRepliesOrThrowAsync(int ticketId, CancellationToken ct = default) =>
        await HydrateRepliesAsync(await GetTicketFeedOrThrowAsync(ticketId, ct));

    /// <summary>
    /// Signs in as the person at the keyboard without asking anything: the session
    /// FleetMate saved for this Windows account when it is still good, otherwise
    /// one silent attempt. <paramref name="ignoreSaved"/> skips the saved session
    /// for this run. Nothing is written to the saved session, so the app's own
    /// sign-in is never replaced or removed from here.
    /// </summary>
    /// <returns>True when a token for the operator is now held.</returns>
    public async Task<bool> SignInSilentlyAsync(bool ignoreSaved = false, CancellationToken ct = default)
    {
        if (!_config.SsoEnabled) return false;
        if (!ignoreSaved)
        {
            await ReloadSharedSessionAsync(force: true, ct);
            if (IsSsoAuthenticated) return true;
        }
        return await TrySilentHttpSignInAsync();
    }

    /// <summary>
    /// Reads one list the app depends on, the way the app reads it, and throws when
    /// TeamDynamix refuses it. The lookups the app uses keep their last list when a
    /// read fails, which would let a broken endpoint pass a check.
    /// </summary>
    /// <returns>How many entries came back.</returns>
    public async Task<int> CountListOrThrowAsync(TdxVerifyList list, CancellationToken ct = default)
    {
        var accounts = new Dictionary<string, object> { ["IsActive"] = true, ["MaxResults"] = 1000 };
        var groups = new Dictionary<string, object> { ["IsActive"] = true };
        var (method, url, body) = list switch
        {
            TdxVerifyList.Statuses => (HttpMethod.Get, _config.GetTicketsUrl("statuses"), (object?)null),
            TdxVerifyList.Types => (HttpMethod.Get, _config.GetTicketsUrl("types"), null),
            TdxVerifyList.Priorities => (HttpMethod.Get, _config.GetTicketsUrl("priorities"), null),
            TdxVerifyList.Forms => (HttpMethod.Get, _config.GetTicketsUrl("forms"), null),
            TdxVerifyList.Sources => (HttpMethod.Get, _config.GetTicketsUrl("sources"), null),
            TdxVerifyList.Accounts => (HttpMethod.Post, _config.GetApiUrl("accounts/search"), accounts),
            TdxVerifyList.Groups => (HttpMethod.Post, _config.GetApiUrl("groups/search"), groups),
            TdxVerifyList.Services => (HttpMethod.Get, _config.GetApiUrl("services"), null),
            TdxVerifyList.People => (HttpMethod.Get, _config.GetPeopleUrl("lookup?searchText=a&maxResults=5"), null),
            _ => throw new ArgumentOutOfRangeException(nameof(list)),
        };
        var items = await SendJsonOrThrowAsync<List<JsonElement>>(method, url, body, "read " + list.ToString().ToLowerInvariant(), ct);
        return items.Count;
    }

    private Task<T> GetJsonOrThrowAsync<T>(string url, string what, CancellationToken ct) =>
        SendJsonOrThrowAsync<T>(HttpMethod.Get, url, null, what, ct);

    private async Task<T> SendJsonOrThrowAsync<T>(HttpMethod method, string url, object? body, string what, CancellationToken ct)
    {
        using var response = await SendCheckedAsync(method, url, body, what, ct);
        try
        {
            return await response.Content.ReadFromJsonAsync<T>(_jsonOptions, ct)
                   ?? throw new TdxRequestException(what, "TeamDynamix sent an empty answer");
        }
        catch (JsonException ex)
        {
            throw new TdxRequestException(what, "TeamDynamix sent an answer that could not be read", ex);
        }
    }

    private async Task SendOrThrowAsync(HttpMethod method, string url, string what, CancellationToken ct)
    {
        using var _ = await SendCheckedAsync(method, url, null, what, ct);
    }

    private async Task<HttpResponseMessage> SendCheckedAsync(
        HttpMethod method, string url, object? body, string what, CancellationToken ct)
    {
        if (!await SetAuthorizationAsync())
            throw new TdxRequestException(what, "not signed in to TeamDynamix");

        using var request = new HttpRequestMessage(method, url);
        if (body != null)
            request.Content = new StringContent(JsonSerializer.Serialize(body, _jsonOptions), Encoding.UTF8, "application/json");

        HttpResponseMessage response;
        try
        {
            response = await _client.SendAsync(request, ct);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "TDX could not {What}", what);
            throw new TdxRequestException(what, ex.Message, ex);
        }

        if (response.IsSuccessStatusCode) return response;

        var error = (await response.Content.ReadAsStringAsync(ct)).Trim();
        if (error.Length > 300) error = error[..300] + "…";
        Log.Warning("TDX could not {What}: {Status}", what, (int)response.StatusCode);
        var status = response.StatusCode;
        response.Dispose();
        throw new TdxRequestException(what, $"{(int)status} {error}".Trim(), statusCode: status);
    }

    #endregion

    #region Workflow

    // The workflow routes, against the documented TDWebApi contract:
    //   GET  api/{appId}/tickets/{id}/workflow                  → TicketWorkflow, or null
    //   GET  api/{appId}/tickets/{id}/workflow/actions?stepId=  → actions for the signed-in user
    //   POST api/{appId}/tickets/{id}/workflow/approve          → TicketWorkflowStepActionResult
    //   PUT  api/{appId}/tickets/{id}/workflow?newWorkflowId=&allowRemoveExisting=
    //                                                           → the updated Ticket
    // All of them take the ticketing application's ID, never the assets one.
    // Reassigning a step (workflow/reassign) needs an admin service account
    // and is deliberately absent.
    //
    // Every workflow request runs as the operator and nobody else: it carries
    // the operator's own unexpired SSO token, captured once and set on that
    // request. It does not go through the general token resolver and does not
    // inherit the client's default Authorization header, so no other
    // credential can widen what an approval is attributed to. No token, or an
    // expired one, means no request at all.
    //
    // Logs name the operation, the ticket and the status or failure kind only —
    // never a response body, a URL or an exception, which can carry ticket
    // content or a sign-in page.

    /// <inheritdoc />
    public async Task<TdxTicketWorkflow?> GetTicketWorkflowAsync(int ticketId, CancellationToken ct = default)
    {
        using var response = await SendWorkflowAsync(
            () => new HttpRequestMessage(HttpMethod.Get, _config.GetTicketsUrl($"{ticketId}/workflow")),
            WorkflowOperation.ReadWorkflow, ticketId, ct);
        return await ReadWorkflowJsonAsync<TdxTicketWorkflow>(response, WorkflowOperation.ReadWorkflow, ticketId, ct);
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<TdxWorkflowStepAction>> GetWorkflowStepActionsAsync(
        int ticketId, string stepId, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(stepId))
            throw new ArgumentException("A workflow step ID is required.", nameof(stepId));

        // stepId is a required query parameter; without it the route answers
        // for no step at all.
        var url = _config.GetTicketsUrl($"{ticketId}/workflow/actions") + "?stepId=" + Uri.EscapeDataString(stepId);
        using var response = await SendWorkflowAsync(
            () => new HttpRequestMessage(HttpMethod.Get, url), WorkflowOperation.ReadActions, ticketId, ct);
        var actions = await ReadWorkflowJsonAsync<List<TdxWorkflowStepAction>>(response, WorkflowOperation.ReadActions, ticketId, ct);

        // An action without an ID cannot be performed, so it is not offered.
        return (actions ?? new()).Where(a => !string.IsNullOrEmpty(a.Id)).ToList();
    }

    /// <inheritdoc />
    public async Task<TdxWorkflowActionResult> PerformWorkflowActionAsync(
        int ticketId, TdxWorkflowApproveRequest request, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(request.StepId) || string.IsNullOrEmpty(request.ActionId))
            throw new ArgumentException("A workflow action needs both a step and an action ID.", nameof(request));

        using var response = await SendWorkflowAsync(
            () => BuildWorkflowApproveRequest(ticketId, request), WorkflowOperation.PerformAction, ticketId, ct);
        var result = await ReadWorkflowJsonAsync<TdxWorkflowActionResult>(response, WorkflowOperation.PerformAction, ticketId, ct)
            ?? throw new TdxWorkflowException(
                $"TeamDynamix answered the workflow action on ticket {ticketId} with no result, so it is unknown whether it happened.",
                (int)response.StatusCode);

        if (result.IsSuccessful)
            Log.Information("[tdx] Workflow action performed on ticket {Id} (workflow updated: {Updated})",
                ticketId, result.WasWorkflowUpdated);
        else
            Log.Warning("[tdx] Workflow action refused on ticket {Id} ({Count} validation errors)",
                ticketId, result.Errors?.Count ?? 0);
        return result;
    }

    /// <summary>
    /// The approve POST: the step and action IDs exactly as TeamDynamix gave
    /// them, and the comments only when there are some.
    /// </summary>
    internal HttpRequestMessage BuildWorkflowApproveRequest(int ticketId, TdxWorkflowApproveRequest request)
    {
        var body = new TdxWorkflowApproveRequest
        {
            StepId = request.StepId,
            ActionId = request.ActionId,
            Comments = string.IsNullOrWhiteSpace(request.Comments) ? null : request.Comments,
        };
        return new HttpRequestMessage(HttpMethod.Post, _config.GetTicketsUrl($"{ticketId}/workflow/approve"))
        {
            Content = new StringContent(JsonSerializer.Serialize(body, _jsonOptions), Encoding.UTF8, "application/json"),
        };
    }

    /// <inheritdoc />
    public async Task<TdxTicket?> AssignTicketWorkflowAsync(
        int ticketId, int newWorkflowId, bool allowRemoveExisting, CancellationToken ct = default)
    {
        if (newWorkflowId <= 0)
            throw new ArgumentOutOfRangeException(nameof(newWorkflowId), "A workflow ID is required.");

        using var response = await SendWorkflowAsync(
            () => BuildAssignWorkflowRequest(ticketId, newWorkflowId, allowRemoveExisting),
            WorkflowOperation.AssignWorkflow, ticketId, ct);
        TdxTicket? ticket;
        try
        {
            ticket = await ReadWorkflowJsonAsync<TdxTicket>(response, WorkflowOperation.AssignWorkflow, ticketId, ct);
        }
        catch (TdxWorkflowException ex)
        {
            // A 2xx with an unreadable body: the change may well have landed.
            throw new TdxWorkflowException(ex.Message, ex.StatusCode, ex.InnerException, outcomeUnknown: true);
        }
        Log.Information("[tdx] Workflow assigned on ticket {Id} (replacing allowed: {AllowRemove})",
            ticketId, allowRemoveExisting);
        return ticket;
    }

    /// <summary>
    /// The workflow PUT. Both parameters go in the query string, as the
    /// contract declares them; there is no body. One call replaces the
    /// workflow — never a DELETE and a PUT, which would leave the ticket with
    /// none if the second failed.
    /// </summary>
    internal HttpRequestMessage BuildAssignWorkflowRequest(int ticketId, int newWorkflowId, bool allowRemoveExisting) =>
        new(HttpMethod.Put, _config.GetTicketsUrl($"{ticketId}/workflow")
            + "?newWorkflowId=" + newWorkflowId.ToString(System.Globalization.CultureInfo.InvariantCulture)
            + "&allowRemoveExisting=" + (allowRemoveExisting ? "true" : "false"));

    private enum WorkflowOperation { ReadWorkflow, ReadActions, PerformAction, AssignWorkflow }

    private static bool IsWrite(WorkflowOperation operation) =>
        operation is WorkflowOperation.PerformAction or WorkflowOperation.AssignWorkflow;

    private static string Describe(WorkflowOperation operation, int ticketId) => operation switch
    {
        WorkflowOperation.ReadWorkflow => $"read the workflow of ticket {ticketId}",
        WorkflowOperation.ReadActions => $"read the workflow actions of ticket {ticketId}",
        WorkflowOperation.AssignWorkflow => $"change the workflow of ticket {ticketId}",
        _ => $"perform the workflow action on ticket {ticketId}",
    };

    /// <summary>
    /// The operator's own SSO token, captured with its expiry as one value, or
    /// null when there is none or it has expired. Never resolves, refreshes or
    /// substitutes a credential.
    /// </summary>
    private string? CaptureOperatorToken()
    {
        var session = _ssoSession;
        return session != null && DateTime.UtcNow < session.ExpiryUtc ? session.Token : null;
    }

    private async Task<HttpResponseMessage> SendWorkflowAsync(
        Func<HttpRequestMessage> build, WorkflowOperation operation, int ticketId, CancellationToken ct)
    {
        var token = CaptureOperatorToken();
        if (token == null)
        {
            Log.Information("[tdx] Workflow {Operation} for ticket {Id} not sent: no signed-in TeamDynamix session",
                operation, ticketId);
            throw new TdxWorkflowException(
                "Your TeamDynamix sign-in has expired or is missing. Sign in again to use the workflow.", 401);
        }

        using var request = build();
        // Per request, so the client's default header — whatever set it last —
        // is never what authorizes a workflow call.
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        // A 401 marks the token bad, but a workflow call is never re-sent with another one.
        request.Options.Set(TdxReauthHandler.NoRetry, true);

        HttpResponseMessage response;
        try
        {
            response = await _client.SendAsync(request, ct);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            var timedOut = ex is TaskCanceledException or TimeoutException;
            Log.Warning("[tdx] Workflow {Operation} for ticket {Id} failed: {Kind}",
                operation, ticketId, timedOut ? "timeout" : ex.GetType().Name);
            throw new TdxWorkflowException(timedOut
                ? $"TeamDynamix did not answer in time when asked to {Describe(operation, ticketId)}."
                : $"Could not reach TeamDynamix to {Describe(operation, ticketId)}.", null, ex,
                // A write that timed out or lost its connection may have been applied.
                outcomeUnknown: IsWrite(operation));
        }

        if (response.IsSuccessStatusCode) return response;

        var status = (int)response.StatusCode;
        response.Dispose();
        Log.Warning("[tdx] Workflow {Operation} for ticket {Id} failed: HTTP {Status}", operation, ticketId, status);
        throw new TdxWorkflowException(status switch
        {
            401 => "Your TeamDynamix sign-in has expired. Sign in again to use the workflow.",
            403 => $"You do not have permission to {Describe(operation, ticketId)}.",
            404 => $"TeamDynamix could not find ticket {ticketId} or its workflow.",
            429 => "TeamDynamix is limiting requests right now. Wait a minute and try again.",
            _ => $"TeamDynamix could not {Describe(operation, ticketId)} (HTTP {status}).",
        }, status);
    }

    private async Task<T?> ReadWorkflowJsonAsync<T>(
        HttpResponseMessage response, WorkflowOperation operation, int ticketId, CancellationToken ct)
        where T : class
    {
        var text = await response.Content.ReadAsStringAsync(ct);
        if (string.IsNullOrWhiteSpace(text)) return null;
        try
        {
            return JsonSerializer.Deserialize<T>(text, _jsonOptions);
        }
        catch (JsonException ex)
        {
            Log.Warning("[tdx] Workflow {Operation} for ticket {Id}: unreadable response", operation, ticketId);
            throw new TdxWorkflowException(
                $"TeamDynamix sent an answer FleetMate could not read when asked to {Describe(operation, ticketId)}.",
                (int)response.StatusCode, ex);
        }
    }

    #endregion

    #region People

    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, (List<TdxEligibleAssignment> Items, DateTime Expiry)> _eligibleCache = new();

    /// <summary>
    /// People and groups the ticketing application accepts as a ticket's
    /// responsible, matching <paramref name="searchText"/>:
    /// <c>GET /api/{appId}/tickets/resources?searchText=</c>.
    ///
    /// This is TDX's own eligibility rule, the list its web Responsible picker
    /// draws from, rather than the whole people directory. TDX answers at most
    /// five matches per search, so the picker searches as you type. Answers
    /// are cached per search for the reference-data lifetime, since the
    /// eligible set changes only with application access.
    /// </summary>
    /// <exception cref="TdxRequestException">The search failed.</exception>
    public async Task<List<TdxEligibleAssignment>> SearchEligibleResponsiblesAsync(string searchText, CancellationToken ct = default)
    {
        var key = (searchText ?? "").Trim().ToLowerInvariant();
        if (_eligibleCache.TryGetValue(key, out var cached) && DateTime.UtcNow < cached.Expiry) return cached.Items;

        var items = await GetJsonOrThrowAsync<List<TdxEligibleAssignment>>(
            _config.GetTicketsUrl("resources") + "?searchText=" + Uri.EscapeDataString(key),
            "search people and groups", ct);
        _eligibleCache[key] = (items, DateTime.UtcNow.Add(_cacheDuration));
        return items;
    }

    /// <summary>
    /// Look people up by name or email, for the Reassign picker. Empty on any
    /// failure — a picker with no matches is the honest outcome of a failed
    /// lookup, and the operator can retry.
    /// </summary>
    public async Task<List<TdxPerson>> SearchPeopleAsync(string searchText, int maxResults = 10)
    {
        if (string.IsNullOrWhiteSpace(searchText) || !await SetAuthorizationAsync())
            return new List<TdxPerson>();

        try
        {
            var url = _config.GetPeopleUrl(
                $"lookup?searchText={Uri.EscapeDataString(searchText.Trim())}&maxResults={maxResults}");
            var response = await _client.GetAsync(url);
            if (!response.IsSuccessStatusCode)
            {
                Log.Warning("TDX people lookup failed: {Status}", response.StatusCode);
                return new List<TdxPerson>();
            }

            return await response.Content.ReadFromJsonAsync<List<TdxPerson>>(_jsonOptions) ?? new List<TdxPerson>();
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "TDX people lookup failed");
            return new List<TdxPerson>();
        }
    }

    private TdxPerson? _me;

    /// <summary>
    /// Seed the signed-in person from a restored session. Ignored unless the
    /// person's email is the signed-in address.
    /// </summary>
    public void RememberMe(TdxPerson person)
    {
        if (!string.IsNullOrWhiteSpace(_ssoUserId)
            && string.Equals(person.PrimaryEmail?.Trim(), _ssoUserId.Trim(), StringComparison.OrdinalIgnoreCase))
            _me = person;
    }

    /// <summary>The signed-in operator's token, while it is unexpired; for saving the session.</summary>
    public string? CurrentSsoToken => IsSsoAuthenticated ? _ssoToken : null;

    /// <summary>The signed-in operator's token expiry (UTC).</summary>
    public DateTime CurrentSsoExpiry => _ssoTokenExpiry;

    /// <summary>
    /// Find the signed-in person by their SSO email, throwing when TDX does not
    /// answer. Used to check that a restored session is still accepted, where
    /// <see cref="GetMeAsync"/> would read a refusal as "no match".
    /// </summary>
    /// <exception cref="TdxRequestException">TDX refused the token or did not answer.</exception>
    public async Task<TdxPerson?> ProbeMeAsync(CancellationToken ct = default)
    {
        var email = _ssoUserId;
        if (string.IsNullOrWhiteSpace(email) || !email.Contains('@')) return null;

        var matches = await GetJsonOrThrowAsync<List<TdxPerson>>(
            _config.GetPeopleUrl($"lookup?searchText={Uri.EscapeDataString(email.Trim())}&maxResults=5"),
            "look up the signed-in person", ct);
        _me = matches.FirstOrDefault(p => string.Equals(p.PrimaryEmail, email, StringComparison.OrdinalIgnoreCase))
              ?? (matches.Count == 1 ? matches[0] : null);
        return _me;
    }

    /// <summary>
    /// The signed-in operator as a TDX person, resolved once per sign-in from
    /// the SSO email the way the macOS app does it. Null when nobody is signed
    /// in or the lookup finds no exact email match.
    /// </summary>
    public async Task<TdxPerson?> GetMeAsync()
    {
        var email = _ssoUserId;
        if (string.IsNullOrWhiteSpace(email) || !email.Contains('@')) return null;
        if (_me != null && string.Equals(_me.PrimaryEmail, email, StringComparison.OrdinalIgnoreCase))
            return _me;

        var matches = await SearchPeopleAsync(email, 5);
        _me = matches.FirstOrDefault(p => string.Equals(p.PrimaryEmail, email, StringComparison.OrdinalIgnoreCase))
              ?? (matches.Count == 1 ? matches[0] : null);
        return _me;
    }

    #endregion

    #region Reference Data

    /// <summary>
    /// Get ticket statuses
    /// </summary>
    public async Task<Dictionary<int, string>> GetStatusesAsync()
    {
        if (_statusCache.Count > 0 && DateTime.UtcNow < _refDataExpiry)
        {
            return _statusCache;
        }

        if (!await SetAuthorizationAsync())
        {
            return _statusCache;
        }

        try
        {
            var url = _config.GetTicketsUrl("statuses");
            var response = await _client.GetAsync(url);

            if (response.IsSuccessStatusCode)
            {
                var statuses = await response.Content.ReadFromJsonAsync<List<TdxStatusItem>>(_jsonOptions);
                _statusCache.Clear();
                foreach (var status in statuses ?? new List<TdxStatusItem>())
                {
                    _statusCache[status.Id] = status.Name ?? $"Status {status.Id}";
                }
                _refDataExpiry = DateTime.UtcNow.Add(_cacheDuration);
            }
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "Failed to load ticket statuses");
        }

        return _statusCache;
    }

    /// <summary>
    /// Get ticket types
    /// </summary>
    public async Task<Dictionary<int, string>> GetTypesAsync()
    {
        if (_typeCache.Count > 0 && DateTime.UtcNow < _refDataExpiry)
        {
            return _typeCache;
        }

        if (!await SetAuthorizationAsync())
        {
            return _typeCache;
        }

        try
        {
            var url = _config.GetTicketsUrl("types");
            var response = await _client.GetAsync(url);

            if (response.IsSuccessStatusCode)
            {
                var types = await response.Content.ReadFromJsonAsync<List<TdxTypeItem>>(_jsonOptions);
                _typeCache.Clear();
                foreach (var type in types ?? new List<TdxTypeItem>())
                {
                    _typeCache[type.Id] = type.Name ?? $"Type {type.Id}";
                }
            }
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "Failed to load ticket types");
        }

        return _typeCache;
    }

    /// <summary>
    /// Get ticket priorities
    /// </summary>
    public async Task<Dictionary<int, string>> GetPrioritiesAsync()
    {
        if (_priorityCache.Count > 0 && DateTime.UtcNow < _refDataExpiry)
        {
            return _priorityCache;
        }

        if (!await SetAuthorizationAsync())
        {
            return _priorityCache;
        }

        try
        {
            var url = _config.GetTicketsUrl("priorities");
            var response = await _client.GetAsync(url);

            if (response.IsSuccessStatusCode)
            {
                var priorities = await response.Content.ReadFromJsonAsync<List<TdxPriorityItem>>(_jsonOptions);
                _priorityCache.Clear();
                foreach (var priority in priorities ?? new List<TdxPriorityItem>())
                {
                    _priorityCache[priority.Id] = priority.Name ?? $"Priority {priority.Id}";
                }
            }
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "Failed to load ticket priorities");
        }

        return _priorityCache;
    }

    private readonly Dictionary<string, (Dictionary<int, string> Items, DateTime Expiry)> _lookupCache = new();

    /// <summary>The ticketing application's forms, active ones only, for the detail pane's Form picker.</summary>
    public Task<Dictionary<int, string>> GetFormsAsync() =>
        GetLookupAsync("forms", () => _client.GetAsync(_config.GetTicketsUrl("forms")),
            (List<TdxLookupItem> items) => items.Where(i => i.Active != false));

    /// <summary>Services, labelled by their full category path where TDX supplies one.</summary>
    public Task<Dictionary<int, string>> GetServicesAsync() =>
        GetLookupAsync("services", () => _client.GetAsync(_config.GetApiUrl("services")),
            (List<TdxLookupItem> items) => items.Where(i => i.IsActive != false)
                .Select(i => string.IsNullOrWhiteSpace(i.CompositeName) ? i : new TdxLookupItem { Id = i.Id, Name = i.CompositeName }));

    /// <summary>Active groups, for the detail pane's Group picker.</summary>
    public Task<Dictionary<int, string>> GetGroupsAsync() =>
        GetLookupAsync("groups", () => _client.PostAsync(_config.GetApiUrl("groups/search"),
                new StringContent(JsonSerializer.Serialize(new Dictionary<string, object> { ["IsActive"] = true }, _jsonOptions),
                    Encoding.UTF8, "application/json")),
            (List<TdxLookupItem> items) => items.Where(i => i.IsActive != false));

    /// <summary>
    /// One reference list, cached like statuses and priorities. A failed read
    /// keeps the last list it had, and an empty one means the picker offers
    /// only the ticket's own value.
    /// </summary>
    private async Task<Dictionary<int, string>> GetLookupAsync(
        string key, Func<Task<HttpResponseMessage>> send, Func<List<TdxLookupItem>, IEnumerable<TdxLookupItem>> select)
    {
        if (_lookupCache.TryGetValue(key, out var cached) && DateTime.UtcNow < cached.Expiry) return cached.Items;
        var last = cached.Items ?? new Dictionary<int, string>();
        if (!await SetAuthorizationAsync()) return last;

        try
        {
            using var response = await send();
            if (!response.IsSuccessStatusCode)
            {
                Log.Warning("Failed to load ticket {Lookup}: {Status}", key, response.StatusCode);
                return last;
            }
            var items = await response.Content.ReadFromJsonAsync<List<TdxLookupItem>>(_jsonOptions) ?? new();
            var result = new Dictionary<int, string>();
            foreach (var item in select(items))
            {
                if (item.Id > 0 && !string.IsNullOrWhiteSpace(item.Name)) result[item.Id] = item.Name!;
            }
            _lookupCache[key] = (result, DateTime.UtcNow.Add(_cacheDuration));
            return result;
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "Failed to load ticket {Lookup}", key);
            return last;
        }
    }

    #endregion

    private TdxTicketTaskService? _tasks;

    /// <summary>
    /// The ticket-task routes, as the signed-in operator only: they share this
    /// client but authorize each request with the captured operator token.
    /// </summary>
    public TdxTicketTaskService Tasks =>
        _tasks ??= new TdxTicketTaskService(_client, _config, _jsonOptions, CaptureOperatorToken,
            () => IsSsoAuthenticated ? _ssoUserId : null);

    public void Dispose()
    {
        _client.Dispose();
        _images?.Dispose();
        _reloadGate.Dispose();
        _recoverGate.Dispose();
    }
}

// Helper classes for reference data
internal class TdxStatusItem
{
    public int Id { get; set; }
    public string? Name { get; set; }
    public string? StatusClass { get; set; }
}

internal class TdxTypeItem
{
    public int Id { get; set; }
    public string? Name { get; set; }
}

/// <summary>A form, service or group: the fields the detail pane's pickers need.</summary>
internal class TdxLookupItem
{
    public int Id { get; set; }
    public string? Name { get; set; }
    public string? CompositeName { get; set; }
    public bool? IsActive { get; set; }
    public bool? Active { get; set; }
}

internal class TdxPriorityItem
{
    public int Id { get; set; }
    public string? Name { get; set; }
    public double Order { get; set; }
}
