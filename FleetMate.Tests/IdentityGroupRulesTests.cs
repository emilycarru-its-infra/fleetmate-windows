using FleetMate.Core.Identity;
using FleetMate.Core.Models.Devices;
using FleetMate.Core.Models.Identity;
using Xunit;

namespace FleetMate.Tests;

/// <summary>How the Identity tab shows device groups, as on FleetMate for Mac. Synthetic values only.</summary>
public class IdentityGroupRulesTests
{
    private static readonly EntraGroup Lab = new() { DisplayName = "Devices-Lab-North", SecurityEnabled = true };
    private static readonly IntuneDevice[] Members =
    {
        new() { DeviceName = "LAB-01", OperatingSystem = "Windows" },
        new() { DeviceName = "LAB-02", OperatingSystem = "macOS" },
    };

    [Fact]
    public void ADeviceNameFindsTheGroupsItIsIn()
    {
        Assert.True(IdentitySearch.GroupMatches(Lab, "lab-02", Members));
        Assert.False(IdentitySearch.GroupMatches(Lab, "lab-02"));
        Assert.False(IdentitySearch.GroupMatches(Lab, "studio", Members));
    }

    [Fact]
    public void FilteringNarrowsMembersUnlessTheGroupMatchedByName()
    {
        Assert.Equal(new[] { "LAB-02" }, IdentitySearch.VisibleMembers(Members, "02").Select(d => d.DeviceName));
        Assert.Equal(2, IdentitySearch.VisibleMembers(Members, "north").Count);
        Assert.Equal(2, IdentitySearch.VisibleMembers(Members, null).Count);
    }

    [Fact]
    public void BadgesNameTheGroupKinds()
    {
        var group = new EntraGroup { SecurityEnabled = true, MailEnabled = true, GroupTypes = new() { "Unified", "DynamicMembership" } };
        Assert.Equal(new[] { "Security", "Mail", "M365", "Dynamic" }, IdentitySearch.Badges(group));
        Assert.Empty(IdentitySearch.Badges(new EntraGroup()));
    }

    [Theory]
    [InlineData("Windows", "Windows")]
    [InlineData("macOS", "macOS")]
    [InlineData("iPadOS", "Mobile")]
    [InlineData("Android", "Mobile")]
    [InlineData(null, "Other")]
    public void DevicesGroupByPlatformForTheirIcon(string? os, string platform) =>
        Assert.Equal(platform, IdentitySearch.Platform(os));

    [Fact]
    public void TheCountSaysHowManyShow()
    {
        Assert.Equal("12 groups", IdentitySearch.CountText(12, 12));
        Assert.Equal("1 group", IdentitySearch.CountText(1, 1));
        Assert.Equal("3 of 12", IdentitySearch.CountText(3, 12));
    }
}

/// <summary>The group menu's Add Member and Deploy: wording and the body sent to Graph. Synthetic values only.</summary>
public class IdentityGroupActionTests
{
    [Fact]
    public void ConfirmationsNameTheGroupAndWhatWillHappen()
    {
        Assert.Equal("Enter the object id of the user or device to add to Devices-Lab-North.", IdentityGroupActions.AddMemberPrompt("Devices-Lab-North"));
        Assert.Equal(
            "Deploy the Cimian push-trigger proactive remediation to Devices-Lab-North? Targeted Windows devices will run a managed software update.",
            IdentityGroupActions.DeployPrompt("Devices-Lab-North"));
        Assert.Contains("this group", IdentityGroupActions.DeployPrompt(""));
    }

    [Theory]
    [InlineData("  00000000-0000-0000-0000-000000000001 ", "00000000-0000-0000-0000-000000000001")]
    [InlineData("", null)]
    [InlineData("not-an-id", null)]
    [InlineData("../groups", null)]
    [InlineData(null, null)]
    public void OnlyAnObjectIdIsAccepted(string? text, string? expected) =>
        Assert.Equal(expected, IdentityGroupActions.ParseObjectId(text));

    [Fact]
    public void TheAssignmentCarriesTheODataTypesGraphRequires()
    {
        var json = System.Text.Json.JsonSerializer.Serialize(
            FleetMate.Core.Services.GraphService.RemediationAssignmentPayload("g1", new DateTime(2026, 1, 2, 3, 4, 5, DateTimeKind.Utc)));
        Assert.Contains("\"@odata.type\":\"#microsoft.graph.groupAssignmentTarget\"", json);
        Assert.Contains("\"@odata.type\":\"#microsoft.graph.deviceHealthScriptRunOnceSchedule\"", json);
        Assert.Contains("\"groupId\":\"g1\"", json);
        Assert.Contains("\"date\":\"2026-01-02\"", json);
        Assert.DoesNotContain("OdataType", json);
    }
}
