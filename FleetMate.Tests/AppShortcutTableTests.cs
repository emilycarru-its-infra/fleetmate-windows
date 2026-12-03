using FleetMate.Core.Config;
using FleetMate.Core.Navigation;
using Xunit;

namespace FleetMate.Tests;

public class AppShortcutTableTests
{
    [Theory]
    [InlineData("Left", ShortcutModifiers.Alt, AppShortcut.Back)]
    [InlineData("BrowserForward", ShortcutModifiers.None, AppShortcut.Forward)]
    [InlineData("Tab", ShortcutModifiers.Control, AppShortcut.NextTab)]
    [InlineData("Tab", ShortcutModifiers.Control | ShortcutModifiers.Shift, AppShortcut.PreviousTab)]
    [InlineData("PageUp", ShortcutModifiers.Control, AppShortcut.PreviousTab)]
    [InlineData("F5", ShortcutModifiers.None, AppShortcut.Refresh)]
    [InlineData("R", ShortcutModifiers.Control, AppShortcut.Refresh)]
    [InlineData("Plus", ShortcutModifiers.Control, AppShortcut.ZoomIn)]
    [InlineData("Plus", ShortcutModifiers.Control | ShortcutModifiers.Shift, AppShortcut.ZoomIn)]
    [InlineData("Minus", ShortcutModifiers.Control, AppShortcut.ZoomOut)]
    [InlineData("0", ShortcutModifiers.Control, AppShortcut.ActualSize)]
    [InlineData("Comma", ShortcutModifiers.Control, AppShortcut.Settings)]
    [InlineData("L", ShortcutModifiers.Control | ShortcutModifiers.Shift, AppShortcut.ActivityLog)]
    public void ResolvesNeutralKeyNames(string key, ShortcutModifiers modifiers, AppShortcut expected) =>
        Assert.Equal(expected, AppShortcutTable.Resolve(key, modifiers));

    [Theory]
    [InlineData("K", ShortcutModifiers.Control)]
    [InlineData("1", ShortcutModifiers.Control)]
    [InlineData("Left", ShortcutModifiers.None)]
    [InlineData("L", ShortcutModifiers.Control | ShortcutModifiers.Alt)]
    public void LeavesOtherKeysAlone(string key, ShortcutModifiers modifiers) =>
        Assert.Null(AppShortcutTable.Resolve(key, modifiers));

    [Fact]
    public void NoKeyIsBoundTwice() =>
        Assert.Equal(AppShortcutTable.Bindings.Count,
            AppShortcutTable.Bindings.Select(b => (b.Key, b.Modifiers)).Distinct().Count());

    [Fact]
    public void EveryShortcutHasAKeyAPersonTypes()
    {
        foreach (var shortcut in Enum.GetValues<AppShortcut>())
            Assert.False(string.IsNullOrEmpty(AppShortcutTable.Display(shortcut)), shortcut.ToString());
    }

    [Theory]
    [InlineData(AppShortcut.Back, "Alt+Left")]
    [InlineData(AppShortcut.Refresh, "F5")]
    [InlineData(AppShortcut.ZoomIn, "Ctrl++")]
    [InlineData(AppShortcut.ToggleFilters, "Ctrl+Shift+F")]
    [InlineData(AppShortcut.Settings, "Ctrl+,")]
    public void DisplaysAsATooltipReadsIt(AppShortcut shortcut, string expected) =>
        Assert.Equal(expected, AppShortcutTable.Display(shortcut));

    [Fact]
    public void ZoomStepsStopAtTheRange()
    {
        Assert.Equal(1.05, AppTextScale.ZoomIn(1.0), 3);
        Assert.Equal(0.95, AppTextScale.ZoomOut(1.0), 3);
        Assert.Equal(AppTextScale.Max, AppTextScale.ZoomIn(AppTextScale.Max), 3);
        Assert.Equal(AppTextScale.Min, AppTextScale.ZoomOut(AppTextScale.Min), 3);
    }

    [Fact]
    public void HistoryHoldsFiftyPlaces()
    {
        var history = new TabHistory();
        for (var i = 0; i < 60; i++) history.Visit($"T{i}", $"T{i + 1}");
        var steps = 0;
        var current = new NavigationLocation("T60");
        while (history.Back(current) is { } previous)
        {
            current = previous;
            steps++;
        }
        Assert.Equal(50, steps);
    }
}
