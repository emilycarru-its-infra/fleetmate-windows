using FleetMate.Core.Identity;
using FleetMate.Core.Models.Identity;
using Xunit;

namespace FleetMate.Tests;

/// <summary>
/// The inspector's presentation of an Entra user.
///
/// The enabled badge gets the most attention here because it was wrong in two
/// opposite directions at once: the Mac rendered every user Disabled because
/// the field was never requested, and this codebase hardcoded "● Active" so the
/// badge was decoration rather than data. Both looked fine on screen.
/// </summary>
public class EntraUserBadgeTests
{
    private static EntraUser Vm(bool? accountEnabled) => new()
    {
        Id = "1",
        DisplayName = "Ada Lovelace",
        UserPrincipalName = "ada@example.edu",
        AccountEnabled = accountEnabled,
    };

    private static string BadgeText(EntraUser user) => "● " + EntraUserProfile.StateText(EntraUserProfile.State(user));

    [Fact]
    public void EnabledAccountReadsActive()
    {
        Assert.Equal("● Active", BadgeText(Vm(true)));
    }

    [Fact]
    public void DisabledAccountReadsDisabled()
    {
        Assert.Equal("● Disabled", BadgeText(Vm(false)));
    }

    [Fact]
    public void UnknownIsItsOwnState()
    {
        // Null means "Graph did not tell us", which is a different fact from
        // "the account is disabled". Collapsing them is what let a projection
        // bug masquerade as a tenant full of deactivated users.
        Assert.Equal("● Unknown", BadgeText(Vm(null)));
    }

    [Fact]
    public void EachStateGetsItsOwnColour()
    {
        var enabled = EntraUserProfile.State(Vm(true));
        var disabled = EntraUserProfile.State(Vm(false));
        var unknown = EntraUserProfile.State(Vm(null));

        Assert.NotEqual(enabled, disabled);
        Assert.NotEqual(enabled, unknown);
        Assert.NotEqual(disabled, unknown);
    }
}

public class EntraUserPresentationTests
{
    private static EntraUser Vm(EntraUser user) => user;

    private static EntraUser Full() => new()
    {
        Id = "8f1e2d3c",
        DisplayName = "Ada Lovelace",
        UserPrincipalName = "ada@example.edu",
        Mail = "ada@example.edu",
        GivenName = "Ada",
        Surname = "Lovelace",
        JobTitle = "Systems Analyst",
        Department = "IT Infrastructure",
        CompanyName = "Example University",
        OfficeLocation = "Building A",
        MobilePhone = "+1 555 0100",
        EmployeeId = "E1234",
        UsageLocation = "CA",
        AccountEnabled = true,
        OnPremisesSamAccountName = "alovelace",
        OnPremisesSyncEnabled = true,
    };

    [Theory]
    [InlineData("Ada Lovelace", "AL")]
    [InlineData("ada.lovelace", "AL")]
    [InlineData("Ada", "A")]
    [InlineData("", "?")]
    public void InitialsTakeUpToTwoLetters(string name, string expected)
    {
        Assert.Equal(expected, EntraUserProfile.Initials(name));
    }

    [Fact]
    public void SubtitleJoinsJobTitleAndDepartment()
    {
        Assert.Equal("Systems Analyst · IT Infrastructure", EntraUserProfile.Subtitle(Vm(Full())));
    }

    [Fact]
    public void SubtitleOmitsMissingPartsWithoutStrandedSeparators()
    {
        var user = new EntraUser { DisplayName = "Ada", JobTitle = "Analyst" };
        Assert.Equal("Analyst", EntraUserProfile.Subtitle(Vm(user)));

        var bare = new EntraUser { DisplayName = "Ada" };
        Assert.Equal("", EntraUserProfile.Subtitle(Vm(bare)));
    }

    [Fact]
    public void SectionsMirrorTheAzurePortal()
    {
        // Someone who knows the portal should find the same field in the same
        // place here, so the section names are part of the contract.
        var titles = EntraUserProfile.Sections(Full()).Select(s => s.Title).ToList();

        Assert.Equal(
            new[] { "Identity", "Job information", "Contact information", "Settings", "On-premises" },
            titles);
    }

    [Fact]
    public void EmptySectionsAreHidden()
    {
        // An estate that does not sync from on-premises should not see a panel
        // full of dashes.
        var cloudOnly = new EntraUser
        {
            Id = "1",
            DisplayName = "Ada",
            UserPrincipalName = "ada@example.edu",
        };

        var onPrem = EntraUserProfile.Sections(Vm(cloudOnly)).Single(s => s.Title == "On-premises");
        Assert.False(onPrem.HasValues);

        var identity = EntraUserProfile.Sections(Vm(cloudOnly)).Single(s => s.Title == "Identity");
        Assert.True(identity.HasValues);
    }

    [Fact]
    public void PopulatedSectionsAreVisible()
    {
        Assert.All(EntraUserProfile.Sections(Full()), s => Assert.True(s.HasValues));
    }

    [Fact]
    public void MissingValuesRenderAsAnEmDash()
    {
        // Blank reads as a layout gap; a dash reads as "not set".
        var row = new UserPropertyRow("Employee ID", null);

        Assert.Equal("—", row.DisplayValue);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void WhitespaceCountsAsMissing(string value)
    {
        Assert.Equal("—", new UserPropertyRow("X", value).DisplayValue);
    }

    [Fact]
    public void PresentValuesAreShownVerbatim()
    {
        Assert.Equal("E1234", new UserPropertyRow("Employee ID", "E1234").DisplayValue);
    }

    [Fact]
    public void IdentitySectionCarriesTheObjectId()
    {
        // The object ID is what you need to file a ticket about a user, so it
        // has to be visible rather than implied.
        var identity = EntraUserProfile.Sections(Full()).Single(s => s.Title == "Identity");

        Assert.Contains(identity.Rows, r => r.Label == "Object ID" && r.Value == "8f1e2d3c");
    }

    [Fact]
    public void SettingsSectionReportsTheEnabledFlag()
    {
        var settings = EntraUserProfile.Sections(Full()).Single(s => s.Title == "Settings");

        Assert.Contains(settings.Rows, r => r.Label == "Account enabled" && r.Value == "True");
    }
}
