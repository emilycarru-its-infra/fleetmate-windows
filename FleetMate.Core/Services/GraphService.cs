using System.Diagnostics;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using FleetMate.Core.Models.Devices;
using FleetMate.Core.Models.Identity;
using FleetMate.Core.Config;
using Serilog;
using FleetMate.Core.Services.Activity;

namespace FleetMate.Core.Services;

/// <summary>
/// Microsoft Graph service for Intune devices and Entra ID users/groups
/// Uses Azure CLI SSO for authentication
/// </summary>
public partial class GraphService : IDisposable
{
    private readonly HttpClient _client;
    private readonly GraphConfig _config;
    private readonly JsonSerializerOptions _jsonOptions;

    // Token caching lives in EntraTokenSource, which is shared across services
    // so one broker call serves every consumer of a given audience.

    /// <summary>
    /// Graph's hard ceiling for <c>$top</c> on directory collections.
    ///
    /// Asking for more is not merely capped — the request fails outright with
    /// <c>Request_UnsupportedQuery</c> ("Invalid page size specified: '1000'.
    /// Must be between 1 and 999 inclusive"), so a caller wanting 1000 groups
    /// gets zero of them and the UI shows an empty state.
    /// </summary>
    private const int MaxGraphPageSize = 999;

    /// <summary>
    /// Page size for a request that wants <paramref name="limit"/> results in
    /// total. This is a <em>page</em> size, not a cap on the result: the paged
    /// calls here follow <c>@odata.nextLink</c> until they reach the limit, so
    /// the 999 ceiling bounds a page rather than the answer.
    /// </summary>
    private int PageSizeFor(int limit) =>
        Math.Min(Math.Min(limit, _config.PageSize), MaxGraphPageSize);

    /// <summary>
    /// Fields to request for a user.
    ///
    /// Graph's default projection for /users omits most of this — including
    /// <c>accountEnabled</c>, which then decodes to null and renders every
    /// single user as Disabled. An explicit $select is not an optimisation here;
    /// without it the data is silently wrong.
    /// </summary>
    private const string UserSelect =
        "id,displayName,userPrincipalName,mail,givenName,surname,jobTitle,department," +
        "officeLocation,mobilePhone,businessPhones,accountEnabled,createdDateTime," +
        "employeeId,employeeType,companyName,usageLocation," +
        "onPremisesSamAccountName,onPremisesDistinguishedName,onPremisesSyncEnabled";

    // Caches
    private readonly Dictionary<string, (EntraUser user, DateTime expiry)> _userCache = new();
    private readonly Dictionary<string, (EntraGroup group, DateTime expiry)> _groupCache = new();
    private readonly TimeSpan _cacheDuration;

    // Microsoft Graph resource ID
    private const string GraphResourceId = "https://graph.microsoft.com";

    // When true, Graph calls run inside an aze elevation session (the domain
    // identity's token never leaves Azure). Default on; FLEETMATE_GRAPH_TRANSPORT=direct
    // falls back to a local az-minted token + direct HTTP.
    private readonly bool _useElevation;

    /// <summary>
    /// Whether elevated calls actually reached Graph. Read this before reporting
    /// an absence: a failed call and a genuine "no such record" both arrive here
    /// as null.
    /// </summary>
    public ElevationStatus Elevation { get; } = new();

    public GraphService(GraphConfig config, ElevationConfig? elevation = null)
    {
        _config = config;
        _cacheDuration = TimeSpan.FromMinutes(config.CacheMinutes);

        _useElevation = !string.Equals(
            Environment.GetEnvironmentVariable("FLEETMATE_GRAPH_TRANSPORT"), "direct",
            StringComparison.OrdinalIgnoreCase);

        // Both transports wait out Graph throttling (429, or 503 with Retry-After).
        _client = _useElevation
            ? new HttpClient(new ActivityLogHandler("Microsoft Graph", new GraphThrottlingHandler(new ElevationHttpHandler(elevation ?? new ElevationConfig(), Elevation))))
            {
                BaseAddress = new Uri("https://graph.microsoft.com/v1.0/"),
                Timeout = TimeSpan.FromSeconds(300) // the one-time ~30s container cold start, plus up to three throttle waits
            }
            : new HttpClient(new ActivityLogHandler("Microsoft Graph", new GraphThrottlingHandler(new HttpClientHandler())))
            {
                BaseAddress = new Uri("https://graph.microsoft.com/v1.0/"),
                // Room for up to three throttle waits of at most 60 s each.
                Timeout = TimeSpan.FromSeconds(240)
            };

        _jsonOptions = new JsonSerializerOptions
        {
            PropertyNameCaseInsensitive = true,
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase
        };
    }

    #region Authentication

    /// <summary>
    /// Get a Graph access token for the operator, brokered from their Windows
    /// sign-in.
    ///
    /// Graph is secretless. There are exactly two ways FleetMate reaches it:
    /// this delegated token, and — for privileged Intune/Entra writes — an
    /// <see cref="ElevationSession"/> running as a managed identity, whose token
    /// never leaves Azure. Client secrets and per-scope service principals were
    /// removed deliberately; a secret sitting in the registry of every admin
    /// workstation is the thing this design exists to avoid.
    /// </summary>
    private async Task<string?> GetAccessTokenAsync()
    {
        var source = EntraTokenSource.Shared
            ?? EntraTokenSource.Configure(_config.TenantId, _config.ClientId);

        try
        {
            return await source.GetTokenAsync(GraphResourceId);
        }
        catch (EntraTokenException ex)
        {
            Log.Error("Failed to get Microsoft Graph access token: {Message}", ex.Message);
            return null;
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Failed to get Microsoft Graph access token");
            return null;
        }
    }

    private async Task<bool> SetAuthorizationAsync()
    {
        // In elevation mode the in-session `az rest` authenticates as the domain
        // identity; no local token is needed and none is attached.
        if (_useElevation) return true;

        var token = await GetAccessTokenAsync();
        if (string.IsNullOrEmpty(token))
        {
            return false;
        }

        _client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return true;
    }

    /// <summary>
    /// Read a response body for error logging (truncated). In elevation mode the
    /// <see cref="ElevationHttpHandler"/> packs the real failure — e.g. "aze elevation
    /// is not configured" or the underlying Graph error — into a BadGateway body, so
    /// surfacing it here stops elevation/auth failures from silently looking like a
    /// missing user or group.
    /// </summary>
    private static async Task<string> ReadErrorBodyAsync(HttpResponseMessage response)
    {
        try
        {
            var body = (await response.Content.ReadAsStringAsync())?.Trim() ?? "";
            return body.Length > 600 ? body[..600] + "…" : body;
        }
        catch { return "(no body)"; }
    }


    #endregion

    #region Intune Devices

    /// <summary>
    /// Get all managed devices from Intune
    /// </summary>
    public async Task<List<IntuneDevice>> GetManagedDevicesAsync(string? filter = null, int limit = 100)
    {
        if (!await SetAuthorizationAsync())
        {
            Log.Warning("Failed to authenticate to Microsoft Graph");
            return new List<IntuneDevice>();
        }

        var allDevices = new List<IntuneDevice>();
        var url = "deviceManagement/managedDevices";

        var queryParams = new List<string> { $"$top={PageSizeFor(limit)}" };
        if (!string.IsNullOrEmpty(filter))
        {
            queryParams.Add($"$filter={Uri.EscapeDataString(filter)}");
        }
        url += "?" + string.Join("&", queryParams);

        try
        {
            while (!string.IsNullOrEmpty(url) && allDevices.Count < limit)
            {
                var response = await _client.GetAsync(url);

                if (!response.IsSuccessStatusCode)
                {
                    var error = await response.Content.ReadAsStringAsync();
                    Log.Warning("Failed to get managed devices: {Status} - {Error}", response.StatusCode, error);
                    break;
                }

                var result = await response.Content.ReadFromJsonAsync<IntuneDeviceListResponse>(_jsonOptions);
                if (result?.Value != null)
                {
                    allDevices.AddRange(result.Value);
                    foreach (var device in result.Value) ActivityLog.Shared.Remember(device.SerialNumber, device.Id);
                }

                // Handle pagination
                url = result?.NextLink;
                if (url != null && url.StartsWith(_client.BaseAddress!.ToString()))
                {
                    url = url.Substring(_client.BaseAddress.ToString().Length);
                }
            }

            Log.Debug("Retrieved {Count} managed devices from Intune", allDevices.Count);
            return allDevices.Take(limit).ToList();
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Failed to get managed devices");
            return new List<IntuneDevice>();
        }
    }

    /// <summary>
    /// Get a device by serial number
    /// </summary>
    public async Task<IntuneDevice?> GetDeviceBySerialAsync(string serialNumber)
    {
        var devices = await GetDevicesBySerialAsync(serialNumber, 1);
        return devices.FirstOrDefault();
    }

    /// <summary>
    /// Every Intune record with exactly this serial. A re-enrolled machine
    /// leaves its old record behind until it ages out, so there can be more
    /// than one; destructive actions must refuse rather than pick. A value
    /// that isn't a serial is never sent to Graph.
    /// </summary>
    public async Task<List<IntuneDevice>> GetDevicesBySerialAsync(string serialNumber, int limit = 10)
    {
        if (!ODataFilter.IsSerial(serialNumber)) return new List<IntuneDevice>();
        return await GetManagedDevicesAsync($"serialNumber eq {ODataFilter.Serial(serialNumber)}", limit);
    }

    /// <summary>One Intune record by its managedDevice id, or null when there is none.</summary>
    public async Task<IntuneDevice?> GetManagedDeviceByIdAsync(string managedDeviceId)
    {
        if (!ODataFilter.IsGuid(managedDeviceId)) return null;
        var devices = await GetManagedDevicesAsync($"id eq {ODataFilter.Guid(managedDeviceId)}", 1);
        return devices.FirstOrDefault();
    }

    /// <summary>
    /// Get a device by name
    /// </summary>
    public async Task<IntuneDevice?> GetDeviceByNameAsync(string deviceName)
    {
        var filter = $"deviceName eq {ODataFilter.Literal(deviceName)}";
        var devices = await GetManagedDevicesAsync(filter, 1);
        return devices.FirstOrDefault();
    }

    /// <summary>
    /// Search devices by name pattern
    /// </summary>
    public async Task<List<IntuneDevice>> SearchDevicesAsync(string query, int limit = 50)
    {
        var filter = $"startswith(deviceName, {ODataFilter.Literal(query)})";
        return await GetManagedDevicesAsync(filter, limit);
    }

    /// <summary>
    /// Get compliance policy states for a device
    /// </summary>
    public async Task<List<DeviceCompliancePolicyState>> GetDeviceComplianceAsync(string deviceId)
    {
        if (!await SetAuthorizationAsync())
        {
            return new List<DeviceCompliancePolicyState>();
        }

        try
        {
            var url = $"deviceManagement/managedDevices/{deviceId}/deviceCompliancePolicyStates";
            var response = await _client.GetAsync(url);

            if (!response.IsSuccessStatusCode)
            {
                Log.Warning("Failed to get compliance states for device {DeviceId}: {Status}", deviceId, response.StatusCode);
                return new List<DeviceCompliancePolicyState>();
            }

            var result = await response.Content.ReadFromJsonAsync<CompliancePolicyStatesResponse>(_jsonOptions);
            return result?.Value ?? new List<DeviceCompliancePolicyState>();
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Failed to get compliance states for device {DeviceId}", deviceId);
            return new List<DeviceCompliancePolicyState>();
        }
    }

    /// <summary>
    /// Get non-compliant devices
    /// </summary>
    public async Task<List<IntuneDevice>> GetNonCompliantDevicesAsync(int limit = 100)
    {
        var filter = "complianceState eq 'noncompliant'";
        return await GetManagedDevicesAsync(filter, limit);
    }

    /// <summary>
    /// Get a device by ID
    /// </summary>
    public async Task<IntuneDevice?> GetDeviceByIdAsync(string deviceId)
    {
        if (!await SetAuthorizationAsync())
        {
            return null;
        }

        try
        {
            var url = $"deviceManagement/managedDevices/{deviceId}";
            var response = await _client.GetAsync(url);

            if (!response.IsSuccessStatusCode)
            {
                Log.Warning("Failed to get device {DeviceId}: {Status} - {Error}", deviceId, response.StatusCode, await ReadErrorBodyAsync(response));
                return null;
            }

            return await response.Content.ReadFromJsonAsync<IntuneDevice>(_jsonOptions);
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Failed to get device {DeviceId}", deviceId);
            return null;
        }
    }

    #endregion

    #region Intune Device Actions

    /// <summary>
    /// Result of a device action
    /// </summary>
    public class DeviceActionResult
    {
        public bool Success { get; set; }
        public string DeviceId { get; set; } = string.Empty;
        public string Action { get; set; } = string.Empty;
        public string? Message { get; set; }
    }

    /// <summary>
    /// Force sync a managed device
    /// </summary>
    public async Task<DeviceActionResult> SyncDeviceAsync(string deviceId)
    {
        if (!await SetAuthorizationAsync())
        {
            return new DeviceActionResult { Success = false, DeviceId = deviceId, Action = "syncDevice", Message = "Not authenticated" };
        }

        try
        {
            var url = $"deviceManagement/managedDevices/{deviceId}/syncDevice";
            var response = await _client.PostAsync(url, null);

            if (response.IsSuccessStatusCode || response.StatusCode == System.Net.HttpStatusCode.NoContent)
            {
                Log.Information("Sync triggered for device {DeviceId}", deviceId);
                return new DeviceActionResult { Success = true, DeviceId = deviceId, Action = "syncDevice" };
            }

            var error = await response.Content.ReadAsStringAsync();
            Log.Warning("Failed to sync device {DeviceId}: {Status} - {Error}", deviceId, response.StatusCode, error);
            return new DeviceActionResult { Success = false, DeviceId = deviceId, Action = "syncDevice", Message = error };
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Failed to sync device {DeviceId}", deviceId);
            return new DeviceActionResult { Success = false, DeviceId = deviceId, Action = "syncDevice", Message = ex.Message };
        }
    }

    /// <summary>
    /// Sync multiple devices in parallel
    /// </summary>
    public async Task<List<DeviceActionResult>> SyncDevicesAsync(IEnumerable<string> deviceIds)
    {
        var ids = deviceIds.ToList();
        return await ActivityLog.Shared.RunAsync("Sync devices", "Microsoft Graph", ActivityLog.Shared.SerialsFor(ids),
            async () => (await Task.WhenAll(ids.Select(SyncDeviceAsync))).ToList());
    }

    /// <summary>
    /// Reboot a managed device
    /// </summary>
    public async Task<DeviceActionResult> RebootDeviceAsync(string deviceId)
    {
        if (!await SetAuthorizationAsync())
        {
            return new DeviceActionResult { Success = false, DeviceId = deviceId, Action = "rebootNow", Message = "Not authenticated" };
        }

        try
        {
            var url = $"deviceManagement/managedDevices/{deviceId}/rebootNow";
            var response = await _client.PostAsync(url, null);

            if (response.IsSuccessStatusCode || response.StatusCode == System.Net.HttpStatusCode.NoContent)
            {
                Log.Information("Reboot triggered for device {DeviceId}", deviceId);
                return new DeviceActionResult { Success = true, DeviceId = deviceId, Action = "rebootNow" };
            }

            var error = await response.Content.ReadAsStringAsync();
            Log.Warning("Failed to reboot device {DeviceId}: {Status} - {Error}", deviceId, response.StatusCode, error);
            return new DeviceActionResult { Success = false, DeviceId = deviceId, Action = "rebootNow", Message = error };
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Failed to reboot device {DeviceId}", deviceId);
            return new DeviceActionResult { Success = false, DeviceId = deviceId, Action = "rebootNow", Message = ex.Message };
        }
    }

    /// <summary>
    /// Reboot multiple devices
    /// </summary>
    public async Task<List<DeviceActionResult>> RebootDevicesAsync(IEnumerable<string> deviceIds)
    {
        var ids = deviceIds.ToList();
        return await ActivityLog.Shared.RunAsync("Restart devices", "Microsoft Graph", ActivityLog.Shared.SerialsFor(ids),
            async () => (await Task.WhenAll(ids.Select(RebootDeviceAsync))).ToList());
    }

    /// <summary>
    /// Fresh Start (cleanWindowsDevice): reinstall Windows and remove
    /// preinstalled OEM apps; the device stays enrolled and Entra-joined.
    /// Windows-only — Graph rejects it for other platforms.
    /// </summary>
    public async Task<DeviceActionResult> FreshStartDeviceAsync(string deviceId, bool keepUserData = true, bool confirmed = false)
    {
        var guard = RequireConfirmation(confirmed, "cleanWindowsDevice", deviceId);
        if (guard != null) return guard;

        if (!await SetAuthorizationAsync())
        {
            return new DeviceActionResult { Success = false, DeviceId = deviceId, Action = "cleanWindowsDevice", Message = "Not authenticated" };
        }

        try
        {
            var url = $"deviceManagement/managedDevices/{deviceId}/cleanWindowsDevice";
            var body = new StringContent(
                System.Text.Json.JsonSerializer.Serialize(new { keepUserData }),
                System.Text.Encoding.UTF8, "application/json");
            var response = await _client.PostAsync(url, body);

            if (response.IsSuccessStatusCode || response.StatusCode == System.Net.HttpStatusCode.NoContent)
            {
                Log.Information("Fresh Start triggered for device {DeviceId}", deviceId);
                return new DeviceActionResult { Success = true, DeviceId = deviceId, Action = "cleanWindowsDevice" };
            }

            var error = await response.Content.ReadAsStringAsync();
            Log.Warning("Failed Fresh Start for {DeviceId}: {Status} - {Error}", deviceId, response.StatusCode, error);
            return new DeviceActionResult { Success = false, DeviceId = deviceId, Action = "cleanWindowsDevice", Message = error };
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Failed Fresh Start for device {DeviceId}", deviceId);
            return new DeviceActionResult { Success = false, DeviceId = deviceId, Action = "cleanWindowsDevice", Message = ex.Message };
        }
    }

    public async Task<List<DeviceActionResult>> FreshStartDevicesAsync(IEnumerable<string> deviceIds, bool keepUserData = true, bool confirmed = false)
    {
        var results = new List<DeviceActionResult>();
        foreach (var id in deviceIds)
            results.Add(await FreshStartDeviceAsync(id, keepUserData, confirmed));
        return results;
    }

    /// <summary>
    /// Per-setting compliance states for one policy on one device — the rows
    /// of the compliance troubleshooting lightbox.
    /// </summary>
    public async Task<List<ComplianceSettingState>> GetPolicySettingStatesAsync(string deviceId, string policyId)
    {
        if (!await SetAuthorizationAsync()) return new List<ComplianceSettingState>();

        var states = new List<ComplianceSettingState>();
        try
        {
            var url = $"deviceManagement/managedDevices/{deviceId}/deviceCompliancePolicyStates/{policyId}/settingStates?$top=100";
            while (!string.IsNullOrEmpty(url))
            {
                var response = await _client.GetAsync(url);
                if (!response.IsSuccessStatusCode)
                {
                    Log.Warning("Failed to get setting states for {DeviceId}/{PolicyId}: {Status}", deviceId, policyId, response.StatusCode);
                    break;
                }
                var result = await response.Content.ReadFromJsonAsync<ComplianceSettingStatesResponse>(_jsonOptions);
                if (result?.Value != null) states.AddRange(result.Value);
                url = result?.NextLink;
                if (url != null && url.StartsWith(_client.BaseAddress!.ToString()))
                    url = url.Substring(_client.BaseAddress.ToString().Length);
            }
            return states;
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Failed to get setting states for {DeviceId}/{PolicyId}", deviceId, policyId);
            return states;
        }
    }

    /// <summary>
    /// The compliance policy definition with its scheduled actions and
    /// assignments expanded, flattened for display. Policies are a family of
    /// Graph types with different requirement properties, so the typed keys
    /// are read generically. Needs DeviceManagementConfiguration.Read.All;
    /// without it AccessDenied is set instead of failing.
    /// </summary>
    public async Task<CompliancePolicyDefinition?> GetCompliancePolicyDefinitionAsync(string policyId)
    {
        if (!await SetAuthorizationAsync()) return null;

        try
        {
            var url = $"deviceManagement/deviceCompliancePolicies/{policyId}"
                + "?$expand=scheduledActionsForRule($expand=scheduledActionConfigurations),assignments";
            var response = await _client.GetAsync(url);
            if (response.StatusCode is System.Net.HttpStatusCode.Forbidden or System.Net.HttpStatusCode.Unauthorized)
            {
                return new CompliancePolicyDefinition { AccessDenied = true };
            }
            if (!response.IsSuccessStatusCode)
            {
                Log.Warning("Failed to get policy definition {PolicyId}: {Status}", policyId, response.StatusCode);
                return null;
            }

            using var doc = System.Text.Json.JsonDocument.Parse(await response.Content.ReadAsStringAsync());
            var root = doc.RootElement;
            var definition = new CompliancePolicyDefinition();

            var skip = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            {
                "id", "displayName", "description", "createdDateTime", "lastModifiedDateTime",
                "version", "roleScopeTagIds", "scheduledActionsForRule", "assignments"
            };

            foreach (var prop in root.EnumerateObject())
            {
                // Skip odata annotations, both top-level ("@odata.type") and
                // property-scoped ("assignments@odata.context").
                if (prop.Name.Contains("@odata"))
                {
                    if (prop.Name == "@odata.type")
                        definition.PlatformType = PolicyTypeToPlatform(prop.Value.GetString());
                    continue;
                }
                if (prop.Name == "displayName") { definition.DisplayName = prop.Value.GetString(); continue; }
                if (prop.Name == "description") { definition.Description = prop.Value.GetString(); continue; }
                if (prop.Name == "version" && prop.Value.ValueKind == System.Text.Json.JsonValueKind.Number)
                {
                    definition.Version = prop.Value.GetInt32();
                    continue;
                }
                if (skip.Contains(prop.Name)) continue;

                // Requirement properties: primitives only, and only ones that say
                // something (null and false mean "not required" on these types).
                var value = prop.Value.ValueKind switch
                {
                    System.Text.Json.JsonValueKind.String => prop.Value.GetString(),
                    System.Text.Json.JsonValueKind.Number => prop.Value.GetRawText(),
                    System.Text.Json.JsonValueKind.True => "Yes",
                    _ => null
                };
                if (!string.IsNullOrEmpty(value))
                    definition.Requirements.Add(new KeyValuePair<string, string>(HumanizeKey(prop.Name), value!));
            }

            if (root.TryGetProperty("scheduledActionsForRule", out var rules))
            {
                foreach (var rule in rules.EnumerateArray())
                {
                    if (!rule.TryGetProperty("scheduledActionConfigurations", out var configs)) continue;
                    foreach (var config in configs.EnumerateArray())
                    {
                        var action = config.TryGetProperty("actionType", out var a) ? a.GetString() : null;
                        var hours = config.TryGetProperty("gracePeriodHours", out var g) && g.ValueKind == System.Text.Json.JsonValueKind.Number
                            ? g.GetInt32() : 0;
                        if (action == null) continue;
                        var label = HumanizeKey(action);
                        definition.ScheduledActions.Add(hours == 0
                            ? $"{label} — immediately"
                            : $"{label} — after {(hours % 24 == 0 ? $"{hours / 24} day{(hours / 24 == 1 ? "" : "s")}" : $"{hours} hours")}");
                    }
                }
            }

            if (root.TryGetProperty("assignments", out var assignments))
            {
                foreach (var assignment in assignments.EnumerateArray())
                {
                    if (assignment.TryGetProperty("target", out var target)
                        && target.TryGetProperty("groupId", out var groupId)
                        && groupId.GetString() is { Length: > 0 } id)
                    {
                        definition.AssignedGroupIds.Add(id);
                    }
                }
            }

            return definition;
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Failed to get policy definition {PolicyId}", policyId);
            return null;
        }
    }

    private static string? PolicyTypeToPlatform(string? odataType) => odataType switch
    {
        null => null,
        var t when t.Contains("windows10", StringComparison.OrdinalIgnoreCase) => "Windows",
        var t when t.Contains("macOS", StringComparison.OrdinalIgnoreCase) => "macOS",
        var t when t.Contains("ios", StringComparison.OrdinalIgnoreCase) => "iOS",
        var t when t.Contains("android", StringComparison.OrdinalIgnoreCase) => "Android",
        _ => odataType.Replace("#microsoft.graph.", "")
    };

    private static string HumanizeKey(string key)
    {
        var spaced = System.Text.RegularExpressions.Regex.Replace(key, "([a-z0-9])([A-Z])", "$1 $2");
        return char.ToUpperInvariant(spaced[0]) + spaced[1..];
    }

    /// <summary>
    /// Group memberships of a DEVICE object: resolve the directory object by
    /// its Entra device id, then read its memberOf. The macOS detail panel's
    /// Group Membership section reads the same way.
    /// </summary>
    public async Task<List<EntraGroup>> GetDeviceGroupMembershipsAsync(string azureAdDeviceId)
    {
        if (!await SetAuthorizationAsync())
        {
            return new List<EntraGroup>();
        }

        try
        {
            if (!ODataFilter.IsGuid(azureAdDeviceId)) return new List<EntraGroup>();
            // Encode the whole filter once; encoding inside the literal left the
            // quotes raw and the id encoded twice on the elevation transport.
            var lookupUrl = $"devices?$filter={Uri.EscapeDataString($"deviceId eq {ODataFilter.Guid(azureAdDeviceId)}")}&$select=id";
            var lookupResponse = await _client.GetAsync(lookupUrl);
            if (!lookupResponse.IsSuccessStatusCode)
            {
                Log.Warning("Failed to resolve device object for {DeviceId}: {Status}", azureAdDeviceId, lookupResponse.StatusCode);
                return new List<EntraGroup>();
            }

            var lookup = await lookupResponse.Content.ReadFromJsonAsync<UserMemberOfResponse>(_jsonOptions);
            var objectId = lookup?.Value?.FirstOrDefault()?.Id;
            if (string.IsNullOrEmpty(objectId)) return new List<EntraGroup>();

            var groups = new List<EntraGroup>();
            var url = $"devices/{objectId}/memberOf";
            while (!string.IsNullOrEmpty(url))
            {
                var response = await _client.GetAsync(url);
                if (!response.IsSuccessStatusCode)
                {
                    Log.Warning("Failed to get device groups for {DeviceId}: {Status}", azureAdDeviceId, response.StatusCode);
                    break;
                }

                var result = await response.Content.ReadFromJsonAsync<UserMemberOfResponse>(_jsonOptions);
                if (result?.Value != null)
                {
                    foreach (var obj in result.Value.Where(o => o.IsGroup))
                    {
                        groups.Add(new EntraGroup
                        {
                            Id = obj.Id,
                            DisplayName = obj.DisplayName ?? string.Empty,
                            Description = obj.Description
                        });
                    }
                }

                url = result?.NextLink;
                if (url != null && url.StartsWith(_client.BaseAddress!.ToString()))
                {
                    url = url.Substring(_client.BaseAddress.ToString().Length);
                }
            }

            return groups;
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Failed to get device group memberships for {DeviceId}", azureAdDeviceId);
            return new List<EntraGroup>();
        }
    }

    /// <summary>
    /// Remote lock a device with optional PIN
    /// </summary>
    // Defense-in-depth: destructive fleet actions (remoteLock/wipe/retire/remediation)
    // must be invoked with an explicit confirmed flag. Callers gate on their own
    // confirmation first (CLI --confirm, GUI MessageBox) then pass confirmed: true; a
    // caller that forgets is refused here rather than silently firing the action.
    private static DeviceActionResult? RequireConfirmation(bool confirmed, string action, string? deviceId = null)
    {
        if (confirmed) return null;
        Log.Warning("Refused unconfirmed destructive action {Action} for {Target}", action, deviceId ?? "(fleet)");
        return new DeviceActionResult
        {
            Success = false, DeviceId = deviceId ?? string.Empty, Action = action,
            Message = "Confirmation required: this destructive action must be invoked with confirmed: true."
        };
    }

    public async Task<DeviceActionResult> RemoteLockDeviceAsync(string deviceId, string? pin = null, bool confirmed = false)
    {
        var guard = RequireConfirmation(confirmed, "remoteLock", deviceId);
        if (guard != null) return guard;

        if (!await SetAuthorizationAsync())
        {
            return new DeviceActionResult { Success = false, DeviceId = deviceId, Action = "remoteLock", Message = "Not authenticated" };
        }

        try
        {
            var url = $"deviceManagement/managedDevices/{deviceId}/remoteLock";
            HttpResponseMessage response;

            if (!string.IsNullOrEmpty(pin))
            {
                var body = new { pin };
                var content = new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json");
                response = await _client.PostAsync(url, content);
            }
            else
            {
                response = await _client.PostAsync(url, null);
            }

            if (response.IsSuccessStatusCode || response.StatusCode == System.Net.HttpStatusCode.NoContent)
            {
                Log.Information("Remote lock triggered for device {DeviceId}", deviceId);
                return new DeviceActionResult { Success = true, DeviceId = deviceId, Action = "remoteLock" };
            }

            var error = await response.Content.ReadAsStringAsync();
            Log.Warning("Failed to lock device {DeviceId}: {Status} - {Error}", deviceId, response.StatusCode, error);
            return new DeviceActionResult { Success = false, DeviceId = deviceId, Action = "remoteLock", Message = error };
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Failed to lock device {DeviceId}", deviceId);
            return new DeviceActionResult { Success = false, DeviceId = deviceId, Action = "remoteLock", Message = ex.Message };
        }
    }

    /// <summary>
    /// Remote lock multiple devices
    /// </summary>
    public async Task<List<DeviceActionResult>> RemoteLockDevicesAsync(IEnumerable<string> deviceIds, string? pin = null, bool confirmed = false)
    {
        var ids = deviceIds.ToList();
        return await ActivityLog.Shared.RunAsync("Lock devices", "Microsoft Graph", ActivityLog.Shared.SerialsFor(ids),
            async () => (await Task.WhenAll(ids.Select(id => RemoteLockDeviceAsync(id, pin, confirmed)))).ToList());
    }

    /// <summary>
    /// Wipe a device (factory reset)
    /// </summary>
    public async Task<DeviceActionResult> WipeDeviceAsync(string deviceId, bool keepEnrollmentData = false, bool keepUserData = false, bool confirmed = false)
    {
        var guard = RequireConfirmation(confirmed, "wipe", deviceId);
        if (guard != null) return guard;

        if (!await SetAuthorizationAsync())
        {
            return new DeviceActionResult { Success = false, DeviceId = deviceId, Action = "wipe", Message = "Not authenticated" };
        }

        try
        {
            var url = $"deviceManagement/managedDevices/{deviceId}/wipe";
            var body = new { keepEnrollmentData, keepUserData };
            var content = new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json");

            var response = await _client.PostAsync(url, content);

            if (response.IsSuccessStatusCode || response.StatusCode == System.Net.HttpStatusCode.NoContent)
            {
                Log.Information("Wipe triggered for device {DeviceId}", deviceId);
                return new DeviceActionResult { Success = true, DeviceId = deviceId, Action = "wipe" };
            }

            var error = await response.Content.ReadAsStringAsync();
            Log.Warning("Failed to wipe device {DeviceId}: {Status} - {Error}", deviceId, response.StatusCode, error);
            return new DeviceActionResult { Success = false, DeviceId = deviceId, Action = "wipe", Message = error };
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Failed to wipe device {DeviceId}", deviceId);
            return new DeviceActionResult { Success = false, DeviceId = deviceId, Action = "wipe", Message = ex.Message };
        }
    }

    /// <summary>
    /// Retire a device (remove company data)
    /// </summary>
    public async Task<DeviceActionResult> RetireDeviceAsync(string deviceId, bool confirmed = false)
    {
        var guard = RequireConfirmation(confirmed, "retire", deviceId);
        if (guard != null) return guard;

        if (!await SetAuthorizationAsync())
        {
            return new DeviceActionResult { Success = false, DeviceId = deviceId, Action = "retire", Message = "Not authenticated" };
        }

        try
        {
            var url = $"deviceManagement/managedDevices/{deviceId}/retire";
            var response = await _client.PostAsync(url, null);

            if (response.IsSuccessStatusCode || response.StatusCode == System.Net.HttpStatusCode.NoContent)
            {
                Log.Information("Retire triggered for device {DeviceId}", deviceId);
                return new DeviceActionResult { Success = true, DeviceId = deviceId, Action = "retire" };
            }

            var error = await response.Content.ReadAsStringAsync();
            Log.Warning("Failed to retire device {DeviceId}: {Status} - {Error}", deviceId, response.StatusCode, error);
            return new DeviceActionResult { Success = false, DeviceId = deviceId, Action = "retire", Message = error };
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Failed to retire device {DeviceId}", deviceId);
            return new DeviceActionResult { Success = false, DeviceId = deviceId, Action = "retire", Message = ex.Message };
        }
    }

    /// <summary>
    /// AutoPilot Reset a device (wipe with keepEnrollmentData).
    ///
    /// Keeps the OS, drivers, Wi-Fi and enrollment, removing user profiles, apps
    /// and settings so the machine returns to OOBE ready for the next user. This
    /// is the reset shared and lab endpoints use; it is not supported on Entra
    /// hybrid-joined devices, which fail with an explicit Graph error rather
    /// than silently doing nothing.
    /// </summary>
    public async Task<DeviceActionResult> AutopilotResetDeviceAsync(string deviceId, bool keepUserData = false, bool confirmed = false)
    {
        const string action = "autopilotReset";
        var guard = RequireConfirmation(confirmed, action, deviceId);
        if (guard != null) return guard;

        if (!await SetAuthorizationAsync())
            return new DeviceActionResult { Success = false, DeviceId = deviceId, Action = action, Message = "Not authenticated" };

        try
        {
            var (url, body) = AutopilotResetRequest(deviceId, keepUserData);
            var content = new StringContent(body, Encoding.UTF8, "application/json");

            var response = await _client.PostAsync(url, content);

            if (response.IsSuccessStatusCode || response.StatusCode == System.Net.HttpStatusCode.NoContent)
            {
                Log.Information("AutoPilot Reset triggered for device {DeviceId}", deviceId);
                return new DeviceActionResult { Success = true, DeviceId = deviceId, Action = action };
            }

            var error = await ReadErrorBodyAsync(response);
            Log.Warning("Failed to AutoPilot Reset device {DeviceId}: {Status} - {Error}", deviceId, response.StatusCode, error);
            return new DeviceActionResult { Success = false, DeviceId = deviceId, Action = action, Message = error };
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Failed to AutoPilot Reset device {DeviceId}", deviceId);
            return new DeviceActionResult { Success = false, DeviceId = deviceId, Action = action, Message = ex.Message };
        }
    }

    /// <summary>
    /// Autopilot Reset is a wipe that keeps the enrollment: Windows goes back
    /// to the Autopilot experience and re-provisions. It is NOT
    /// cleanWindowsDevice, which is Fresh Start (a reinstall that leaves the
    /// device as it was enrolled).
    /// </summary>
    internal static (string Url, string Body) AutopilotResetRequest(string deviceId, bool keepUserData = false) =>
        ($"deviceManagement/managedDevices/{deviceId}/wipe",
         JsonSerializer.Serialize(new { keepEnrollmentData = true, keepUserData }));

    /// <summary>Factory-reset multiple devices.</summary>
    public async Task<List<DeviceActionResult>> WipeDevicesAsync(IEnumerable<string> deviceIds, bool keepEnrollmentData = false, bool keepUserData = false, bool confirmed = false)
    {
        var ids = deviceIds.ToList();
        return await ActivityLog.Shared.RunAsync("Erase devices", "Microsoft Graph", ActivityLog.Shared.SerialsFor(ids),
            async () => (await Task.WhenAll(ids.Select(id => WipeDeviceAsync(id, keepEnrollmentData, keepUserData, confirmed)))).ToList());
    }

    /// <summary>Retire multiple devices (remove company data, unenroll).</summary>
    public async Task<List<DeviceActionResult>> RetireDevicesAsync(IEnumerable<string> deviceIds, bool confirmed = false)
    {
        var ids = deviceIds.ToList();
        return await ActivityLog.Shared.RunAsync("Retire devices", "Microsoft Graph", ActivityLog.Shared.SerialsFor(ids),
            async () => (await Task.WhenAll(ids.Select(id => RetireDeviceAsync(id, confirmed)))).ToList());
    }

    /// <summary>
    /// Get mobile apps from Intune
    /// </summary>
    public async Task<List<MobileApp>> GetMobileAppsAsync(string? filter = null, int limit = 100)
    {
        if (!await SetAuthorizationAsync())
        {
            return new List<MobileApp>();
        }

        var allApps = new List<MobileApp>();
        var url = "deviceAppManagement/mobileApps";

        var queryParams = new List<string> { $"$top={PageSizeFor(limit)}" };
        if (!string.IsNullOrEmpty(filter))
        {
            queryParams.Add($"$filter={Uri.EscapeDataString(filter)}");
        }
        url += "?" + string.Join("&", queryParams);

        try
        {
            while (!string.IsNullOrEmpty(url) && allApps.Count < limit)
            {
                var response = await _client.GetAsync(url);

                if (!response.IsSuccessStatusCode)
                {
                    var error = await response.Content.ReadAsStringAsync();
                    Log.Warning("Failed to get mobile apps: {Status} - {Error}", response.StatusCode, error);
                    break;
                }

                var result = await response.Content.ReadFromJsonAsync<MobileAppsResponse>(_jsonOptions);
                if (result?.Value != null)
                {
                    allApps.AddRange(result.Value);
                }

                url = result?.NextLink;
                if (url != null && url.StartsWith(_client.BaseAddress!.ToString()))
                {
                    url = url.Substring(_client.BaseAddress.ToString().Length);
                }
            }

            Log.Debug("Retrieved {Count} mobile apps from Intune", allApps.Count);
            return allApps.Take(limit).ToList();
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Failed to get mobile apps");
            return new List<MobileApp>();
        }
    }

    /// <summary>
    /// Search mobile apps by name
    /// </summary>
    public async Task<List<MobileApp>> SearchMobileAppsAsync(string query, int limit = 50)
    {
        var filter = $"contains(displayName, {ODataFilter.Literal(query)})";
        return await GetMobileAppsAsync(filter, limit);
    }

    /// <summary>
    /// Get detected apps on a device
    /// </summary>
    public async Task<List<DetectedApp>> GetDetectedAppsAsync(string deviceId)
    {
        if (!await SetAuthorizationAsync())
        {
            return new List<DetectedApp>();
        }

        try
        {
            var url = $"deviceManagement/managedDevices/{deviceId}/detectedApps";
            var response = await _client.GetAsync(url);

            if (!response.IsSuccessStatusCode)
            {
                Log.Warning("Failed to get detected apps for device {DeviceId}: {Status}", deviceId, response.StatusCode);
                return new List<DetectedApp>();
            }

            var result = await response.Content.ReadFromJsonAsync<DetectedAppsResponse>(_jsonOptions);
            return result?.Value ?? new List<DetectedApp>();
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Failed to get detected apps for device {DeviceId}", deviceId);
            return new List<DetectedApp>();
        }
    }

    #endregion

    #region Entra Users

    /// <summary>
    /// Get a user by UPN or ID
    /// </summary>
    public async Task<EntraUser?> GetUserAsync(string userPrincipalNameOrId, bool includeGroups = false)
    {
        // Check cache
        if (_userCache.TryGetValue(userPrincipalNameOrId.ToLowerInvariant(), out var cached) && DateTime.UtcNow < cached.expiry)
        {
            return cached.user;
        }

        if (!await SetAuthorizationAsync())
        {
            return null;
        }

        try
        {
            var url = $"users/{Uri.EscapeDataString(userPrincipalNameOrId)}?$select={UserSelect}";
            var response = await _client.GetAsync(url);

            if (!response.IsSuccessStatusCode)
            {
                Log.Warning("Failed to get user {User}: {Status} - {Error}", userPrincipalNameOrId, response.StatusCode, await ReadErrorBodyAsync(response));
                return null;
            }

            var user = await response.Content.ReadFromJsonAsync<EntraUser>(_jsonOptions);
            if (user != null)
            {
                // Cache the user
                _userCache[userPrincipalNameOrId.ToLowerInvariant()] = (user, DateTime.UtcNow.Add(_cacheDuration));

                if (includeGroups)
                {
                    user.MemberOf = await GetUserGroupsAsync(userPrincipalNameOrId);
                }
            }

            return user;
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Failed to get user {User}", userPrincipalNameOrId);
            return null;
        }
    }

    /// <summary>
    /// Search for users by display name, UPN, or mail using fuzzy filter
    /// </summary>
    public async Task<List<EntraUser>> SearchUsersAsync(string query, int limit = 25)
    {
        if (!await SetAuthorizationAsync())
        {
            return new List<EntraUser>();
        }

        try
        {
            var literal = ODataFilter.Literal(query);
            var filter = $"startswith(displayName,{literal}) or startswith(userPrincipalName,{literal}) or startswith(mail,{literal})";
            // Same $select as GetUserAsync — the list renders the enabled badge
            // too, and a narrower projection here put every result in the list
            // at odds with its own detail pane.
            var url = $"users?$filter={Uri.EscapeDataString(filter)}&$select={UserSelect}&$top={PageSizeFor(limit)}";

            var response = await _client.GetAsync(url);
            if (!response.IsSuccessStatusCode)
            {
                Log.Warning("Failed to search users with query '{Query}': {Status} - {Error}", query, response.StatusCode, await ReadErrorBodyAsync(response));
                return new List<EntraUser>();
            }

            var result = await response.Content.ReadFromJsonAsync<EntraUserListResponse>(_jsonOptions);
            return result?.Value ?? new List<EntraUser>();
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Failed to search users with query '{Query}'", query);
            return new List<EntraUser>();
        }
    }

    /// <summary>
    /// Get groups a user is a member of
    /// </summary>
    /// <summary>
    /// The user's manager, or null when they have none.
    ///
    /// Graph answers 404 rather than an empty body for a user with no manager,
    /// which is a normal state and not an error worth logging loudly.
    /// </summary>
    public async Task<EntraUser?> GetUserManagerAsync(string userPrincipalNameOrId)
    {
        if (!await SetAuthorizationAsync()) return null;

        try
        {
            var url = $"users/{Uri.EscapeDataString(userPrincipalNameOrId)}/manager?$select={UserSelect}";
            var response = await _client.GetAsync(url);

            if (!response.IsSuccessStatusCode)
            {
                if (response.StatusCode != System.Net.HttpStatusCode.NotFound)
                {
                    Log.Debug("[graph] Manager lookup for {User} returned {Status}",
                        userPrincipalNameOrId, response.StatusCode);
                }
                return null;
            }

            return await response.Content.ReadFromJsonAsync<EntraUser>(_jsonOptions);
        }
        catch (Exception ex)
        {
            Log.Debug(ex, "[graph] Failed to get the manager for {User}", userPrincipalNameOrId);
            return null;
        }
    }

    /// <summary>
    /// Intune devices whose primary user is this person.
    ///
    /// Filtered server-side on userPrincipalName rather than fetching the estate
    /// and matching locally — the managed device collection is the largest thing
    /// in the tenant and an inspector pane must not pull all of it.
    /// </summary>
    public async Task<List<IntuneDevice>> GetUserDevicesAsync(string userPrincipalName, int limit = 100)
    {
        if (string.IsNullOrWhiteSpace(userPrincipalName)) return new List<IntuneDevice>();

        return await GetManagedDevicesAsync($"userPrincipalName eq {ODataFilter.Literal(userPrincipalName)}", limit);
    }

    public async Task<List<EntraGroup>> GetUserGroupsAsync(string userPrincipalNameOrId)
    {
        if (!await SetAuthorizationAsync())
        {
            return new List<EntraGroup>();
        }

        var groups = new List<EntraGroup>();

        try
        {
            var url = $"users/{Uri.EscapeDataString(userPrincipalNameOrId)}/memberOf";

            while (!string.IsNullOrEmpty(url))
            {
                var response = await _client.GetAsync(url);

                if (!response.IsSuccessStatusCode)
                {
                    Log.Warning("Failed to get groups for user {User}: {Status} - {Error}", userPrincipalNameOrId, response.StatusCode, await ReadErrorBodyAsync(response));
                    break;
                }

                var result = await response.Content.ReadFromJsonAsync<UserMemberOfResponse>(_jsonOptions);
                if (result?.Value != null)
                {
                    foreach (var obj in result.Value.Where(o => o.IsGroup))
                    {
                        groups.Add(new EntraGroup
                        {
                            Id = obj.Id,
                            DisplayName = obj.DisplayName ?? string.Empty,
                            Description = obj.Description
                        });
                    }
                }

                url = result?.NextLink;
                if (url != null && url.StartsWith(_client.BaseAddress!.ToString()))
                {
                    url = url.Substring(_client.BaseAddress.ToString().Length);
                }
            }

            return groups;
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Failed to get groups for user {User}", userPrincipalNameOrId);
            return new List<EntraGroup>();
        }
    }

    /// <summary>
    /// Check if a user is a member of a specific group
    /// </summary>
    public async Task<bool> CheckGroupMembershipAsync(string userPrincipalNameOrId, string groupNameOrId)
    {
        if (!await SetAuthorizationAsync())
        {
            return false;
        }

        try
        {
            // First, try to get the group ID if a name was provided
            var groupId = groupNameOrId;
            if (!Guid.TryParse(groupNameOrId, out _))
            {
                var group = await GetGroupByNameAsync(groupNameOrId);
                if (group == null)
                {
                    Log.Warning("Group not found: {Group}", groupNameOrId);
                    return false;
                }
                groupId = group.Id;
            }

            // Get user ID
            var user = await GetUserAsync(userPrincipalNameOrId);
            if (user == null)
            {
                return false;
            }

            // Check membership using checkMemberGroups
            var url = $"users/{user.Id}/checkMemberGroups";
            var body = new { groupIds = new[] { groupId } };
            var content = new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json");

            var response = await _client.PostAsync(url, content);

            if (!response.IsSuccessStatusCode)
            {
                Log.Warning("Failed to check group membership: {Status}", response.StatusCode);
                return false;
            }

            var result = await response.Content.ReadFromJsonAsync<CheckMemberGroupsResponse>(_jsonOptions);
            return result?.Value.Contains(groupId) == true;
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Failed to check group membership for {User} in {Group}", userPrincipalNameOrId, groupNameOrId);
            return false;
        }
    }

    #endregion

    #region Entra Groups

    /// <summary>
    /// Get a group by name
    /// </summary>
    public async Task<EntraGroup?> GetGroupByNameAsync(string displayName)
    {
        // Check cache
        if (_groupCache.TryGetValue(displayName.ToLowerInvariant(), out var cached) && DateTime.UtcNow < cached.expiry)
        {
            return cached.group;
        }

        if (!await SetAuthorizationAsync())
        {
            return null;
        }

        try
        {
            var filter = $"displayName eq {ODataFilter.Literal(displayName)}";
            var url = $"groups?$filter={Uri.EscapeDataString(filter)}";

            var response = await _client.GetAsync(url);

            if (!response.IsSuccessStatusCode)
            {
                Log.Warning("Failed to get group {Group}: {Status} - {Error}", displayName, response.StatusCode, await ReadErrorBodyAsync(response));
                return null;
            }

            var result = await response.Content.ReadFromJsonAsync<EntraGroupListResponse>(_jsonOptions);
            var group = result?.Value.FirstOrDefault();

            if (group != null)
            {
                _groupCache[displayName.ToLowerInvariant()] = (group, DateTime.UtcNow.Add(_cacheDuration));
            }

            return group;
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Failed to get group {Group}", displayName);
            return null;
        }
    }

    /// <summary>
    /// Get a group by ID
    /// </summary>
    public async Task<EntraGroup?> GetGroupByIdAsync(string groupId)
    {
        if (!await SetAuthorizationAsync())
        {
            return null;
        }

        try
        {
            var url = $"groups/{groupId}";
            var response = await _client.GetAsync(url);

            if (!response.IsSuccessStatusCode)
            {
                Log.Warning("Failed to get group {GroupId}: {Status} - {Error}", groupId, response.StatusCode, await ReadErrorBodyAsync(response));
                return null;
            }

            return await response.Content.ReadFromJsonAsync<EntraGroup>(_jsonOptions);
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Failed to get group {GroupId}", groupId);
            return null;
        }
    }

    /// <summary>
    /// Get members of a group
    /// </summary>
    public async Task<List<EntraUser>> GetGroupMembersAsync(string groupNameOrId, int limit = 100)
    {
        if (!await SetAuthorizationAsync())
        {
            return new List<EntraUser>();
        }

        // Get group ID if name was provided
        var groupId = groupNameOrId;
        if (!Guid.TryParse(groupNameOrId, out _))
        {
            var group = await GetGroupByNameAsync(groupNameOrId);
            if (group == null)
            {
                return new List<EntraUser>();
            }
            groupId = group.Id;
        }

        var members = new List<EntraUser>();

        try
        {
            var url = $"groups/{groupId}/members?$top={PageSizeFor(limit)}";

            while (!string.IsNullOrEmpty(url) && members.Count < limit)
            {
                var response = await _client.GetAsync(url);

                if (!response.IsSuccessStatusCode)
                {
                    Log.Warning("Failed to get members for group {GroupId}: {Status}", groupId, response.StatusCode);
                    break;
                }

                var result = await response.Content.ReadFromJsonAsync<GroupMembersResponse>(_jsonOptions);
                if (result?.Value != null)
                {
                    members.AddRange(result.Value);
                }

                url = result?.NextLink;
                if (url != null && url.StartsWith(_client.BaseAddress!.ToString()))
                {
                    url = url.Substring(_client.BaseAddress.ToString().Length);
                }
            }

            return members.Take(limit).ToList();
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Failed to get members for group {GroupId}", groupId);
            return new List<EntraUser>();
        }
    }

    /// <summary>Resolve a group name or id to its object id (passes ids through).</summary>
    private async Task<string?> ResolveGroupIdAsync(string groupNameOrId)
    {
        if (Guid.TryParse(groupNameOrId, out _)) return groupNameOrId;
        return (await GetGroupByNameAsync(groupNameOrId))?.Id;
    }

    /// <summary>Resolve a user UPN or id to its object id (passes ids through).</summary>
    private async Task<string?> ResolveUserIdAsync(string userPrincipalNameOrId)
    {
        if (Guid.TryParse(userPrincipalNameOrId, out _)) return userPrincipalNameOrId;
        return (await GetUserAsync(userPrincipalNameOrId))?.Id;
    }

    /// <summary>Add a directory object (user or device) to a group.</summary>
    public async Task<bool> AddGroupMemberAsync(string groupNameOrId, string objectId)
    {
        if (!await SetAuthorizationAsync()) return false;
        var groupId = await ResolveGroupIdAsync(groupNameOrId);
        if (string.IsNullOrEmpty(groupId)) { Log.Warning("Group not found: {Group}", groupNameOrId); return false; }
        try
        {
            // Serialize so the object id is JSON-escaped (the literal "@odata.id" key is required by Graph).
            var json = JsonSerializer.Serialize(new Dictionary<string, string>
            {
                ["@odata.id"] = $"{_client.BaseAddress}directoryObjects/{objectId}"
            });
            using var content = new StringContent(json, Encoding.UTF8, "application/json");
            var response = await _client.PostAsync($"groups/{groupId}/members/$ref", content);
            if (!response.IsSuccessStatusCode)
            {
                var error = await response.Content.ReadAsStringAsync();
                Log.Warning("Add member failed: {Status} - {Error}", response.StatusCode, error);
                return false;
            }
            return true;
        }
        catch (Exception ex) { Log.Error(ex, "Failed to add member to group {Group}", groupNameOrId); return false; }
    }

    /// <summary>Remove a directory object from a group.</summary>
    public async Task<bool> RemoveGroupMemberAsync(string groupNameOrId, string objectId)
    {
        if (!await SetAuthorizationAsync()) return false;
        var groupId = await ResolveGroupIdAsync(groupNameOrId);
        if (string.IsNullOrEmpty(groupId)) { Log.Warning("Group not found: {Group}", groupNameOrId); return false; }
        try
        {
            var response = await _client.DeleteAsync($"groups/{groupId}/members/{objectId}/$ref");
            if (!response.IsSuccessStatusCode)
            {
                var error = await response.Content.ReadAsStringAsync();
                Log.Warning("Remove member failed: {Status} - {Error}", response.StatusCode, error);
                return false;
            }
            return true;
        }
        catch (Exception ex) { Log.Error(ex, "Failed to remove member from group {Group}", groupNameOrId); return false; }
    }

    /// <summary>
    /// Append one line to an Intune managed device's notes, keeping what is
    /// already there. The notes are visible on the device in the Intune admin
    /// center, which makes them the place an operator action records its
    /// reason and ticket. Notes are a beta-only property.
    /// </summary>
    public async Task<bool> AppendManagedDeviceNoteAsync(string managedDeviceId, string line)
    {
        if (!await SetAuthorizationAsync()) return false;
        var url = $"https://graph.microsoft.com/beta/deviceManagement/managedDevices/{Uri.EscapeDataString(managedDeviceId)}";
        try
        {
            var get = await _client.GetAsync($"{url}?$select=id,notes");
            if (!get.IsSuccessStatusCode)
            {
                Log.Warning("Read notes failed for {Device}: {Status} - {Error}", managedDeviceId, get.StatusCode, await ReadErrorBodyAsync(get));
                return false;
            }
            using var doc = JsonDocument.Parse(await get.Content.ReadAsStringAsync());
            var existing = doc.RootElement.TryGetProperty("notes", out var n) && n.ValueKind == JsonValueKind.String
                ? n.GetString() ?? string.Empty
                : string.Empty;
            var notes = string.IsNullOrWhiteSpace(existing) ? line : $"{existing.TrimEnd()}\n{line}";

            var json = JsonSerializer.Serialize(new Dictionary<string, string> { ["notes"] = notes });
            using var content = new StringContent(json, Encoding.UTF8, "application/json");
            var patch = await _client.PatchAsync(url, content);
            if (!patch.IsSuccessStatusCode)
            {
                Log.Warning("Write notes failed for {Device}: {Status} - {Error}", managedDeviceId, patch.StatusCode, await ReadErrorBodyAsync(patch));
                return false;
            }
            return true;
        }
        catch (Exception ex) { Log.Error(ex, "Failed to append notes for {Device}", managedDeviceId); return false; }
    }

    /// <summary>Enable or disable a user account (PATCH accountEnabled).</summary>
    public async Task<bool> SetUserAccountEnabledAsync(string userPrincipalNameOrId, bool enabled)
    {
        if (!await SetAuthorizationAsync()) return false;
        var userId = await ResolveUserIdAsync(userPrincipalNameOrId);
        if (string.IsNullOrEmpty(userId)) { Log.Warning("User not found: {User}", userPrincipalNameOrId); return false; }
        try
        {
            var json = $"{{\"accountEnabled\":{(enabled ? "true" : "false")}}}";
            using var content = new StringContent(json, Encoding.UTF8, "application/json");
            var response = await _client.PatchAsync($"users/{userId}", content);
            if (!response.IsSuccessStatusCode)
            {
                var error = await response.Content.ReadAsStringAsync();
                Log.Warning("Set accountEnabled failed: {Status} - {Error}", response.StatusCode, error);
                return false;
            }
            return true;
        }
        catch (Exception ex) { Log.Error(ex, "Failed to set accountEnabled for {User}", userPrincipalNameOrId); return false; }
    }

    /// <summary>
    /// Search groups by name pattern
    /// </summary>
    public async Task<List<EntraGroup>> SearchGroupsAsync(string query, int limit = 50)
    {
        if (!await SetAuthorizationAsync())
        {
            return new List<EntraGroup>();
        }

        var groups = new List<EntraGroup>();

        try
        {
            var filter = $"startswith(displayName, {ODataFilter.Literal(query)})";
            var url = $"groups?$filter={Uri.EscapeDataString(filter)}&$top={PageSizeFor(limit)}";

            // Follow @odata.nextLink until the caller's limit is met. A single
            // page silently truncated the result at the page ceiling, so a
            // tenant with more than 999 Devices-* groups lost the tail — and the
            // client-side filter could not match what was never fetched.
            while (!string.IsNullOrEmpty(url) && groups.Count < limit)
            {
                var response = await _client.GetAsync(url);

                if (!response.IsSuccessStatusCode)
                {
                    Log.Warning("Failed to search groups: {Status} - {Error}",
                        response.StatusCode, await ReadErrorBodyAsync(response));
                    break;
                }

                var result = await response.Content.ReadFromJsonAsync<EntraGroupListResponse>(_jsonOptions);
                if (result?.Value == null || result.Value.Count == 0) break;

                groups.AddRange(result.Value);
                url = result.NextLink;
            }

            // nextLink pages are whole, so the last one can overshoot the limit.
            return groups.Count > limit ? groups.Take(limit).ToList() : groups;
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Failed to search groups");
            return groups;
        }
    }

    /// <summary>
    /// Get Intune managed devices that belong to an Entra group.
    /// Resolves group members (devices) and cross-references with managed devices.
    /// </summary>
    public async Task<List<IntuneDevice>> GetGroupDevicesAsync(string groupNameOrId, int limit = 500)
    {
        if (!await SetAuthorizationAsync())
        {
            return new List<IntuneDevice>();
        }

        // Resolve group ID
        var groupId = groupNameOrId;
        if (!Guid.TryParse(groupNameOrId, out _))
        {
            var group = await GetGroupByNameAsync(groupNameOrId);
            if (group == null)
            {
                Log.Warning("Group not found: {Group}", groupNameOrId);
                return new List<IntuneDevice>();
            }
            groupId = group.Id;
        }

        var devices = new List<IntuneDevice>();

        try
        {
            // Get device members from the group (filters for device objects)
            var url = $"groups/{groupId}/members?$top={PageSizeFor(limit)}";

            while (!string.IsNullOrEmpty(url) && devices.Count < limit)
            {
                var response = await _client.GetAsync(url);

                if (!response.IsSuccessStatusCode)
                {
                    var error = await response.Content.ReadAsStringAsync();
                    Log.Warning("Failed to get group device members: {Status} - {Error}", response.StatusCode, error);
                    break;
                }

                using var doc = await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync());
                var root = doc.RootElement;

                if (root.TryGetProperty("value", out var values))
                {
                    foreach (var member in values.EnumerateArray())
                    {
                        // Check if this is a device object
                        var odataType = member.TryGetProperty("@odata.type", out var typeProp)
                            ? typeProp.GetString() : null;

                        if (odataType == "#microsoft.graph.device")
                        {
                            var deviceId = member.TryGetProperty("deviceId", out var devIdProp)
                                ? devIdProp.GetString() : null;

                            if (ODataFilter.IsGuid(deviceId))
                            {
                                // Cross-reference with managed devices by azureADDeviceId
                                var filter = $"azureADDeviceId eq {ODataFilter.Guid(deviceId!)}";
                                var managed = await GetManagedDevicesAsync(filter, 1);
                                if (managed.Count > 0)
                                {
                                    devices.Add(managed[0]);
                                }
                            }
                        }
                    }
                }

                // Handle pagination
                url = root.TryGetProperty("@odata.nextLink", out var nextLink) 
                    ? nextLink.GetString() : null;
                if (url != null && url.StartsWith(_client.BaseAddress!.ToString()))
                {
                    url = url.Substring(_client.BaseAddress.ToString().Length);
                }
            }

            Log.Information("Resolved {Count} managed devices from group {Group}", devices.Count, groupNameOrId);
            return devices.Take(limit).ToList();
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Failed to get devices for group {Group}", groupNameOrId);
            return new List<IntuneDevice>();
        }
    }

    #endregion

    #region Intune Proactive Remediations

    /// <summary>
    /// The body that assigns a remediation to a group with a run-once schedule.
    /// Graph needs the literal "@odata.type" keys, which an anonymous type cannot spell.
    /// </summary>
    public static object RemediationAssignmentPayload(string groupId, DateTime utcNow) => new
    {
        deviceHealthScriptAssignments = new[]
        {
            new Dictionary<string, object>
            {
                ["target"] = new Dictionary<string, object>
                {
                    ["@odata.type"] = "#microsoft.graph.groupAssignmentTarget",
                    ["groupId"] = groupId,
                },
                ["runRemediationScript"] = true,
                ["runSchedule"] = new Dictionary<string, object>
                {
                    ["@odata.type"] = "#microsoft.graph.deviceHealthScriptRunOnceSchedule",
                    ["date"] = utcNow.ToString("yyyy-MM-dd"),
                    ["time"] = utcNow.ToString("HH:mm:ss"),
                    ["useUtc"] = true,
                },
            },
        },
    };

    /// <summary>
    /// Deploy a proactive remediation script to targeted devices via Intune.
    /// Creates a deviceHealthScript and assigns it to a group.
    /// </summary>
    public async Task<DeviceActionResult> DeployRemediationAsync(
        string displayName,
        string detectionScript,
        string remediationScript,
        string groupId,
        string? description = null,
        bool confirmed = false)
    {
        // Most destructive path: runs PowerShell as SYSTEM across every device in the
        // target group. Requires explicit confirmation, like wipe/retire.
        var guard = RequireConfirmation(confirmed, "deployRemediation", groupId);
        if (guard != null) return guard;

        if (!await SetAuthorizationAsync())
        {
            return new DeviceActionResult { Success = false, Action = "deployRemediation", Message = "Not authenticated" };
        }

        try
        {
            // Base64-encode the scripts (Graph API requirement)
            var detectionBase64 = Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes(detectionScript));
            var remediationBase64 = Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes(remediationScript));

            // Create the deviceHealthScript
            var scriptPayload = new
            {
                displayName,
                description = description ?? $"Deployed by FleetMate at {DateTime.UtcNow:u}",
                publisher = "FleetMate",
                runAsAccount = "system",
                enforceSignatureCheck = false,
                runAs32Bit = false,
                detectionScriptContent = detectionBase64,
                remediationScriptContent = remediationBase64
            };

            var content = new StringContent(
                JsonSerializer.Serialize(scriptPayload),
                Encoding.UTF8,
                "application/json");

            var createResponse = await _client.PostAsync("deviceManagement/deviceHealthScripts", content);

            if (!createResponse.IsSuccessStatusCode)
            {
                var error = await createResponse.Content.ReadAsStringAsync();
                Log.Error("Failed to create remediation script: {Status} - {Error}", createResponse.StatusCode, error);
                return new DeviceActionResult
                {
                    Success = false, Action = "deployRemediation",
                    Message = $"Failed to create script: {createResponse.StatusCode}"
                };
            }

            using var createDoc = await JsonDocument.ParseAsync(await createResponse.Content.ReadAsStreamAsync());
            var scriptId = createDoc.RootElement.GetProperty("id").GetString();

            if (string.IsNullOrEmpty(scriptId))
            {
                return new DeviceActionResult { Success = false, Action = "deployRemediation", Message = "Script created but no ID returned" };
            }

            // Assign the script to the target group
            var assignPayload = RemediationAssignmentPayload(groupId, DateTime.UtcNow);

            var assignContent = new StringContent(
                JsonSerializer.Serialize(assignPayload),
                Encoding.UTF8,
                "application/json");

            var assignUrl = $"deviceManagement/deviceHealthScripts/{scriptId}/assign";
            var assignResponse = await _client.PostAsync(assignUrl, assignContent);

            if (!assignResponse.IsSuccessStatusCode)
            {
                var error = await assignResponse.Content.ReadAsStringAsync();
                Log.Warning("Remediation created but assignment failed: {Error}", error);
                return new DeviceActionResult
                {
                    Success = false, Action = "deployRemediation", DeviceId = scriptId,
                    Message = $"Script created (ID: {scriptId}) but group assignment failed"
                };
            }

            Log.Information("Deployed remediation '{Name}' (ID: {Id}) to group {Group}", displayName, scriptId, groupId);
            return new DeviceActionResult
            {
                Success = true, Action = "deployRemediation", DeviceId = scriptId,
                Message = $"Remediation deployed (ID: {scriptId})"
            };
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Failed to deploy remediation '{Name}'", displayName);
            return new DeviceActionResult { Success = false, Action = "deployRemediation", Message = ex.Message };
        }
    }

    /// <summary>
    /// Deploy the Cimian push trigger remediation to a group.
    /// Creates a proactive remediation that writes .cimian.headless on target devices.
    /// </summary>
    public async Task<DeviceActionResult> DeployCimianPushRemediationAsync(string groupNameOrId, bool confirmed = false)
    {
        // Resolve group ID
        var groupId = groupNameOrId;
        if (!Guid.TryParse(groupNameOrId, out _))
        {
            var group = await GetGroupByNameAsync(groupNameOrId);
            if (group == null)
            {
                return new DeviceActionResult
                {
                    Success = false, Action = "cimianPush",
                    Message = $"Group not found: {groupNameOrId}"
                };
            }
            groupId = group.Id;
        }

        var timestamp = DateTime.UtcNow.ToString("yyyy-MM-dd HH:mm:ss");
        var displayName = $"Cimian Push Trigger - {timestamp}";

        var detectionScript = @"# Cimian Push - Detection Script
# Exit 0 = remediation needed (trigger file does not exist)
# Exit 1 = no action needed (trigger file already exists or MSU is running)

$triggerFile = 'C:\ProgramData\ManagedInstalls\.cimian.headless'
$msuProcess = Get-Process -Name 'managedsoftwareupdate' -ErrorAction SilentlyContinue

if ($msuProcess) {
    Write-Output 'managedsoftwareupdate is already running'
    exit 1
}

if (Test-Path $triggerFile) {
    $age = (Get-Date) - (Get-Item $triggerFile).LastWriteTime
    if ($age.TotalMinutes -lt 5) {
        Write-Output 'Trigger file exists and is recent'
        exit 1
    }
}

Write-Output 'Cimian push trigger needed'
exit 0
";

        var remediationScript = @"# Cimian Push - Remediation Script
# Creates .cimian.headless trigger file for CimianWatcher to pick up

$managedInstallsDir = 'C:\ProgramData\ManagedInstalls'
$triggerFile = Join-Path $managedInstallsDir '.cimian.headless'

# Ensure directory exists
if (-not (Test-Path $managedInstallsDir)) {
    New-Item -ItemType Directory -Path $managedInstallsDir -Force | Out-Null
}

# Write trigger file
$content = @""
Bootstrap triggered at: $(Get-Date -Format 'yyyy-MM-dd HH:mm:ss')
Mode: Headless
Triggered by: FleetMate Intune Push
""@

Set-Content -Path $triggerFile -Value $content -Force
Write-Output ""Cimian push trigger created at $triggerFile""

# Verify CimianWatcher service is running
$svc = Get-Service -Name 'CimianWatcher' -ErrorAction SilentlyContinue
if ($svc -and $svc.Status -ne 'Running') {
    Start-Service -Name 'CimianWatcher' -ErrorAction SilentlyContinue
    Write-Output 'CimianWatcher service was stopped, started it'
}
";

        return await DeployRemediationAsync(
            displayName,
            detectionScript,
            remediationScript,
            groupId,
            "FleetMate-initiated Cimian push trigger. Creates .cimian.headless to force an immediate managed software update run.",
            confirmed);
    }

    #endregion

    #region AutoPilot identity and directory records

    /// <summary>
    /// Look up a machine's AutoPilot device identity by serial.
    ///
    /// Uses contains() rather than eq: AutoPilot serials are recorded exactly as
    /// the OEM wrote them into firmware, and Lenovo units in particular arrive
    /// with trailing whitespace that makes an equality filter silently miss.
    /// </summary>
    public async Task<AutopilotDevice?> GetAutopilotDeviceBySerialAsync(string serialNumber)
    {
        var matches = await GetAutopilotDevicesBySerialAsync(serialNumber);
        return matches.Count == 1 ? matches[0] : null;
    }

    /// <summary>
    /// Every Autopilot identity whose serial, trimmed, equals this one.
    ///
    /// This is the one lookup that can't use eq: Graph rejects
    /// <c>serialNumber eq '…'</c> on windowsAutopilotDeviceIdentities. So the
    /// validated, escaped serial goes into contains() to gather candidates,
    /// and only exact case-insensitive matches are returned; a partial match
    /// never is, so a short serial can't stand in for a longer one. Callers
    /// acting destructively refuse on zero or several matches.
    /// </summary>
    public async Task<List<AutopilotDevice>> GetAutopilotDevicesBySerialAsync(string serialNumber)
    {
        if (!ODataFilter.IsSerial(serialNumber)) return new List<AutopilotDevice>();
        var candidates = await GetAutopilotDevicesAsync($"contains(serialNumber,{ODataFilter.Serial(serialNumber)})", 25);
        return candidates
            .Where(d => string.Equals(d.SerialNumber?.Trim(), serialNumber.Trim(), StringComparison.OrdinalIgnoreCase))
            .ToList();
    }

    /// <summary>List AutoPilot device identities, following paging to <paramref name="limit"/>.</summary>
    public async Task<List<AutopilotDevice>> GetAutopilotDevicesAsync(string? filter = null, int limit = 100)
    {
        if (!await SetAuthorizationAsync())
        {
            Log.Warning("Failed to authenticate to Microsoft Graph");
            return new List<AutopilotDevice>();
        }

        var all = new List<AutopilotDevice>();
        var url = "deviceManagement/windowsAutopilotDeviceIdentities";

        var queryParams = new List<string> { $"$top={PageSizeFor(limit)}" };
        if (!string.IsNullOrEmpty(filter))
            queryParams.Add($"$filter={Uri.EscapeDataString(filter)}");
        url += "?" + string.Join("&", queryParams);

        try
        {
            while (!string.IsNullOrEmpty(url) && all.Count < limit)
            {
                var response = await _client.GetAsync(url);
                if (!response.IsSuccessStatusCode)
                {
                    Log.Warning("Failed to get AutoPilot identities: {Status} - {Error}",
                        response.StatusCode, await ReadErrorBodyAsync(response));
                    break;
                }

                var result = await response.Content.ReadFromJsonAsync<AutopilotDeviceListResponse>(_jsonOptions);
                if (result?.Value != null) all.AddRange(result.Value);

                url = result?.NextLink;
                if (url != null && url.StartsWith(_client.BaseAddress!.ToString()))
                    url = url.Substring(_client.BaseAddress.ToString().Length);
            }

            return all.Take(limit).ToList();
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Failed to get AutoPilot identities");
            return new List<AutopilotDevice>();
        }
    }

    /// <summary>
    /// Delete an Intune managedDevice record.
    ///
    /// This is not a wipe and sends nothing to the machine — it removes the
    /// server-side enrollment record so the device can enroll clean. Deleting
    /// the record of a machine that is still running leaves that machine
    /// unmanaged until it re-enrolls.
    /// </summary>
    public async Task<DeviceActionResult> DeleteManagedDeviceAsync(string deviceId, bool confirmed = false)
    {
        var guard = RequireConfirmation(confirmed, "deleteManagedDevice", deviceId);
        if (guard != null) return guard;

        if (!await SetAuthorizationAsync())
            return new DeviceActionResult { Success = false, DeviceId = deviceId, Action = "deleteManagedDevice", Message = "Not authenticated" };

        try
        {
            var response = await _client.DeleteAsync($"deviceManagement/managedDevices/{deviceId}");

            if (response.IsSuccessStatusCode || response.StatusCode == System.Net.HttpStatusCode.NoContent)
            {
                Log.Information("Deleted Intune managedDevice {DeviceId}", deviceId);
                return new DeviceActionResult { Success = true, DeviceId = deviceId, Action = "deleteManagedDevice" };
            }

            var error = await ReadErrorBodyAsync(response);
            Log.Warning("Failed to delete managedDevice {DeviceId}: {Status} - {Error}", deviceId, response.StatusCode, error);
            return new DeviceActionResult { Success = false, DeviceId = deviceId, Action = "deleteManagedDevice", Message = error };
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Failed to delete managedDevice {DeviceId}", deviceId);
            return new DeviceActionResult { Success = false, DeviceId = deviceId, Action = "deleteManagedDevice", Message = ex.Message };
        }
    }

    /// <summary>List Entra device objects matching an OData filter.</summary>
    public async Task<List<EntraDevice>> GetEntraDevicesAsync(string? filter = null, int limit = 100)
    {
        if (!await SetAuthorizationAsync())
            return new List<EntraDevice>();

        var all = new List<EntraDevice>();
        var url = "devices";

        var queryParams = new List<string> { $"$top={PageSizeFor(limit)}" };
        if (!string.IsNullOrEmpty(filter))
            queryParams.Add($"$filter={Uri.EscapeDataString(filter)}");
        url += "?" + string.Join("&", queryParams);

        try
        {
            while (!string.IsNullOrEmpty(url) && all.Count < limit)
            {
                var response = await _client.GetAsync(url);
                if (!response.IsSuccessStatusCode)
                {
                    Log.Warning("Failed to get Entra devices: {Status} - {Error}",
                        response.StatusCode, await ReadErrorBodyAsync(response));
                    break;
                }

                var result = await response.Content.ReadFromJsonAsync<EntraDeviceListResponse>(_jsonOptions);
                if (result?.Value != null) all.AddRange(result.Value);

                url = result?.NextLink;
                if (url != null && url.StartsWith(_client.BaseAddress!.ToString()))
                    url = url.Substring(_client.BaseAddress.ToString().Length);
            }

            return all.Take(limit).ToList();
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Failed to get Entra devices");
            return new List<EntraDevice>();
        }
    }

    /// <summary>Find the Entra device object for a device id (not the object id).</summary>
    public async Task<EntraDevice?> GetEntraDeviceByDeviceIdAsync(string deviceId)
    {
        if (!ODataFilter.IsGuid(deviceId)) return null;
        var devices = await GetEntraDevicesAsync($"deviceId eq {ODataFilter.Guid(deviceId)}", 1);
        return devices.FirstOrDefault();
    }

    /// <summary>Find Entra device objects by display name. Duplicates are the point — all matches are returned.</summary>
    public async Task<List<EntraDevice>> GetEntraDevicesByNameAsync(string displayName)
        => await GetEntraDevicesAsync($"displayName eq {ODataFilter.Literal(displayName)}", 50);

    /// <summary>
    /// Delete an Entra device object by its directory object id.
    ///
    /// Takes the object id, not the deviceId — passing the latter yields a
    /// confusing 404, so callers should resolve through
    /// <see cref="GetEntraDeviceByDeviceIdAsync"/> first.
    /// </summary>
    public async Task<DeviceActionResult> DeleteEntraDeviceAsync(string objectId, bool confirmed = false)
    {
        var guard = RequireConfirmation(confirmed, "deleteEntraDevice", objectId);
        if (guard != null) return guard;

        if (!await SetAuthorizationAsync())
            return new DeviceActionResult { Success = false, DeviceId = objectId, Action = "deleteEntraDevice", Message = "Not authenticated" };

        try
        {
            var response = await _client.DeleteAsync($"devices/{objectId}");

            if (response.IsSuccessStatusCode || response.StatusCode == System.Net.HttpStatusCode.NoContent)
            {
                Log.Information("Deleted Entra device object {ObjectId}", objectId);
                return new DeviceActionResult { Success = true, DeviceId = objectId, Action = "deleteEntraDevice" };
            }

            var error = await ReadErrorBodyAsync(response);
            Log.Warning("Failed to delete Entra device {ObjectId}: {Status} - {Error}", objectId, response.StatusCode, error);
            return new DeviceActionResult { Success = false, DeviceId = objectId, Action = "deleteEntraDevice", Message = error };
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Failed to delete Entra device {ObjectId}", objectId);
            return new DeviceActionResult { Success = false, DeviceId = objectId, Action = "deleteEntraDevice", Message = ex.Message };
        }
    }

    /// <summary>
    /// What the three directory records say about one machine, gathered in one
    /// place so a re-provisioning failure can be read at a glance.
    /// </summary>
    public class DeviceRecordState
    {
        public string Serial { get; set; } = string.Empty;
        public AutopilotDevice? Autopilot { get; set; }
        public IntuneDevice? Intune { get; set; }
        public List<EntraDevice> EntraDevices { get; set; } = new();

        /// <summary>Every Intune record with exactly this serial; Intune is set only when there is one.</summary>
        public List<IntuneDevice> IntuneCandidates { get; set; } = new();

        /// <summary>Every Autopilot identity with exactly this serial; Autopilot is set only when there is one.</summary>
        public List<AutopilotDevice> AutopilotCandidates { get; set; } = new();

        /// <summary>The value given was not a serial number, so nothing was looked up.</summary>
        public bool InvalidSerial { get; set; }

        /// <summary>
        /// Why a destructive action must not run on this serial, or null when it
        /// resolves to at most one record of each kind. Picking one of several
        /// records that share a serial is a guess, and a wrong guess wipes or
        /// deletes the wrong record.
        /// </summary>
        public string? TargetRefusal =>
            InvalidSerial ? $"\"{Serial}\" is not a serial number (letters, digits and hyphens only); device names are not accepted."
            : IntuneCandidates.Count > 1 ? $"{IntuneCandidates.Count} Intune records share serial {Serial}: " +
                string.Join("; ", IntuneCandidates.Select(d => $"{d.Id} {d.DeviceName} last sync {d.LastSyncDateTime:yyyy-MM-dd HH:mm}")) +
                ". Act on one managedDevice id instead."
            : AutopilotCandidates.Count > 1 ? $"{AutopilotCandidates.Count} Autopilot identities share serial {Serial}: " +
                string.Join("; ", AutopilotCandidates.Select(a => a.Id)) + ". Resolve the duplicate first."
            : null;

        /// <summary>
        /// True when Entra still holds a device object but Intune has no record —
        /// the state that fails the next OOBE at "Registering your device for
        /// mobile management" after "Securing your hardware" finally passes.
        /// </summary>
        public bool IsOrphaned => Intune == null && EntraDevices.Count > 0;

        /// <summary>
        /// True when the AutoPilot identity points at a managedDevice that no
        /// longer exists. Graph reports an identity that was never bound with an
        /// all-zero managedDeviceId rather than an empty one, and that is not a
        /// pointer to anything.
        /// </summary>
        public bool HasDanglingManagedDeviceId =>
            Autopilot != null && Intune == null
            && FleetMate.Core.Services.Devices.AutopilotDeleteGuard.BoundManagedDeviceId(Autopilot.ManagedDeviceId) != null;

        /// <summary>
        /// True when at least one of the lookups behind this state never reached
        /// Graph, so the absences below are unknowns rather than facts. Nothing
        /// may report "no records" — and certainly not delete anything — while
        /// this is set.
        /// </summary>
        public bool LookupFailed { get; set; }

        /// <summary>Why the lookup failed, for the operator-facing message.</summary>
        public string? LookupError { get; set; }
    }

    /// <summary>
    /// Gather the AutoPilot identity, the Intune record and every Entra device
    /// object for one serial.
    ///
    /// Entra objects are found two ways — by the deviceId the AutoPilot identity
    /// points at, and by the Intune record's display name — because an orphan is
    /// precisely the case where one of those links is already broken.
    /// </summary>
    public async Task<DeviceRecordState> GetDeviceRecordStateAsync(string serialNumber)
    {
        var state = new DeviceRecordState { Serial = serialNumber };

        // Every lookup below reports "not found" and "could not ask" the same
        // way, so bracket them and let the state say which one it was.
        var before = Elevation.Snapshot();

        if (!ODataFilter.IsSerial(serialNumber))
        {
            state.InvalidSerial = true;
            return state;
        }

        state.AutopilotCandidates = await GetAutopilotDevicesBySerialAsync(serialNumber);
        state.Autopilot = state.AutopilotCandidates.Count == 1 ? state.AutopilotCandidates[0] : null;
        state.IntuneCandidates = await GetDevicesBySerialAsync(serialNumber);
        state.Intune = state.IntuneCandidates.Count == 1 ? state.IntuneCandidates[0] : null;

        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        void Add(EntraDevice? device)
        {
            if (device != null && seen.Add(device.Id)) state.EntraDevices.Add(device);
        }

        if (!string.IsNullOrEmpty(state.Autopilot?.AzureActiveDirectoryDeviceId))
            Add(await GetEntraDeviceByDeviceIdAsync(state.Autopilot!.AzureActiveDirectoryDeviceId!));

        if (!string.IsNullOrEmpty(state.Intune?.AzureAdDeviceId))
            Add(await GetEntraDeviceByDeviceIdAsync(state.Intune!.AzureAdDeviceId!));

        var name = state.Intune?.DeviceName;
        if (!string.IsNullOrWhiteSpace(name))
            foreach (var d in await GetEntraDevicesByNameAsync(name!)) Add(d);

        // A machine that already lost its Intune record has no name to search by,
        // yet that is exactly when a stale twin blocks the next OOBE. The objects
        // found through the AutoPilot identity still carry the names the machine
        // has gone by, so search those as well.
        var knownNames = state.EntraDevices
            .Select(d => d.DisplayName)
            .Where(n => !string.IsNullOrWhiteSpace(n) && !string.Equals(n, name, StringComparison.OrdinalIgnoreCase))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
        foreach (var known in knownNames)
            foreach (var d in await GetEntraDevicesByNameAsync(known!)) Add(d);

        if (Elevation.FailedSince(before))
        {
            state.LookupFailed = true;
            state.LookupError = Elevation.LastError;
        }

        return state;
    }

    /// <summary>Outcome of a directory-record cleanup for one machine.</summary>
    public class RecordCleanupResult
    {
        public string Serial { get; set; } = string.Empty;
        public bool Success { get; set; }
        public List<string> Deleted { get; set; } = new();
        public List<string> Skipped { get; set; } = new();
        public List<string> Errors { get; set; } = new();

        /// <summary>The AutoPilot identity, always retained — reported so the caller can prove it survived.</summary>
        public string? RetainedAutopilotId { get; set; }

        /// <summary>Entra objects kept because the AutoPilot identity is registered to them.</summary>
        public List<string> RetainedEntraDeviceIds { get; set; } = new();

        /// <summary>
        /// True when the records could not be read, so nothing was attempted. A
        /// null RetainedAutopilotId means "no AutoPilot identity" only when this
        /// is false — otherwise it just means we never got to look.
        /// </summary>
        public bool LookupFailed { get; set; }

        /// <summary>
        /// Deleted objects that were synced from on-prem Active Directory. Entra
        /// Connect re-creates each of these on its next cycle for as long as the
        /// computer object still exists in a synced OU, so the operator has to
        /// retire that object too or the twin comes straight back.
        /// </summary>
        public List<string> ResyncRisk { get; set; } = new();
    }

    /// <summary>
    /// Entra device objects for a machine that are bound to neither its AutoPilot
    /// identity nor its live Intune record: hybrid (ServerAd) and registered
    /// (Workplace) leftovers from before the machine left the domain, and
    /// duplicate AzureAd objects from earlier joins.
    ///
    /// These are never the enrollment the device returns to, so removing them is
    /// safe in every reset mode, including AutoPilot Reset, which keeps the bound
    /// records. Left in place they fail OOBE and wedge the Enrollment Status Page.
    /// </summary>
    public static List<EntraDevice> StaleEntraTwins(DeviceRecordState state)
    {
        var bound = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (!string.IsNullOrEmpty(state.Autopilot?.AzureActiveDirectoryDeviceId))
            bound.Add(state.Autopilot!.AzureActiveDirectoryDeviceId!);
        if (!string.IsNullOrEmpty(state.Intune?.AzureAdDeviceId))
            bound.Add(state.Intune!.AzureAdDeviceId!);

        // With nothing bound there is no way to tell the live object from a stale
        // one, so nothing counts as a twin; the full cleanup handles that case.
        if (bound.Count == 0) return new List<EntraDevice>();

        return state.EntraDevices
            .Where(d => string.IsNullOrEmpty(d.DeviceId) || !bound.Contains(d.DeviceId!))
            .ToList();
    }

    /// <summary>
    /// The deviceId of the Entra object the AutoPilot identity is registered to,
    /// or null when there is no identity or it points at nothing (empty or the
    /// all-zero GUID).
    /// </summary>
    public static string? AutopilotBoundEntraDeviceId(DeviceRecordState state) =>
        FleetMate.Core.Services.Devices.AutopilotDeleteGuard.BoundManagedDeviceId(state.Autopilot?.AzureActiveDirectoryDeviceId);

    /// <summary>
    /// Split a machine's Entra objects into the ones a record cleanup deletes and
    /// the one it keeps: the object the AutoPilot identity is registered to.
    ///
    /// AutoPilot registration pre-creates that object, and OOBE looks it up by
    /// the identity's azureActiveDirectoryDeviceId. Enrollment does not create a
    /// replacement, so once it is deleted the next OOBE fails at "Registering
    /// your device for mobile management" with 0x801c03f3, and the only recovery
    /// is to delete the AutoPilot identity and re-register the hardware hash.
    /// <paramref name="includeAutopilotBound"/> deletes it anyway, for an operator
    /// who is doing exactly that.
    /// </summary>
    public static (List<EntraDevice> Delete, List<EntraDevice> Keep) EntraCleanupPlan(
        DeviceRecordState state, bool includeAutopilotBound = false)
    {
        var bound = includeAutopilotBound ? null : AutopilotBoundEntraDeviceId(state);
        var delete = new List<EntraDevice>();
        var keep = new List<EntraDevice>();
        foreach (var device in state.EntraDevices)
        {
            if (bound != null && string.Equals(device.DeviceId?.Trim(), bound, StringComparison.OrdinalIgnoreCase))
                keep.Add(device);
            else
                delete.Add(device);
        }
        return (delete, keep);
    }

    /// <summary>
    /// Delete only the stale Entra twins, keeping the AutoPilot identity, the
    /// Intune record and the Entra object bound to them. Uses the state read
    /// before any reset was sent, because a reset renames the bound object and
    /// the old name is what finds the twins.
    /// </summary>
    public async Task<RecordCleanupResult> CleanStaleEntraTwinsAsync(DeviceRecordState state, bool confirmed = false)
    {
        var result = new RecordCleanupResult { Serial = state.Serial, RetainedAutopilotId = state.Autopilot?.Id };

        if (!confirmed)
        {
            result.Errors.Add("Confirmation required: this destructive action must be invoked with confirmed: true.");
            return result;
        }
        if (state.LookupFailed)
        {
            result.LookupFailed = true;
            result.Errors.Add($"Could not read the current records for {state.Serial}, so nothing was changed.");
            return result;
        }
        if (state.TargetRefusal is { } refusal)
        {
            result.Errors.Add(refusal + " Nothing was changed.");
            return result;
        }

        foreach (var twin in StaleEntraTwins(state))
        {
            var deleted = await DeleteEntraDeviceAsync(twin.Id, confirmed: true);
            var label = $"stale Entra twin {twin.Id} ({twin.DisplayName}, {twin.TrustType ?? "unknown trust"})";
            if (deleted.Success)
            {
                result.Deleted.Add(label);
                if (string.Equals(twin.TrustType, "ServerAd", StringComparison.OrdinalIgnoreCase))
                    result.ResyncRisk.Add(twin.DisplayName ?? twin.Id);
            }
            else result.Errors.Add($"{label}: {deleted.Message}");
        }

        result.Success = result.Errors.Count == 0;
        return result;
    }

    /// <summary>
    /// Remove the stale directory records that block a machine from re-enrolling:
    /// the Intune managedDevice and the Entra device objects found for it, except
    /// the one the AutoPilot identity is registered to.
    ///
    /// The AutoPilot identity is deliberately retained — it holds the hardware
    /// hash. So is the Entra object it points at: AutoPilot registration created
    /// that object, and the next enrollment does not. Deleting it leaves the
    /// identity pointing at nothing, and OOBE fails at "Registering your device
    /// for mobile management" with 0x801c03f3 until the hardware hash is
    /// re-registered. The Intune record and any other Entra objects (hybrid and
    /// registered leftovers, duplicates from earlier joins) are re-created or not
    /// needed, so they go.
    ///
    /// <paramref name="includeAutopilotEntraObject"/> deletes the AutoPilot-bound
    /// object as well, for a machine whose AutoPilot identity is about to be
    /// deleted and its hash re-registered.
    /// </summary>
    public async Task<RecordCleanupResult> CleanDeviceRecordsAsync(
        string serialNumber, bool confirmed = false, bool includeAutopilotEntraObject = false)
    {
        var result = new RecordCleanupResult { Serial = serialNumber };

        if (!confirmed)
        {
            result.Errors.Add("Confirmation required: this destructive action must be invoked with confirmed: true.");
            Log.Warning("Refused unconfirmed destructive action cleanDeviceRecords for {Serial}", serialNumber);
            return result;
        }

        var state = await GetDeviceRecordStateAsync(serialNumber);

        // A lookup that never reached Graph reports every record as absent, which
        // here would read as "already clean" and quietly do nothing — leaving the
        // records that block re-enrollment in place while reporting success.
        if (state.LookupFailed)
        {
            result.LookupFailed = true;
            result.Errors.Add(
                $"Could not read the current records for {serialNumber}, so nothing was changed. " +
                $"Elevated Graph call failed: {state.LookupError ?? "reason unavailable"}");
            Log.Error("Refused cleanDeviceRecords for {Serial}: record lookup failed", serialNumber);
            return result;
        }

        if (state.TargetRefusal is { } refusal)
        {
            result.Errors.Add(refusal + " Nothing was changed.");
            Log.Warning("Refused cleanDeviceRecords for {Serial}: target not unique", serialNumber);
            return result;
        }

        result.RetainedAutopilotId = state.Autopilot?.Id;

        if (state.Intune != null)
        {
            var deleted = await DeleteManagedDeviceAsync(state.Intune.Id, confirmed: true);
            if (deleted.Success) result.Deleted.Add($"Intune managedDevice {state.Intune.Id} ({state.Intune.DeviceName})");
            else result.Errors.Add($"Intune managedDevice {state.Intune.Id}: {deleted.Message}");
        }
        else
        {
            result.Skipped.Add("Intune managedDevice: no record");
        }

        var (toDelete, toKeep) = EntraCleanupPlan(state, includeAutopilotEntraObject);

        foreach (var kept in toKeep)
        {
            result.RetainedEntraDeviceIds.Add(kept.Id);
            result.Skipped.Add(
                $"Entra device {kept.Id} ({kept.DisplayName}): kept, because AutoPilot identity {state.Autopilot?.Id} is registered to it " +
                "and the next OOBE needs it");
        }

        var boundDeviceId = AutopilotBoundEntraDeviceId(state);
        foreach (var entra in toDelete)
        {
            var deleted = await DeleteEntraDeviceAsync(entra.Id, confirmed: true);
            if (deleted.Success)
            {
                var autopilotBound = boundDeviceId != null &&
                    string.Equals(entra.DeviceId?.Trim(), boundDeviceId, StringComparison.OrdinalIgnoreCase);
                result.Deleted.Add($"Entra device {entra.Id} ({entra.DisplayName}, {entra.TrustType ?? "unknown trust"})" +
                    (autopilotBound ? " — AutoPilot-bound: delete the AutoPilot identity and re-register the hardware hash before the next OOBE" : ""));
                if (string.Equals(entra.TrustType, "ServerAd", StringComparison.OrdinalIgnoreCase))
                    result.ResyncRisk.Add(entra.DisplayName ?? entra.Id);
            }
            else result.Errors.Add($"Entra device {entra.Id}: {deleted.Message}");
        }

        if (state.EntraDevices.Count == 0) result.Skipped.Add("Entra device object: no record");

        result.Success = result.Errors.Count == 0;
        return result;
    }

    #endregion

    #region Directory audit log

    /// <summary>
    /// Beta endpoints, for the surfaces that have no v1.0 equivalent.
    ///
    /// <see cref="_client"/> is based at v1.0 and relative URLs resolve against
    /// it, so an absolute URL is how a beta collection is reached. That works on
    /// both transports: the elevation handler forwards <c>RequestUri</c> verbatim
    /// to <c>az rest --uri</c>.
    /// </summary>
    private const string GraphBeta = "https://graph.microsoft.com/beta/";

    /// <summary>
    /// Read the Entra directory audit log, newest first.
    ///
    /// This answers "what changed this object, and who did it" — the question a
    /// plain lookup cannot. Automation appears as the application holding the
    /// service principal, so an object removed by a lifecycle policy or a
    /// pipeline is attributable here and nowhere else.
    ///
    /// Requires AuditLog.Read.All. Without it Graph returns 403 rather than an
    /// empty collection; that is logged rather than flattened into "no results",
    /// because the two mean very different things to whoever is asking.
    /// </summary>
    /// <param name="filter">Raw OData $filter, or null for everything recent.</param>
    /// <param name="limit">Maximum entries to return.</param>
    public async Task<List<DirectoryAuditEvent>> GetDirectoryAuditsAsync(string? filter, int limit = 50)
    {
        if (!await SetAuthorizationAsync())
        {
            return new List<DirectoryAuditEvent>();
        }

        try
        {
            var url = $"auditLogs/directoryAudits?$top={PageSizeFor(limit)}";
            if (!string.IsNullOrWhiteSpace(filter))
            {
                url += $"&$filter={Uri.EscapeDataString(filter)}";
            }

            var events = new List<DirectoryAuditEvent>();

            while (url != null && events.Count < limit)
            {
                var response = await _client.GetAsync(url);

                if (!response.IsSuccessStatusCode)
                {
                    Log.Warning(
                        "Failed to read directory audits: {Status} - {Error}",
                        response.StatusCode, await ReadErrorBodyAsync(response));
                    break;
                }

                var result = await response.Content.ReadFromJsonAsync<DirectoryAuditListResponse>(_jsonOptions);
                if (result?.Value != null)
                {
                    events.AddRange(result.Value);
                }

                url = result?.NextLink;
                if (url != null && url.StartsWith(_client.BaseAddress!.ToString()))
                {
                    url = url.Substring(_client.BaseAddress.ToString().Length);
                }
            }

            // Graph does not guarantee ordering once a $filter is applied, and an
            // audit trail read out of order is actively misleading.
            return events
                .OrderByDescending(e => e.ActivityDateTime)
                .Take(limit)
                .ToList();
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Failed to read directory audits");
            return new List<DirectoryAuditEvent>();
        }
    }

    #endregion

    #region Intune Settings Catalog

    /// <summary>
    /// Search the Settings Catalog definitions.
    ///
    /// Matching runs here rather than on the server on purpose. The catalog holds
    /// tens of thousands of definitions, its $filter support does not cover the
    /// fields anyone actually searches on, and $search is not offered on this
    /// collection at all — while the useful term is usually a fragment of the
    /// setting id or a word from its description. So the platform slice, which
    /// Graph does support, is pushed down, and the substring match runs locally.
    ///
    /// Paging stops as soon as <paramref name="limit"/> matches are found, so a
    /// specific query costs a page or two rather than the whole catalog.
    /// </summary>
    /// <param name="query">Substring matched against id, display name, description, category and keywords. Null returns the catalog in order.</param>
    /// <param name="platform">Applicability platform, e.g. windows10, macOS. Null for all.</param>
    /// <param name="limit">Maximum matches to return.</param>
    /// <param name="maxPages">Ceiling on pages fetched, so a query matching nothing still terminates.</param>
    public async Task<List<SettingsCatalogDefinition>> SearchSettingsCatalogAsync(
        string? query, string? platform = null, int limit = 25, int maxPages = 40)
    {
        if (!await SetAuthorizationAsync())
        {
            return new List<SettingsCatalogDefinition>();
        }

        try
        {
            var url = $"{GraphBeta}deviceManagement/configurationSettings?$top={MaxGraphPageSize}";
            if (!string.IsNullOrWhiteSpace(platform))
            {
                url += $"&$filter={Uri.EscapeDataString($"applicability/platform has '{platform}'")}";
            }

            var matches = new List<SettingsCatalogDefinition>();
            var pages = 0;

            while (url != null && matches.Count < limit && pages < maxPages)
            {
                pages++;
                var response = await _client.GetAsync(url);

                if (!response.IsSuccessStatusCode)
                {
                    Log.Warning(
                        "Failed to read the Settings Catalog: {Status} - {Error}",
                        response.StatusCode, await ReadErrorBodyAsync(response));
                    break;
                }

                var result = await response.Content.ReadFromJsonAsync<SettingsCatalogListResponse>(_jsonOptions);
                foreach (var setting in result?.Value ?? new List<SettingsCatalogDefinition>())
                {
                    if (MatchesSettingQuery(setting, query))
                    {
                        matches.Add(setting);
                        if (matches.Count >= limit) break;
                    }
                }

                url = result?.NextLink;
            }

            Log.Debug("Settings Catalog search matched {Count} definition(s) over {Pages} page(s)", matches.Count, pages);
            return matches;
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Failed to search the Settings Catalog");
            return new List<SettingsCatalogDefinition>();
        }
    }

    /// <summary>
    /// Whether a definition matches a free-text query.
    ///
    /// The id is searched as well as the prose. Someone who already holds an id
    /// and wants to know whether it is real is the most common reason to search
    /// this catalog at all, so an exact id must match as readily as a word from a
    /// description. Every term has to appear somewhere, so a two-word query
    /// narrows rather than widens.
    /// </summary>
    internal static bool MatchesSettingQuery(SettingsCatalogDefinition setting, string? query)
    {
        if (string.IsNullOrWhiteSpace(query)) return true;

        var haystack = string.Join(
            ' ',
            setting.Id,
            setting.DisplayName ?? "",
            setting.Description ?? "",
            setting.CategoryId ?? "",
            string.Join(' ', setting.Keywords));

        return query
            .Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .All(term => haystack.Contains(term, StringComparison.OrdinalIgnoreCase));
    }

    #endregion

    public void Dispose()
    {
        _client.Dispose();
    }
}
