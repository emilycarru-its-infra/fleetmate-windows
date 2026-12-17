namespace FleetMate.Core.Services.Agents;

/// <summary>
/// The folders whose agent sessions belong to this app: the registry's
/// repositories with their worktrees, and its plain folders on their own.
///
/// A repository counts with its worktrees (<c>.worktrees/&lt;name&gt;</c> and
/// <c>.claude/worktrees/&lt;name&gt;</c>), never with every folder beneath it. A plain
/// folder, such as the root that holds many repositories, counts only as
/// itself, or it would claim every session started below it.
/// </summary>
public sealed class LaneScope
{
    /// <summary>One folder of the scope.</summary>
    /// <param name="IsFolder">A directory that is not a repository: it matches only itself.</param>
    /// <param name="Host">The machine the lane runs on; null is this one.</param>
    public sealed record Entry(string Path, bool IsFolder = false, string? Host = null);

    public static readonly IReadOnlyList<string> WorktreeFolders = new[] { ".worktrees", ".claude/worktrees" };

    private readonly HashSet<string> _repositories = new(StringComparer.Ordinal);
    private readonly HashSet<string> _folders = new(StringComparer.Ordinal);
    private readonly Dictionary<string, HashSet<string>> _remoteRepositories = new(StringComparer.Ordinal);
    private readonly Dictionary<string, HashSet<string>> _remoteFolders = new(StringComparer.Ordinal);
    private readonly string? _thisHost;

    public LaneScope() { }

    /// <param name="thisHost">The name this PC goes by in the registry: an entry on it counts the same as one
    /// with no host. An entry on another host counts only for sessions reported from there.</param>
    public LaneScope(IEnumerable<Entry> entries, string? thisHost, string? home = null)
    {
        _thisHost = thisHost;
        foreach (var entry in entries)
        {
            var path = Normalized(entry.Path, home);
            if (path.Length == 0) continue;
            if (entry.Host is { } host && host != thisHost)
            {
                var into = entry.IsFolder ? _remoteFolders : _remoteRepositories;
                if (!into.TryGetValue(host, out var set)) into[host] = set = new(StringComparer.Ordinal);
                set.Add(path);
            }
            else (entry.IsFolder ? _folders : _repositories).Add(path);
        }
    }

    /// <summary>The scope of a resolved registry list.</summary>
    public static LaneScope From(IEnumerable<AgentRepoEntry> repos, string? thisHost, string? home = null) =>
        new(repos.Select(r => new Entry(r.Path, r.IsFolder, r.Host)), thisHost, home);

    public bool Contains(string? directory, string? host = null, string? home = null)
    {
        if (string.IsNullOrEmpty(directory)) return false;
        var path = Normalized(directory, home);
        if (path.Length == 0) return false;
        if (host != null && host != _thisHost)
        {
            _remoteRepositories.TryGetValue(host, out var repos);
            _remoteFolders.TryGetValue(host, out var folders);
            return (repos?.Contains(path) ?? false) || (repos?.Any(r => IsWorktree(path, r)) ?? false)
                || (folders?.Contains(path) ?? false);
        }
        if (_folders.Contains(path) || _repositories.Contains(path)) return true;
        return _repositories.Any(r => IsWorktree(path, r));
    }

    /// <summary>Whether <paramref name="path"/> is a worktree folder directly under <paramref name="repository"/>; both are normalized.</summary>
    public static bool IsWorktree(string path, string repository) =>
        WorktreeFolders.Any(folder =>
        {
            var parent = (repository == "/" ? "" : repository) + "/" + folder + "/";
            return path.StartsWith(parent, StringComparison.Ordinal) && path.Length > parent.Length;
        });

    /// <summary>
    /// <c>~</c> expanded to <paramref name="home"/> (the Windows profile folder by default),
    /// both slash styles read as <c>/</c>, <c>.</c> and <c>..</c> resolved, no trailing slash, lower case as
    /// Windows and the default Mac volume compare names. Done on the text alone, so a path that belongs
    /// to another host is never looked up here.
    /// </summary>
    public static string Normalized(string path, string? home = null)
    {
        var trimmed = path.Trim();
        if (trimmed.Length == 0) return "";
        if (trimmed == "~" || trimmed.StartsWith("~/") || trimmed.StartsWith("~\\"))
            trimmed = (home ?? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile)) + trimmed[1..];
        var rooted = trimmed.StartsWith('/') || trimmed.StartsWith('\\');
        var kept = new List<string>();
        foreach (var part in trimmed.Replace('\\', '/').Split('/'))
        {
            if (part.Length == 0 || part == ".") continue;
            if (part == "..") { if (kept.Count > 0) kept.RemoveAt(kept.Count - 1); continue; }
            kept.Add(part);
        }
        var joined = string.Join('/', kept);
        return ((rooted ? "/" : "") + joined).ToLowerInvariant();
    }
}
