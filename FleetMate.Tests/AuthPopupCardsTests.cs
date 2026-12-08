using FleetMate.Core.Config;
using FleetMate.Core.Models;
using FleetMate.Core.Models.Tickets;
using FleetMate.Core.Services;
using Xunit;

namespace FleetMate.Tests;

/// <summary>The cards in the toolbar Authentication popover, shared by both apps.</summary>
public class AuthPopupCardsTests
{
    private static readonly DateTime Now = new(2026, 3, 10, 12, 0, 0);

    private static AuthManager Auth(FleetMateConfig config, AppEdition? edition = null) => new(config, edition ?? AppEdition.TicketsMate);

    private static FleetMateConfig TdxOnly() => new() { Tdx = new TdxConfig { BaseUrl = "https://service.example.invalid" } };

    [Theory]
    [InlineData(0, "just now")]
    [InlineData(90, "just now")]
    [InlineData(5 * 60, "5m ago")]
    [InlineData(3 * 3600, "3h ago")]
    [InlineData(2 * 86400, "2d ago")]
    public void RelativeTimeUsesTheShortUnits(int secondsAgo, string expected) =>
        Assert.Equal(expected, AuthPopupCards.Relative(Now.AddSeconds(-secondsAgo), Now));

    [Fact]
    public void RelativeTimePastAWeekIsTheDate() =>
        Assert.Equal("Feb 20", AuthPopupCards.Relative(new DateTime(2026, 2, 20, 9, 0, 0), Now));

    [Fact]
    public void ATeamDynamixSystemNotSignedInOffersSignInAndSaysWhenItWasChecked()
    {
        var auth = Auth(TdxOnly());
        auth.Update(AuthSystemId.Tdx, AuthTokenState.Expired());
        auth.Systems[AuthSystemId.Tdx].LastChecked = Now.AddMinutes(-7);

        var card = Assert.Single(Assert.Single(AuthPopupCards.Build(auth, Now)).Cards);

        Assert.Equal(AuthSystemId.Tdx, card.Id);
        Assert.Equal("Needs sign-in", card.Status.Label);
        Assert.Equal("7m ago", card.Checked);
        Assert.True(card.OffersSignIn);
    }

    [Fact]
    public void ASignedInSystemOffersNoSignIn()
    {
        var auth = Auth(TdxOnly());
        auth.Update(AuthSystemId.Tdx, AuthTokenState.Valid("ada@example.invalid"));

        var card = Assert.Single(Assert.Single(AuthPopupCards.Build(auth, Now)).Cards);

        Assert.False(card.OffersSignIn);
        Assert.Equal("Valid", card.Status.Label);
        Assert.Equal("ada@example.invalid", card.Account);
    }

    [Fact]
    public void ASystemNeverCheckedHasNoCheckedTime()
    {
        var card = AuthPopupCards.Card(new AuthSystemStatus { SystemId = AuthSystemId.Tdx, State = AuthTokenState.Configured() }, Now);

        Assert.Null(card.Checked);
    }

    [Fact]
    public void ASystemThatIsNotConfiguredOffersNoSignIn()
    {
        var auth = Auth(new FleetMateConfig(), AppEdition.TicketsMate);

        var card = Assert.Single(Assert.Single(AuthPopupCards.Build(auth, Now)).Cards);

        Assert.Equal("Not configured", card.Status.Label);
        Assert.False(card.OffersSignIn);
    }

    [Fact]
    public void ACheckInProgressOffersNoSignIn()
    {
        var auth = Auth(TdxOnly());
        auth.Update(AuthSystemId.Tdx, AuthTokenState.Authenticating());

        Assert.False(Assert.Single(Assert.Single(AuthPopupCards.Build(auth, Now)).Cards).OffersSignIn);
    }

    [Fact]
    public void AFailedCheckCarriesItsReasonAndNeverReadsAsSignedIn()
    {
        var auth = Auth(TdxOnly());
        auth.Update(AuthSystemId.Tdx, AuthTokenState.Failed("The service did not answer."));

        var card = Assert.Single(Assert.Single(AuthPopupCards.Build(auth, Now)).Cards);

        Assert.Equal("Failed", card.Status.Label);
        Assert.Equal("The service did not answer.", card.Problem);
    }

    [Fact]
    public void SystemsThatOfferSignInAreOnlyTheTicketingSystemAndTheDevOpsHost()
    {
        var offered = Enum.GetValues<AuthSystemId>()
            .Where(id => AuthPopupCards.Card(new AuthSystemStatus { SystemId = id, State = AuthTokenState.Expired() }, Now).OffersSignIn)
            .ToList();

        Assert.Equal(new[] { AuthSystemId.Tdx, AuthSystemId.DevOps }, offered);
    }

    [Fact]
    public void AnEditionThatUsesOnlyTicketsShowsOnlyTheTicketingGroup()
    {
        var auth = Auth(new FleetMateConfig
        {
            Graph = new GraphConfig { TenantId = "11111111-2222-3333-4444-555555555555" },
            Tdx = new TdxConfig { BaseUrl = "https://service.example.invalid" },
        }, AppEdition.TicketsMate);

        var groups = AuthPopupCards.Build(auth, Now);

        var group = Assert.Single(groups);
        Assert.Equal(AuthCategory.Tickets, group.Category);
        Assert.All(group.Cards, c => Assert.Equal(AuthSystemId.Tdx, c.Id));
    }

    [Fact]
    public void ASystemTheConfigurationDoesNotNameIsNotListed()
    {
        var groups = AuthPopupCards.Build(Auth(new FleetMateConfig(), AppEdition.FleetMate), Now);

        Assert.DoesNotContain(groups.SelectMany(g => g.Cards), c => c.Id is AuthSystemId.Tdx or AuthSystemId.Graph or AuthSystemId.Snipe);
    }
}
