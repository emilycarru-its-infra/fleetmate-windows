namespace FleetMate.Core.Services.Projects;

/// <summary>What the connectivity test learns from acquiring a token. The token itself never leaves the service.</summary>
public sealed record DevOpsTokenProbe(bool Acquired, string? UserName, int? ExpiresInSeconds);

public partial class AzureDevOpsService
{
    /// <summary>
    /// Acquires a token the way every call does and reports who it is for and how long it lasts,
    /// without handing the token out.
    /// </summary>
    public async Task<DevOpsTokenProbe> ProbeTokenAsync()
    {
        var token = await GetAccessTokenAsync();
        if (string.IsNullOrEmpty(token)) return new DevOpsTokenProbe(false, null, null);
        var (name, email) = DevOpsSsoService.ExtractUserInfoFromJwt(token);
        var expiry = DevOpsSsoService.ExtractExpiryFromJwt(token);
        return new DevOpsTokenProbe(true, name ?? email,
            expiry is { } at ? Math.Max(0, (int)(at - DateTime.UtcNow).TotalSeconds) : null);
    }
}
