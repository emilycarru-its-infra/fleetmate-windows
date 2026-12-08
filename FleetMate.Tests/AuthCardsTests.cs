using FleetMate.Core.Config;
using FleetMate.Core.Models;
using FleetMate.Core.Models.Tickets;
using FleetMate.Core.Services;
using Xunit;

namespace FleetMate.Tests;

/// <summary>The cards Settings › Authentication draws in both apps: grouped by provider, no elevation monitor needed.</summary>
public class AuthCardsTests
{
    private static FleetMateConfig Config(string? tenant = "11111111-2222-3333-4444-555555555555", string? tdx = "https://service.example.invalid") =>
        new()
        {
            Graph = tenant == null ? new GraphConfig() : new GraphConfig { TenantId = tenant },
            Tdx = tdx == null ? null : new TdxConfig { BaseUrl = tdx },
        };

    private static IReadOnlyList<AuthProviderCard> Build(FleetMateConfig config, AppEdition? edition = null, bool graphElevated = true)
    {
        var auth = new AuthManager(config, edition ?? AppEdition.FleetMate);
        return AuthCards.Build(config, auth, null, graphElevated, _ => false, AuthDisplayStatus.Checking(), edition ?? AppEdition.FleetMate);
    }

    [Fact]
    public void GraphRidesTheAzureCliCardAndTeamDynamixTheSingleSignOnCard()
    {
        var cards = Build(Config());

        var az = Assert.Single(cards, c => c.Provider == CredentialProvider.AzureCli);
        Assert.Contains(az.Rows, r => r.Id == AuthSystemId.Intune);
        Assert.DoesNotContain(az.Rows, r => r.Id == AuthSystemId.Graph);
        var sso = Assert.Single(cards, c => c.Provider == CredentialProvider.SingleSignOn);
        Assert.Contains(sso.Rows, r => r.Id == AuthSystemId.Tdx);
    }

    [Fact]
    public void IntuneStandsForGraphAndRunsThroughItsElevatedSession()
    {
        var az = Build(Config()).Single(c => c.Provider == CredentialProvider.AzureCli);

        var intune = az.Rows.Single(r => r.Id == AuthSystemId.Intune);
        Assert.Equal("Intune (Microsoft Graph)", intune.Name);
        Assert.Equal(GraphDomain.Devices, intune.Domain);
        Assert.Contains(intune.Details, d => d.Label == "Runs through" && d.Value!.Contains("elevated session"));
        Assert.Contains(intune.Details, d => d.Label == "Tenant ID" && d.Value == "11111111-2222...");
    }

    [Fact]
    public void TheDirectTransportMovesGraphToSingleSignOn()
    {
        var cards = Build(Config(), graphElevated: false);

        var sso = Assert.Single(cards, c => c.Provider == CredentialProvider.SingleSignOn);
        var intune = sso.Rows.Single(r => r.Id == AuthSystemId.Intune);
        Assert.Null(intune.Domain);
        Assert.Contains(intune.Details, d => d.Label == "Token source");
    }

    [Fact]
    public void AMissingTenantIsListedWithWhatItNeeds()
    {
        var az = Build(Config(tenant: null)).Single(c => c.Provider == CredentialProvider.AzureCli);

        var graph = az.Rows.Single(r => r.Name == "Microsoft Graph");
        Assert.Equal(AuthDisplayKind.NotConfigured, graph.Status.Kind);
        Assert.Contains(graph.Details, d => d.Label == "Needs");
    }

    [Fact]
    public void ReportMateIsListedAsNeedingItsAddressUntilSet()
    {
        var sso = Build(Config()).Single(c => c.Provider == CredentialProvider.SingleSignOn);

        var reportMate = sso.Rows.Single(r => r.Name == "ReportMate");
        Assert.Equal(AuthDisplayKind.NotConfigured, reportMate.Status.Kind);
        Assert.Contains(reportMate.Details, d => d.Label == "Needs" && d.Value!.Contains("API URL"));
    }

    [Fact]
    public void ReportMateReadsItsOwnCheckOnceSetUp()
    {
        var config = Config();
        config.ReportMateUrl = "https://reports.example.invalid";
        config.ReportMateOidcAudience = "api://reports-example";
        var auth = new AuthManager(config, AppEdition.FleetMate);

        var cards = AuthCards.Build(config, auth, null, true, _ => false, AuthDisplayStatus.Valid);

        var reportMate = cards.Single(c => c.Provider == CredentialProvider.SingleSignOn).Rows.Single(r => r.Name == "ReportMate");
        Assert.Equal(AuthDisplayKind.Valid, reportMate.Status.Kind);
    }

    [Fact]
    public void TheCliCardsAppearEvenWithNothingUnderThem()
    {
        var cards = Build(Config(tenant: null, tdx: null));

        Assert.Contains(cards, c => c.Provider == CredentialProvider.GitHubCli);
        Assert.False(cards.Single(c => c.Provider == CredentialProvider.GitHubCli).ShowsRows);
    }

    [Fact]
    public void TheGitHubCardReadsAsCheckingUntilTheCliAccountsAreRead()
    {
        var gh = Build(Config()).Single(c => c.Provider == CredentialProvider.GitHubCli);

        Assert.Equal(AuthDisplayStatus.Checking().Label, gh.StatusLabel);
    }

    [Fact]
    public void AnEditionWithAFixedSignInListShowsOnlyThose()
    {
        var cards = Build(Config(tenant: null), AppEdition.TicketsMate);

        var card = Assert.Single(cards);
        Assert.Equal(CredentialProvider.SingleSignOn, card.Provider);
        Assert.All(card.Rows, r => Assert.Equal(AuthSystemId.Tdx, r.Id));
    }

    [Theory]
    [InlineData(null, "")]
    [InlineData("", "")]
    [InlineData("11111111-2222-3333-4444-555555555555", "11111111-2222...")]
    [InlineData("short", "short")]
    [InlineData("abcdefghijklmnopqrstu", "abcdefghijklmn...")]
    public void ShortIdKeepsTheFirstGroupsOfAnIdentifier(string? value, string expected) =>
        Assert.Equal(expected, AuthCards.ShortId(value));
}
