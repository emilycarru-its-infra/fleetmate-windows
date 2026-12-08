namespace FleetMate.Core.Config;

/// <summary>
/// Calls <paramref name="onChanged"/> once after the configuration files
/// (<see cref="FleetMateConfig.ConfigFilePaths"/>) are written, created or
/// removed, so a running app can load them again without a restart. Editors
/// write a file as several events, so changes are held back for
/// <paramref name="delay"/> and arrive as one. The callback runs on a
/// thread-pool thread.
/// </summary>
public sealed class ConfigFileWatcher : IDisposable
{
    private readonly List<FileSystemWatcher> _watchers = new();
    private readonly Action _onChanged;
    private readonly TimeSpan _delay;
    private readonly Timer _timer;
    private bool _disposed;

    public ConfigFileWatcher(IEnumerable<string> paths, Action onChanged, TimeSpan? delay = null)
    {
        _onChanged = onChanged;
        _delay = delay ?? TimeSpan.FromMilliseconds(750);
        _timer = new Timer(_ => Fire(), null, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
        foreach (var path in paths.Where(p => !string.IsNullOrWhiteSpace(p)))
        {
            var directory = Path.GetDirectoryName(path);
            // A folder that does not exist has no file to watch; the file's
            // first write there is picked up at the next launch.
            if (string.IsNullOrEmpty(directory) || !Directory.Exists(directory)) continue;
            try
            {
                var watcher = new FileSystemWatcher(directory, Path.GetFileName(path))
                {
                    NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.FileName | NotifyFilters.Size | NotifyFilters.CreationTime,
                };
                watcher.Changed += OnEvent;
                watcher.Created += OnEvent;
                watcher.Deleted += OnEvent;
                watcher.Renamed += OnEvent;
                watcher.EnableRaisingEvents = true;
                _watchers.Add(watcher);
            }
            catch (Exception ex) when (ex is ArgumentException or IOException or UnauthorizedAccessException)
            {
                Serilog.Log.Debug(ex, "[config] Could not watch {Path}", path);
            }
        }
    }

    /// <summary>The number of files being watched.</summary>
    public int WatchedCount => _watchers.Count;

    private void OnEvent(object sender, FileSystemEventArgs e)
    {
        if (_disposed) return;
        // Each event restarts the wait, so a burst ends in one call.
        try { _timer.Change(_delay, Timeout.InfiniteTimeSpan); }
        catch (ObjectDisposedException) { /* shutting down */ }
    }

    private void Fire()
    {
        if (_disposed) return;
        try { _onChanged(); }
        catch (Exception ex) { Serilog.Log.Warning(ex, "[config] Reloading the configuration failed"); }
    }

    public void Dispose()
    {
        _disposed = true;
        foreach (var watcher in _watchers) watcher.Dispose();
        _watchers.Clear();
        _timer.Dispose();
    }
}
