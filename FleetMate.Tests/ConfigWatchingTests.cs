using FleetMate.Core.Config;
using Xunit;

namespace FleetMate.Tests;

/// <summary>Reloading configuration without a restart: the file watcher, and which settings a policy manages.</summary>
public sealed class ConfigWatchingTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "fm-config-" + Guid.NewGuid().ToString("N"));

    public ConfigWatchingTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        if (Directory.Exists(_dir)) Directory.Delete(_dir, recursive: true);
    }

    [Fact]
    public async Task AWriteBurstIsOneCallback()
    {
        var path = Path.Combine(_dir, "config.yaml");
        File.WriteAllText(path, "a: 1");
        var calls = 0;
        var fired = new TaskCompletionSource();
        using var watcher = new ConfigFileWatcher(new[] { path }, () =>
        {
            Interlocked.Increment(ref calls);
            fired.TrySetResult();
        }, TimeSpan.FromMilliseconds(150));

        for (var i = 0; i < 4; i++) File.WriteAllText(path, $"a: {i + 2}");

        await fired.Task.WaitAsync(TimeSpan.FromSeconds(10));
        await Task.Delay(500);
        Assert.Equal(1, calls);
    }

    [Fact]
    public async Task AFileCreatedLaterIsPickedUp()
    {
        var path = Path.Combine(_dir, "config.yaml");
        var fired = new TaskCompletionSource();
        using var watcher = new ConfigFileWatcher(new[] { path }, () => fired.TrySetResult(), TimeSpan.FromMilliseconds(100));

        File.WriteAllText(path, "a: 1");

        await fired.Task.WaitAsync(TimeSpan.FromSeconds(10));
    }

    [Fact]
    public async Task OtherFilesInTheFolderAreIgnored()
    {
        var path = Path.Combine(_dir, "config.yaml");
        var fired = false;
        using var watcher = new ConfigFileWatcher(new[] { path }, () => fired = true, TimeSpan.FromMilliseconds(100));

        File.WriteAllText(Path.Combine(_dir, "notes.txt"), "x");
        await Task.Delay(600);

        Assert.False(fired);
    }

    [Fact]
    public void AFolderThatDoesNotExistIsNotWatched()
    {
        using var watcher = new ConfigFileWatcher(new[] { Path.Combine(_dir, "missing", "config.yaml") }, () => { });

        Assert.Equal(0, watcher.WatchedCount);
    }

    [Fact]
    public async Task ACallbackThatThrowsDoesNotEndWatching()
    {
        var path = Path.Combine(_dir, "config.yaml");
        var calls = 0;
        var second = new TaskCompletionSource();
        using var watcher = new ConfigFileWatcher(new[] { path }, () =>
        {
            if (Interlocked.Increment(ref calls) == 1) throw new InvalidOperationException("bad yaml");
            second.TrySetResult();
        }, TimeSpan.FromMilliseconds(100));

        File.WriteAllText(path, "a: 1");
        await Task.Delay(500);
        File.WriteAllText(path, "a: 2");

        await second.Task.WaitAsync(TimeSpan.FromSeconds(10));
    }

    [Fact]
    public void ThePolicyNamesAFieldAsManaged()
    {
        var managed = ManagedSettings.From(new[] { "TdxBaseUrl", "GraphTenantId", "" });

        Assert.True(managed.IsManaged("TdxBaseUrl"));
        Assert.True(managed.IsManaged("graphtenantid"));
        Assert.False(managed.IsManaged("SnipeUrl"));
    }

    [Theory]
    [InlineData("AgentCommand")]
    [InlineData("AgentAutoStart")]
    [InlineData("AgentKeepClisCurrent")]
    [InlineData("RepoDefaults")]
    public void APolicyDefaultTheOperatorMayChangeIsNotLockedButIsNoted(string name)
    {
        var managed = ManagedSettings.From(new[] { name });

        Assert.False(managed.IsManaged(name));
        Assert.True(managed.HasDefault(name));
    }

    [Fact]
    public void NoPolicyManagesNothing()
    {
        Assert.False(ManagedSettings.None.IsManaged("TdxBaseUrl"));
        Assert.False(ManagedSettings.None.HasDefault("AgentCommand"));
    }
}
