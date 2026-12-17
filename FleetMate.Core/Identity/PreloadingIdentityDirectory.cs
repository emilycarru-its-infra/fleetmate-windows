using FleetMate.Core.Models.Devices;
using FleetMate.Core.Models.Identity;

namespace FleetMate.Core.Identity;

/// <summary>
/// A directory whose device groups can be read at launch and handed to the
/// Identity tab's first load, so opening the tab does not read them again.
/// Only that first load takes the launch read; Refresh and every later load
/// go to the directory. A launch read that failed is not handed on, and a
/// tab that asked before the launch read started means it never starts.
/// Called on the UI thread.
/// </summary>
public sealed class PreloadingIdentityDirectory(IIdentityDirectory inner) : IIdentityDirectory
{
    private Task<IReadOnlyList<EntraGroup>>? _preload;
    private bool _asked;

    /// <summary>Start reading the device groups, unless the tab already has; null when it has.</summary>
    public Task<IReadOnlyList<EntraGroup>>? Preload()
    {
        if (_asked) return null;
        return _preload ??= inner.DeviceGroupsAsync();
    }

    public Task<IReadOnlyList<EntraGroup>> DeviceGroupsAsync()
    {
        _asked = true;
        var preload = _preload;
        _preload = null;
        return preload is { IsFaulted: false, IsCanceled: false } ? preload : inner.DeviceGroupsAsync();
    }

    public Task<IReadOnlyList<IntuneDevice>> GroupDevicesAsync(string groupId) => inner.GroupDevicesAsync(groupId);

    public Task<EntraUser?> UserAsync(string upnOrId) => inner.UserAsync(upnOrId);

    public Task<IReadOnlyList<EntraUser>> SearchUsersAsync(string query) => inner.SearchUsersAsync(query);

    public Task<IReadOnlyList<IntuneDevice>> UserDevicesAsync(string upn) => inner.UserDevicesAsync(upn);

    public Task<IReadOnlyList<EntraGroup>> UserGroupsAsync(string upn) => inner.UserGroupsAsync(upn);

    public Task<bool> SetAccountEnabledAsync(string userId, bool enabled) => inner.SetAccountEnabledAsync(userId, enabled);

    public Task<bool> AddToGroupAsync(string groupNameOrId, string userId) => inner.AddToGroupAsync(groupNameOrId, userId);

    public Task<bool> RemoveFromGroupAsync(string groupId, string userId) => inner.RemoveFromGroupAsync(groupId, userId);

    public Task<GroupActionResult> DeployCimianPushAsync(string groupId) => inner.DeployCimianPushAsync(groupId);
}
