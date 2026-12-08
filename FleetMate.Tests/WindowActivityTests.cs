using FleetMate.Core.Shared;
using Xunit;

namespace FleetMate.Tests;

public sealed class WindowActivityTests
{
    [Fact]
    public void StartsActive()
    {
        var activity = new WindowActivity();
        Assert.True(activity.ShouldRefresh);
    }

    [Theory]
    [InlineData(true, false, false, true)]
    [InlineData(false, false, false, false)]
    [InlineData(true, true, false, false)]
    [InlineData(true, false, true, false)]
    public void RefreshesOnlyWhileInFrontAwakeAndNotMinimized(bool foreground, bool minimized, bool suspended, bool expected)
    {
        var activity = new WindowActivity();
        activity.SetForeground(foreground);
        activity.SetMinimized(minimized);
        activity.SetSuspended(suspended);
        Assert.Equal(expected, activity.ShouldRefresh);
    }

    [Fact]
    public void RaisesChangedOnlyWhenAFlagChanges()
    {
        var activity = new WindowActivity();
        var raised = 0;
        activity.Changed += () => raised++;
        activity.SetForeground(true);
        activity.SetMinimized(false);
        Assert.Equal(0, raised);
        activity.SetMinimized(true);
        activity.SetSuspended(true);
        Assert.Equal(2, raised);
    }
}
