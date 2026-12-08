using FleetMate.Core.Config;
using FleetMate.Core.Navigation;
using Xunit;

namespace FleetMate.Tests;

public class AppShortcutsTests
{
    [Theory]
    [InlineData("Left", ShortcutModifiers.Alt, "Back")]
    [InlineData("Right", ShortcutModifiers.Alt, "Forward")]
    [InlineData("Tab", ShortcutModifiers.Control, "NextTab")]
    [InlineData("Tab", ShortcutModifiers.Control | ShortcutModifiers.Shift, "PreviousTab")]
    [InlineData("1", ShortcutModifiers.Control | ShortcutModifiers.Alt, "ShowList")]
    [InlineData("2", ShortcutModifiers.Control | ShortcutModifiers.Alt, "ShowBoard")]
    [InlineData("3", ShortcutModifiers.Control | ShortcutModifiers.Alt, "ShowInbox")]
    [InlineData("F", ShortcutModifiers.Control | ShortcutModifiers.Shift, "ToggleFilters")]
    [InlineData("K", ShortcutModifiers.Control | ShortcutModifiers.Shift, "ClearFilters")]
    [InlineData("F5", ShortcutModifiers.None, "Refresh")]
    [InlineData("R", ShortcutModifiers.Control, "Refresh")]
    [InlineData("Plus", ShortcutModifiers.Control, "ZoomIn")]
    [InlineData("Minus", ShortcutModifiers.Control, "ZoomOut")]
    [InlineData("0", ShortcutModifiers.Control, "ActualSize")]
    [InlineData("L", ShortcutModifiers.Control | ShortcutModifiers.Shift, "ActivityLog")]
    [InlineData("Comma", ShortcutModifiers.Control, "Settings")]
    public void MapsMacMenuShortcutsToWindowsKeys(string key, ShortcutModifiers mods, string expected) =>
        Assert.Equal(expected, AppShortcutTable.Resolve(key, mods)?.ToString());

    [Theory]
    [InlineData("K", ShortcutModifiers.Control)]
    [InlineData("1", ShortcutModifiers.Control)]
    [InlineData("T", ShortcutModifiers.Control)]
    [InlineData("Left", ShortcutModifiers.None)]
    [InlineData("L", ShortcutModifiers.Control | ShortcutModifiers.Alt)]
    public void LeavesOtherKeysAlone(string key, ShortcutModifiers mods) =>
        Assert.Null(AppShortcutTable.Resolve(key, mods));

    [Fact]
    public void BackAndForwardRetraceVisits()
    {
        var history = new TabHistory();
        history.Visit("Development", "Devices");
        history.Visit("Devices", "Tickets");

        Assert.Equal("Devices", history.Back("Tickets"));
        Assert.Equal("Development", history.Back("Devices"));
        Assert.Null(history.Back("Development"));
        Assert.Equal("Devices", history.Forward("Development"));
    }

    [Fact]
    public void VisitingClearsForward()
    {
        var history = new TabHistory();
        history.Visit("Development", "Devices");
        history.Back("Devices");
        history.Visit("Development", "Inventory");

        Assert.False(history.CanGoForward);
    }

    // Sub-tabs are places in history too: Back from Commits returns to Pulls
    // in the same tab before it leaves the tab.
    [Fact]
    public void BackRetracesSubTabsWithinATab()
    {
        var history = new TabHistory();
        var repos = new NavigationLocation("Development", "Repos");
        var pulls = new NavigationLocation("Development", "Pulls");
        var commits = new NavigationLocation("Development", "Commits");
        var tickets = new NavigationLocation("Tickets", "Board");
        history.Visit(repos, pulls);
        history.Visit(pulls, commits);
        history.Visit(commits, tickets);

        Assert.Equal(commits, history.Back(tickets));
        Assert.Equal(pulls, history.Back(commits));
        Assert.Equal(repos, history.Back(pulls));
        Assert.False(history.CanGoBack);
        Assert.Equal(pulls, history.Forward(repos));
    }

    [Fact]
    public void ReturningToTheSamePlaceRecordsNothing()
    {
        var history = new TabHistory();
        var place = new NavigationLocation("Projects", "Queries");
        history.Visit(place, place);

        Assert.False(history.CanGoBack);
    }

    [Fact]
    public void ZoomStaysInTheMacRange()
    {
        Assert.Equal(1.6, ZoomScale.Clamp(3));
        Assert.Equal(0.9, ZoomScale.Clamp(0.5));
    }

    // The zoom keys and the Text size slider move in the same 5% steps.
    [Fact]
    public void ZoomStepsMatchTheTextSizeSlider()
    {
        Assert.Equal(0.05, AppTextScale.Step);
        Assert.Equal(1.05, AppTextScale.Clamp(AppTextScale.Default + AppTextScale.Step), 3);
        Assert.Equal(1.6, AppTextScale.Clamp(1.6 + AppTextScale.Step), 3);
        Assert.Equal(0.9, AppTextScale.Clamp(0.9 - AppTextScale.Step), 3);
    }
}
