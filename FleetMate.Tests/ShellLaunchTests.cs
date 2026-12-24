using FleetMate.Core.Config;
using FleetMate.Core.Identity;
using FleetMate.Core.Models.Devices;
using FleetMate.Core.Models.Identity;
using FleetMate.Core.Shared;
using Xunit;

namespace FleetMate.Tests;

/// <summary>
/// What the WinUI shell does at launch that the earlier WPF app did: the window's
/// opening and smallest sizes, the background preload, the device groups it
/// hands to the Identity tab, and the old zoom carried into the text size.
/// </summary>
public class ShellLaunchTests
{
    private static readonly PixelSize LargeScreen = new(3840, 2100);

    [Fact]
    public void The_window_opens_at_its_usual_size_scaled_to_the_monitor()
    {
        Assert.Equal(new PixelSize(1600, 1000), WindowSizing.Opening(1.0, LargeScreen));
        Assert.Equal(new PixelSize(2400, 1500), WindowSizing.Opening(1.5, LargeScreen));
    }

    [Fact]
    public void The_window_never_opens_larger_than_the_work_area()
    {
        var laptop = new PixelSize(1366, 728);
        Assert.Equal(new PixelSize(1366, 728), WindowSizing.Opening(1.0, laptop));
    }

    [Fact]
    public void The_minimum_sits_under_the_narrowest_capture()
    {
        var min = WindowSizing.Minimum(1.0, LargeScreen);
        Assert.Equal(new PixelSize(900, 600), min);
        Assert.True(min.Width <= 960 && min.Height <= 720);
        Assert.Equal(new PixelSize(1350, 900), WindowSizing.Minimum(1.5, LargeScreen));
    }

    [Fact]
    public void A_work_area_smaller_than_the_minimum_wins()
    {
        Assert.Equal(new PixelSize(800, 560), WindowSizing.Minimum(1.0, new PixelSize(800, 560)));
        // An unknown work area or scale falls back to the plain minimum.
        Assert.Equal(new PixelSize(900, 600), WindowSizing.Minimum(double.NaN, new PixelSize(0, 0)));
    }

    [Fact]
    public void A_demo_preloads_nothing() =>
        Assert.Equal(LaunchPreloadPlan.None, LaunchPreload.For(AppTabs.Order, demo: true));

    [Fact]
    public void Only_visible_modules_are_preloaded()
    {
        Assert.Equal(new LaunchPreloadPlan(true, true, true), LaunchPreload.For(AppTabs.Order, demo: false));
        Assert.Equal(new LaunchPreloadPlan(true, false, false), LaunchPreload.For(new[] { "Devices", "Tickets" }, demo: false));
        Assert.Equal(LaunchPreloadPlan.None, LaunchPreload.For(new[] { "Tickets" }, demo: false));
    }

    [Fact]
    public async Task The_tabs_first_load_takes_the_launch_read()
    {
        var directory = new CountingDirectory();
        var preloading = new PreloadingIdentityDirectory(directory);
        var launch = preloading.Preload();
        Assert.NotNull(launch);
        Assert.Same(await launch!, await preloading.DeviceGroupsAsync());
        Assert.Equal(1, directory.GroupReads);

        // Refresh reads again.
        await preloading.DeviceGroupsAsync();
        Assert.Equal(2, directory.GroupReads);
    }

    [Fact]
    public async Task A_tab_that_asked_first_means_no_launch_read()
    {
        var directory = new CountingDirectory();
        var preloading = new PreloadingIdentityDirectory(directory);
        await preloading.DeviceGroupsAsync();
        Assert.Null(preloading.Preload());
        Assert.Equal(1, directory.GroupReads);
    }

    [Fact]
    public async Task A_failed_launch_read_is_not_handed_on()
    {
        var directory = new CountingDirectory { FailNext = true };
        var preloading = new PreloadingIdentityDirectory(directory);
        await Assert.ThrowsAsync<InvalidOperationException>(() => preloading.Preload()!);
        var groups = await preloading.DeviceGroupsAsync();
        Assert.Single(groups);
        Assert.Equal(2, directory.GroupReads);
    }

    [Fact]
    public void An_old_zoom_carries_over_once()
    {
        Assert.Equal(1.25, ZoomScale.CarryOver(hasTextScale: false, () => 1.25));
        Assert.Null(ZoomScale.CarryOver(hasTextScale: true, () => 1.25));
        Assert.Null(ZoomScale.CarryOver(hasTextScale: false, () => ZoomScale.Default));
    }

    [Fact]
    public void A_text_size_already_set_does_not_read_the_old_file()
    {
        var read = false;
        ZoomScale.CarryOver(hasTextScale: true, () => { read = true; return 1.3; });
        Assert.False(read);
    }

    private sealed class CountingDirectory : IIdentityDirectory
    {
        public int GroupReads;
        public bool FailNext;

        public async Task<IReadOnlyList<EntraGroup>> DeviceGroupsAsync()
        {
            GroupReads++;
            await Task.Yield();
            if (FailNext)
            {
                FailNext = false;
                throw new InvalidOperationException("DEMO failure");
            }
            return new List<EntraGroup> { new() { Id = "demo-group", DisplayName = "Devices-DEMO" } };
        }

        public Task<IReadOnlyList<IntuneDevice>> GroupDevicesAsync(string groupId) => throw new NotSupportedException();
        public Task<EntraUser?> UserAsync(string upnOrId) => throw new NotSupportedException();
        public Task<IReadOnlyList<EntraUser>> SearchUsersAsync(string query) => throw new NotSupportedException();
        public Task<IReadOnlyList<IntuneDevice>> UserDevicesAsync(string upn) => throw new NotSupportedException();
        public Task<IReadOnlyList<EntraGroup>> UserGroupsAsync(string upn) => throw new NotSupportedException();
        public Task<bool> SetAccountEnabledAsync(string userId, bool enabled) => throw new NotSupportedException();
        public Task<bool> AddToGroupAsync(string groupNameOrId, string userId) => throw new NotSupportedException();
        public Task<bool> RemoveFromGroupAsync(string groupId, string userId) => throw new NotSupportedException();
        public Task<GroupActionResult> DeployCimianPushAsync(string groupId) => throw new NotSupportedException();
    }
}
