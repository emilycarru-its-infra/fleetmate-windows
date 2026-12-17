using FleetMate.Core.Development;
using FleetMate.Core.Models.Reporting;
using FleetMate.Core.Reporting;
using Xunit;

namespace FleetMate.Tests;

public class ReportingPresentationTests
{
    private static readonly DateTime Now = new(2026, 12, 1, 12, 0, 0, DateTimeKind.Utc);

    private static Device Make(string name, string serial, double? hoursAgo = 1, string os = "Windows 11 Enterprise 24H2") => new()
    {
        DeviceName = name, SerialNumber = serial, OsVersion = os,
        LastSeen = hoursAgo is { } h ? Now.AddHours(-h) : null,
    };

    [Theory]
    [InlineData(null, false)]
    [InlineData("", false)]
    [InlineData("https://reports.example.edu", false)]
    [InlineData("https://reports.contoso.net", true)]
    public void PlaceholderAddressesAreNotUsable(string? url, bool usable) =>
        Assert.Equal(usable, ReportingSetup.IsUsableUrl(url));

    [Fact]
    public void FilterMatchesEveryWordAndPutsTheLatestFirst()
    {
        var devices = new[] { Make("Lab 1", "A1", 50), Make("Lab 2", "B2", 2), Make("Desk", "C3", null) };
        Assert.Equal(new[] { "B2", "A1" }, ReportingDevices.Filter(devices, "lab windows").Select(d => d.SerialNumber));
        Assert.Equal(new[] { "B2", "A1", "C3" }, ReportingDevices.Filter(devices, " ").Select(d => d.SerialNumber));
    }

    [Fact]
    public void BestMatchPrefersAnExactSerialOverAnEarlierPartialOne()
    {
        var devices = new[] { Make("SN1 spare", "SN12", 1), Make("Other", "SN1", 90) };
        Assert.Equal("SN1", ReportingDevices.BestMatch(devices, "sn1")?.SerialNumber);
        Assert.Null(ReportingDevices.BestMatch(devices, "nothing"));
    }

    [Theory]
    [InlineData(0.001, "just now")]
    [InlineData(0.5, "30 min ago")]
    [InlineData(1, "1 hour ago")]
    [InlineData(49, "2 days ago")]
    public void LastSeenReadsAsAnAge(double hours, string text) =>
        Assert.Equal(text, ReportingDevices.LastSeenText(Now.AddHours(-hours), Now));

    [Fact]
    public void NeverSeenAndOverThirtyDaysAreStale()
    {
        Assert.Equal("Never", ReportingDevices.LastSeenText(null, Now));
        Assert.True(ReportingDevices.IsStale(Make("a", "a", null), Now));
        Assert.True(ReportingDevices.IsStale(Make("a", "a", 31 * 24), Now));
        Assert.False(ReportingDevices.IsStale(Make("a", "a", 29 * 24), Now));
    }

    [Fact]
    public void ReportLinkEscapesTheSerialAndNamesTheTab()
    {
        Assert.Equal("reportmate://device/A%2FB%20C", ReportingDevices.ReportLink(" A/B C "));
        Assert.Equal("reportmate://device/S1?tab=installs", ReportingDevices.ReportLink("S1", "installs"));
    }

    [Fact]
    public void GraphsCountEveryDeviceOnceByRecencyAndFamily()
    {
        var devices = new[] { Make("a", "1", 2), Make("b", "2", 100), Make("c", "3", 24 * 60, "macOS 15.1.1"), Make("d", "4", null, "") };
        Assert.Equal(4, ReportingGraphCards.Recency(devices, Now).Sum(s => s.Value));
        Assert.Equal("Windows 11", ReportingGraphCards.OsFamily("Windows 11 Enterprise 24H2"));
        Assert.Equal("macOS 15", ReportingGraphCards.OsFamily("macOS 15.1.1"));
        Assert.Equal(GraphCardBody.Loading, ReportingGraphCards.Build(Array.Empty<Device>(), loading: true, Now)[1].Body);
        Assert.Equal(GraphCardBody.Empty, ReportingGraphCards.Build(Array.Empty<Device>(), loading: false, Now)[1].Body);
    }
}
