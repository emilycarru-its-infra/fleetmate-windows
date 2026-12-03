using FleetMate.Core.Config;
using FleetMate.Core.Models.Devices;
using Xunit;

namespace FleetMate.Tests;

public class EnrollmentSettingsTests
{
    [Fact]
    public void WindowsIsConnectedThroughDevicesAndAppleNeedsAProfile()
    {
        var none = EnrollmentSettings.Sources(graphConfigured: false, appleProfiles: 0);

        Assert.Equal("Connect Devices to read Windows registrations.", none[0].Detail);
        Assert.Equal("Add an enrollment organization below.", none[1].Detail);

        var some = EnrollmentSettings.Sources(graphConfigured: true, appleProfiles: 2);
        Assert.Equal("Registrations are read through the Devices connection.", some[0].Detail);
        Assert.Equal("2 organizations read.", some[1].Detail);
        Assert.Equal("1 organization read.", EnrollmentSettings.Sources(true, 1)[1].Detail);
    }

    [Fact]
    public void AProfileNeedsEveryFieldAndAKeyFileThatExists()
    {
        bool Exists(string path) => path == "key.p8";

        Assert.Null(EnrollmentSettings.Validate("Campus", "SCHOOLAPI.x", "KEY1", "key.p8", Exists));
        Assert.NotNull(EnrollmentSettings.Validate("", "SCHOOLAPI.x", "KEY1", "key.p8", Exists));
        Assert.NotNull(EnrollmentSettings.Validate("Campus", " ", "KEY1", "key.p8", Exists));
        Assert.NotNull(EnrollmentSettings.Validate("Campus", "SCHOOLAPI.x", null, "key.p8", Exists));
        Assert.NotNull(EnrollmentSettings.Validate("Campus", "SCHOOLAPI.x", "KEY1", "missing.p8", Exists));
        Assert.NotNull(EnrollmentSettings.Validate("Campus", "SCHOOLAPI.x", "KEY1", null, Exists));
    }

    [Fact]
    public void ProfilesAreListedWithTheirServiceAndName()
    {
        var profiles = new[] { new AppleOrgProfile("Campus", "SCHOOLAPI.a"), new AppleOrgProfile("Shop", "BUSINESSAPI.b") };

        var lines = EnrollmentSettings.ProfileLines(profiles);

        Assert.Equal(2, lines.Count);
        Assert.All(lines, l => Assert.Contains(" — ", l));
        Assert.EndsWith("Campus", lines[0]);
        Assert.EndsWith("Shop", lines[1]);
    }

    [Fact]
    public void TheMessagesNameTheServiceAndTheProfile()
    {
        var school = new AppleOrgProfile("Campus", "SCHOOLAPI.a");

        Assert.Equal("Saved Apple School Manager profile \"Campus\". Refresh Devices to read it.", EnrollmentSettings.Saved(school));
        Assert.Equal("Removed \"Campus\".", EnrollmentSettings.Removed("Campus"));
        Assert.Contains("Apple School Manager", EnrollmentSettings.RemoveQuestion(school));
    }
}
