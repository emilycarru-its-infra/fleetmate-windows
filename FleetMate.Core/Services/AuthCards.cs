using FleetMate.Core.Config;
using FleetMate.Core.Models;

namespace FleetMate.Core.Services;

/// <summary>One system's row on a provider card.</summary>
public sealed record AuthCardRow(
    AuthSystemId? Id,
    string Name,
    string Glyph,
    string Method,
    AuthDisplayStatus Status,
    IReadOnlyList<(string Label, string? Value)> Details,
    GraphDomain? Domain = null,
    DateTime? LastChecked = null);

/// <summary>One provider's card: where a credential comes from and the systems that depend on it.</summary>
public sealed record AuthProviderCard(
    CredentialProvider Provider,
    string Title,
    string Summary,
    string StatusLabel,
    AuthDisplayTone StatusTone,
    IReadOnlyList<(string Label, string? Value)> Details,
    IReadOnlyList<AuthCardRow> Rows,
    bool ShowsRows);

/// <summary>
/// What Settings › Authentication shows, as data: one card per credential
/// provider (single sign-on, the az sign-in, the gh sign-in, stored
/// credentials), listing the systems that depend on it, so one expired az
/// session reads as one problem. The WPF and WinUI pages draw the same cards.
/// Every row and card carries one status model (<see cref="AuthDisplayStatus"/>).
/// </summary>
public static class AuthCards
{
    /// <summary>The cards for the configured systems, in provider order; empty providers are left out.</summary>
    /// <param name="monitor">The elevated sessions' monitor, or null when there is none.</param>
    /// <param name="isStartingElevation">True for a domain whose session this process is creating.</param>
    /// <param name="reportMateStatus">ReportMate's own check, which the auth manager does not probe.</param>
    public static IReadOnlyList<AuthProviderCard> Build(FleetMateConfig config, AuthManager auth, ElevationMonitor? monitor,
        bool graphElevated, Func<GraphDomain, bool> isStartingElevation, AuthDisplayStatus reportMateStatus, AppEdition? edition = null)
    {
        edition ??= AppEdition.Current;
        // Intune and Microsoft Graph share one probe and one session, so the
        // Intune row stands for both.
        var ids = auth.ConfiguredSystems.Select(s => s.SystemId)
            .Where(id => id != AuthSystemId.Graph || !auth.Systems.ContainsKey(AuthSystemId.Intune));
        var groups = AuthProviderGrouping.Group(ids, config, graphElevated).ToDictionary(g => g.Provider, g => g.Systems);

        var cards = new List<AuthProviderCard>();
        foreach (var provider in Enum.GetValues<CredentialProvider>())
        {
            var rows = (groups.GetValueOrDefault(provider) ?? Array.Empty<AuthSystemId>())
                .Select(id => RowFor(config, auth, monitor, graphElevated, isStartingElevation, id))
                .Concat(UnconfiguredRows(provider, config, graphElevated, reportMateStatus, edition))
                .ToList();
            // The CLI sign-ins are cards even with nothing under them: az is
            // the trust anchor for elevation, gh is how Development reads.
            var cliCard = edition.ProbesCliAccounts && provider is CredentialProvider.AzureCli or CredentialProvider.GitHubCli;
            if (rows.Count == 0 && !cliCard) continue;

            var account = AccountStatus(auth, provider);
            var members = rows.Select(r => r.Status).ToList();
            if (account != null) members.Insert(0, account);
            // The gh sign-in has no state beyond the account, so its card lists
            // what uses it instead of repeating a row.
            var showRows = provider != CredentialProvider.GitHubCli;
            var (label, tone) = provider == CredentialProvider.GitHubCli && account != null
                ? (account.Label, account.Tone)
                : AuthDisplayStatus.Summary(members);
            cards.Add(new AuthProviderCard(provider, provider.Title(), provider.Summary(), label, tone,
                ProviderDetails(config, auth, provider).ToList(), rows, showRows));
        }
        return cards;
    }

    /// <summary>Systems that are not set up yet, listed so a missing setting is visible.</summary>
    public static IEnumerable<AuthCardRow> UnconfiguredRows(CredentialProvider provider, FleetMateConfig config,
        bool graphElevated, AuthDisplayStatus reportMateStatus, AppEdition? edition = null)
    {
        edition ??= AppEdition.Current;
        if (!edition.ListsEverySignIn) yield break;

        var graphProvider = graphElevated ? CredentialProvider.AzureCli : CredentialProvider.SingleSignOn;
        if (provider == graphProvider && string.IsNullOrEmpty(config.Graph?.TenantId))
            yield return new AuthCardRow(null, "Microsoft Graph", AuthSystemId.Graph.Icon(),
                AuthProviderGrouping.MethodDescription(AuthSystemId.Graph, config, graphElevated),
                AuthDisplayStatus.NotConfigured,
                new (string, string?)[]
                {
                    ("Needs", "Tenant ID (Microsoft Graph, above), or GraphTenantId in managed settings"),
                    ("Used by", "Devices, Identity and Enrollment"),
                });

        if (provider == CredentialProvider.SingleSignOn)
        {
            var hasUrl = !string.IsNullOrEmpty(config.ReportMateUrl);
            var ready = hasUrl && config.ReportMateUsesOidc;
            yield return new AuthCardRow(null, "ReportMate", "", "Brokered bearer",
                ready ? reportMateStatus : AuthDisplayStatus.NotConfigured,
                ready
                    ? new (string, string?)[]
                    {
                        ("API URL", config.ReportMateUrl),
                        ("Audience", ShortId(config.ReportMateOidcAudience)),
                    }
                    : new (string, string?)[]
                    {
                        ("API URL", hasUrl ? config.ReportMateUrl : null),
                        ("Needs", ReportMateNeeds(hasUrl)),
                        ("Used by", "Reporting"),
                    });
        }
    }

    /// <summary>The settings Reporting still lacks, by the names they are set under.</summary>
    public static string ReportMateNeeds(bool hasUrl) => hasUrl
        ? "ReportMateOidcAudience in managed settings"
        : "API URL (ReportMate, above) and ReportMateOidcAudience in managed settings";

    /// <summary>One system's row.</summary>
    public static AuthCardRow RowFor(FleetMateConfig config, AuthManager auth, ElevationMonitor? monitor,
        bool graphElevated, Func<GraphDomain, bool> isStartingElevation, AuthSystemId id)
    {
        var system = auth.Systems[id];
        var status = AuthDisplayStatus.From(system.State, system.LastChecked);
        var domain = AuthProviderGrouping.ElevationDomain(id, graphElevated);
        if (status.IsChecking && domain is { } d && (isStartingElevation(d) || monitor?.StateOf(d) == ElevationSessionState.Starting))
            status = AuthDisplayStatus.Checking("Starting elevated session…");
        // A verified system that runs through an elevated session reads as that
        // session: Ready while it runs, a grey Stopped when it has stopped. A
        // stopped container is not a credential problem.
        else if (status.Kind == AuthDisplayKind.Valid && domain is { } vd && monitor is { Enabled: true } m)
            status = m.StateOf(vd) switch
            {
                ElevationSessionState.Ready => AuthDisplayStatus.Ready,
                ElevationSessionState.Expired or ElevationSessionState.None => AuthDisplayStatus.Standby,
                ElevationSessionState.Starting => AuthDisplayStatus.Checking("Starting…"),
                _ => status,
            };

        var details = new List<(string, string?)>();
        switch (id)
        {
            case AuthSystemId.Intune or AuthSystemId.Graph or AuthSystemId.Entra:
                details.Add(("Tenant ID", ShortId(config.Graph?.TenantId)));
                if (domain is { } elevationDomain)
                {
                    // The session's own state, identity and Start action are in
                    // the Elevated sessions block on the Azure CLI card.
                    details.Add(("Runs through", $"{elevationDomain.DomainName()} elevated session"));
                }
                else
                {
                    details.Add(("Token source", "Windows broker (your sign-in)"));
                }
                break;
            case AuthSystemId.DevOps:
                details.Add(("Organization", config.AzureDevOps?.Organization ?? "not set — required"));
                details.Add(("Project", config.AzureDevOps?.Project ?? (config.AzureDevOps?.Organization != null ? "auto-discovered" : null)));
                if (system.State.Kind == AuthStateKind.Valid) details.Add(("Signed in as", system.User ?? system.State.User));
                break;
            case AuthSystemId.Tdx:
                details.Add(("Base URL", config.Tdx?.BaseUrl));
                if (system.State.Kind == AuthStateKind.Valid) details.Add(("Acting as", system.User ?? system.State.User));
                if (string.IsNullOrEmpty(config.Tdx?.BaseUrl))
                    details.Add(("Needs", "Base URL and Ticketing App ID (TeamDynamix, above), or TdxBaseUrl in managed settings"));
                break;
            case AuthSystemId.Snipe:
                details.Add(("Instance URL", config.SnipeUrl));
                if (config.SnipeUsesOidc) details.Add(("Audience", ShortId(config.SnipeOidcAudience)));
                else details.Add(("Needs", "SnipeOidcAudience in managed settings, for SSO"));
                break;
            case AuthSystemId.Ledgine:
                details.Add(("Instance URL", config.CellarumUrl));
                if (!string.IsNullOrWhiteSpace(config.CellarumOidcAudience)) details.Add(("Audience", ShortId(config.CellarumOidcAudience)));
                else details.Add(("Needs", "CellarumOidcAudience in managed settings, for SSO"));
                if (system.State.Kind == AuthStateKind.Valid) details.Add(("Signed in as", system.User ?? system.State.User));
                break;
            case AuthSystemId.GitHub:
                details.Add(("Organization", config.Tasks?.Providers?.GitHub?.Organization));
                details.Add(("Project #", config.Tasks?.Providers?.GitHub?.ProjectNumber?.ToString()));
                break;
            case AuthSystemId.Gitea:
                details.Add(("Instance URL", config.Tasks?.Providers?.Gitea?.Url));
                break;
        }

        var name = id switch
        {
            // On a card of its own the Intune row speaks for Graph as a whole.
            AuthSystemId.Intune => "Intune (Microsoft Graph)",
            _ => id.DisplayName(),
        };
        return new AuthCardRow(id, name, id.Icon(), AuthProviderGrouping.MethodDescription(id, config, graphElevated),
            status, details, domain, system.LastChecked);
    }

    /// <summary>The CLI account's own status, for the providers that have one.</summary>
    public static AuthDisplayStatus? AccountStatus(AuthManager auth, CredentialProvider provider)
    {
        switch (provider)
        {
            case CredentialProvider.AzureCli:
                if (!auth.CliAccountsChecked) return AuthDisplayStatus.Checking();
                if (auth.AzAccount is not { } az) return AuthDisplayStatus.NeedsSignIn;
                return az.IsServicePrincipal
                    ? AuthDisplayStatus.Failed("Signed in as a service principal, so actions will not show as you.")
                    : AuthDisplayStatus.Valid;
            case CredentialProvider.GitHubCli:
                if (!auth.CliAccountsChecked) return AuthDisplayStatus.Checking();
                return auth.GhAccount == null ? AuthDisplayStatus.NeedsSignIn : AuthDisplayStatus.Valid;
            default:
                return null;
        }
    }

    /// <summary>The lines under a CLI provider's title: who is signed in, and what uses it.</summary>
    public static IEnumerable<(string Label, string? Value)> ProviderDetails(FleetMateConfig config, AuthManager auth, CredentialProvider provider)
    {
        switch (provider)
        {
            case CredentialProvider.AzureCli:
                if (auth.AzAccount is { } az)
                {
                    yield return ("Signed in as", az.User);
                    yield return ("Tenant", ShortId(az.TenantId));
                    yield return ("Subscription", az.Subscription);
                }
                else if (auth.CliAccountsChecked)
                {
                    yield return ("Status", "Not signed in. Every system below needs this.");
                }
                break;
            case CredentialProvider.GitHubCli:
                if (auth.GhAccount is { } gh) yield return ("Signed in as", gh.User);
                else if (auth.CliAccountsChecked) yield return ("Status", "Not signed in");
                var uses = new List<string> { "Development (repositories, pull requests, Actions)" };
                if (config.Tasks?.Providers?.GitHub is { Enabled: true }) uses.Add("Projects (issues)");
                yield return ("Used by", string.Join(", ", uses));
                yield return ("Organization", config.Tasks?.Providers?.GitHub?.Organization);
                break;
        }
    }

    /// <summary>An identifier cut to its first two groups, so a GUID does not fill a line.</summary>
    public static string ShortId(string? s)
    {
        if (string.IsNullOrEmpty(s)) return "";
        var parts = s.Split('-');
        if (parts.Length >= 2)
            return $"{parts[0]}-{parts[1]}...";
        return s.Length > 14 ? $"{s[..14]}..." : s;
    }
}
