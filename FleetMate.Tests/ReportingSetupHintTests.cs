using FleetMate.Core.Models.Reporting;
using Xunit;

namespace FleetMate.Tests;

/// <summary>A Reporting page that cannot read names the FleetMate setting to fill in.</summary>
public class ReportingSetupHintTests
{
    [Fact]
    public void NoAddressNamesTheUrlAndAudience()
    {
        var hint = ReportingSetupHint.Text(hasUrl: false, audience: null);
        Assert.Contains("ReportMate API URL", hint);
        Assert.Contains("ReportMateOidcAudience", hint);
        Assert.DoesNotContain("passphrase", hint, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void NoAudienceNamesTheAudience()
    {
        var hint = ReportingSetupHint.Text(hasUrl: true, audience: null);
        Assert.Contains("ReportMateOidcAudience", hint);
        Assert.DoesNotContain("API URL", hint);
    }

    [Fact]
    public void AFailedTokenPointsAtTheStatusCard()
    {
        Assert.Contains("Authentication Status", ReportingSetupHint.Text(hasUrl: true, audience: "api://reportmate"));
    }
}
