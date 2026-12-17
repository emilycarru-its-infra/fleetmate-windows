using FleetMate.Core.Config;
using FleetMate.Core.Models;
using Xunit;

namespace FleetMate.Tests;

public class AppEditionTests
{
    [Fact]
    public void MissingOrUnknownMetadataIsFleetMate()
    {
        Assert.Same(AppEdition.FleetMate, AppEdition.FromMetadata(null));
        Assert.Same(AppEdition.FleetMate, AppEdition.FromMetadata("Something"));
        Assert.Same(AppEdition.TicketsMate, AppEdition.FromMetadata("TicketsMate"));
        Assert.Same(AppEdition.TicketsMate, AppEdition.FromMetadata("ticketsmate"));
    }

    [Fact]
    public void TheTestHostIsFleetMate()
    {
        // The test host carries no edition metadata, like the CLI.
        Assert.Same(AppEdition.FleetMate, AppEdition.Current);
        Assert.True(AppEdition.Current.OperatorChoosesTabs);
    }

    [Fact]
    public void FleetMateKeepsItsSettingsLocations()
    {
        Assert.Equal(@"SOFTWARE\FleetMate", AppEdition.FleetMate.UserRegistryPath);
        Assert.Equal(@"SOFTWARE\Policies\FleetMate", AppEdition.FleetMate.PolicyRegistryPath);
        Assert.EndsWith(".fleetmate", AppEdition.FleetMate.UserDirectory);
    }

    [Fact]
    public void TicketsMateKeepsSettingsOfItsOwn()
    {
        Assert.True(AppEdition.TicketsMate.HasSingleTab);
        Assert.Equal(@"SOFTWARE\TicketsMate", AppEdition.TicketsMate.UserRegistryPath);
        Assert.Equal(@"SOFTWARE\Policies\TicketsMate", AppEdition.TicketsMate.PolicyRegistryPath);
        Assert.EndsWith(".ticketsmate", AppEdition.TicketsMate.UserDirectory);
        Assert.EndsWith("TicketsMate", AppEdition.TicketsMate.LocalAppDataDirectory);
    }

    [Fact]
    public void TicketsMateLogsApartFromFleetMate()
    {
        Assert.Equal(Path.Combine(AppEdition.TicketsMate.LocalAppDataDirectory, "Logs"), AppEdition.TicketsMate.LogDirectory);
        Assert.EndsWith(Path.Combine("TicketsMate", "Logs"), AppEdition.TicketsMate.LogDirectory);
        Assert.Equal(AppEdition.FleetMate.UserDirectory, AppEdition.FleetMate.LogDirectory);
    }

    [Fact]
    public void TicketsMateCarriesTheTicketsTabAlone()
    {
        Assert.Equal(new[] { "Tickets" }, AppEdition.TicketsMate.TabsIn(AppTabs.Order.ToArray()));
        Assert.Equal(AppTabs.Order.ToArray(), AppEdition.FleetMate.TabsIn(AppTabs.Order.ToArray()));
    }

    // The two editions as they were before the definition became data: every
    // value below was read from the code that computed it.

    [Fact]
    public void FleetMateDefinitionIsUnchanged()
    {
        var e = AppEdition.FleetMate;
        Assert.Equal("FleetMate", e.Name);
        Assert.Equal("fleetmate", e.LinkScheme);
        Assert.Equal("FleetMate.ico", e.IconFile);
        Assert.Equal("Unified fleet management for Windows", e.Tagline);
        Assert.Equal("fleetmate-inbox.exe", e.InboxHelperExecutable);
        Assert.Equal(@"C:\ProgramData\Cimian\fleetmate.yaml", e.MachineConfigPath);
        Assert.Equal("Development", e.LaunchTab);
        Assert.True(e.OperatorChoosesTabs);
        Assert.False(e.HasSingleTab);
        Assert.True(e.HasAgentTerminal);
        Assert.True(e.ListsEverySignIn);
        Assert.True(e.ProbesCliAccounts);
        Assert.False(e.TicketsBadgesDefault);
        Assert.Null(e.Modules);
        Assert.Null(e.SetupSteps);
        Assert.Equal(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "FleetMate"), e.LocalAppDataDirectory);
        Assert.Equal(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".fleetmate"), e.UserDirectory);
        foreach (var tab in AppTabs.Order.ToArray()) Assert.True(e.HasTab(tab));
        foreach (var module in AppModules.All) Assert.True(e.KeepsModule(module.Tag));
        foreach (var section in SettingsSection.Optional) Assert.True(e.HasSettingsSection(section));
    }

    [Fact]
    public void TicketsMateDefinitionIsUnchanged()
    {
        var e = AppEdition.TicketsMate;
        Assert.Equal("TicketsMate", e.Name);
        Assert.Equal("ticketsmate", e.LinkScheme);
        Assert.Equal("TicketsMate.ico", e.IconFile);
        Assert.Equal("Service desk tickets for Windows", e.Tagline);
        Assert.Equal("TicketsMate-inbox.exe", e.InboxHelperExecutable);
        Assert.Null(e.MachineConfigPath);
        Assert.Equal("Tickets", e.LaunchTab);
        Assert.False(e.OperatorChoosesTabs);
        Assert.True(e.HasSingleTab);
        Assert.False(e.HasAgentTerminal);
        Assert.False(e.ListsEverySignIn);
        Assert.False(e.ProbesCliAccounts);
        Assert.True(e.TicketsBadgesDefault);
        Assert.Equal(new[] { "Tickets" }, e.Modules);
        Assert.Equal(new[] { "Welcome", "Connections", "Summary" }, e.SetupSteps);
        Assert.Equal(new[] { AuthSystemId.Tdx }, e.SignInSystems);
        Assert.Equal(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".ticketsmate"), e.UserDirectory);
        Assert.Equal(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "TicketsMate"), e.LocalAppDataDirectory);
        foreach (var tab in AppTabs.Order.ToArray()) Assert.Equal(tab == "Tickets", e.HasTab(tab));
        foreach (var module in AppModules.All) Assert.Equal(module.Tag == "Tickets", e.KeepsModule(module.Tag));
        foreach (var section in SettingsSection.Optional) Assert.False(e.HasSettingsSection(section));
        foreach (var section in new[] { "General", "Authentication", "Connections", "Appearance", "About" })
            Assert.True(e.HasSettingsSection(section));
    }

    [Fact]
    public void WelcomeTextIsUnchanged()
    {
        Assert.StartsWith("FleetMate brings devices, inventory, projects, tickets and reporting together.", AppEdition.FleetMate.WelcomeBody);
        Assert.Equal("FleetMate never stores a password or client secret. Services sign in with your Windows account, az or gh.", AppEdition.FleetMate.WelcomeNote);
        Assert.Equal("TicketsMate is your TeamDynamix service desk. This takes a minute: point it at your TeamDynamix site.", AppEdition.TicketsMate.WelcomeBody);
        Assert.Equal("TicketsMate never stores a password. It signs in with your Windows account.", AppEdition.TicketsMate.WelcomeNote);
    }

    [Fact]
    public void FixedTabsAndModulesAreDecidedByTheEdition()
    {
        var none = new HashSet<string>();
        Assert.Equal(new[] { "Tickets" }, AppTabs.Visible(AppEdition.TicketsMate, new HashSet<string> { "Tickets" }.Concat(AppTabs.Order.ToArray()).ToHashSet()));
        Assert.Equal(AppTabs.Order.ToArray(), AppTabs.Visible(AppEdition.FleetMate, none));
        Assert.Equal("Development", AppTabs.LaunchTab(AppEdition.FleetMate));
        Assert.Equal("Tickets", AppTabs.LaunchTab(AppEdition.TicketsMate));
        var hidden = AppEdition.TicketsMate.EffectiveHidden(none);
        Assert.DoesNotContain("Tickets", hidden);
        Assert.Equal(AppModules.All.Count - 1, hidden.Count);
        Assert.Same(none, AppEdition.FleetMate.EffectiveHidden(none));
    }

    [Fact]
    public void EditionsAreFoundByNameAndEachNameIsUnique()
    {
        foreach (var e in AppEdition.All) Assert.Same(e, AppEdition.FromMetadata(e.Name));
        Assert.Equal(AppEdition.All.Count, AppEdition.All.Select(e => e.Name.ToLowerInvariant()).Distinct().Count());
        Assert.Equal(AppEdition.All.Count, AppEdition.All.Select(e => e.LinkScheme).Distinct().Count());
        Assert.Equal(AppEdition.All.Count, AppEdition.All.Select(e => e.UserFolderName).Distinct().Count());
        var helpers = AppEdition.All.Select(e => e.InboxHelperExecutable).OfType<string>().ToList();
        Assert.Equal(helpers.Count, helpers.Distinct().Count());
        Assert.Same(AppEdition.FleetMate, AppEdition.All[0]);
    }

    [Fact]
    public void PeersSharingTheTeamDynamixSessionAreTheOtherEditions()
    {
        Assert.Equal(new[] { AppEdition.TicketsMate }, AppEdition.FleetMate.TdxPeers);
        Assert.Equal(new[] { AppEdition.FleetMate }, AppEdition.TicketsMate.TdxPeers);
        foreach (var e in AppEdition.All) Assert.DoesNotContain(e, e.TdxPeers);
    }
}
