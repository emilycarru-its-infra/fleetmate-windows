namespace FleetMate.Core.Services.Agents;

/// <summary>
/// What the policy needs from configuration. Nothing here has a built-in value: the zone name, the
/// work folders and the denied folders all come from the app's own settings.
/// </summary>
/// <param name="WorkZone">The registry's <c>app.zone</c> for work repositories; a registry of another zone is ignored.</param>
/// <param name="WorkRoots">Folders always allowed, with everything inside them.</param>
/// <param name="DeniedFolders">Folders where no other agent may start, whatever the registry offers.</param>
public sealed record AgentFolderPolicyOptions(
    string WorkZone, IReadOnlyList<string> WorkRoots, IReadOnlyList<string> DeniedFolders);

/// <summary>
/// Where the app lets an agent other than its default start: work folders only, because each
/// agent's account may see only work.
///
/// A folder is allowed when it is a work root or inside one, or inside a repository the registry
/// offers to agent sessions, and only when the registry is schema 1 and belongs to the work zone.
/// It is never allowed inside, or above, a denied folder: those configured, and the registry's
/// repositories hidden from agents. Every path is canonicalized (links, <c>~</c>, <c>.</c> and
/// <c>..</c> resolved) and compared by whole path components, folding case on Windows. A folder
/// that cannot be canonicalized is denied.
/// </summary>
public static class AgentFolderPolicy
{
    /// <summary>What a work-zone registry says about agents.</summary>
    public sealed record WorkRegistry(IReadOnlyList<string> AgentRepos, IReadOnlyList<string> HiddenRepos)
    {
        public WorkRegistry(IReadOnlyList<string> agentRepos) : this(agentRepos, Array.Empty<string>()) { }
    }

    /// <summary>The registry's repositories as folders on this PC, or null unless it is in <paramref name="workZone"/>.</summary>
    public static WorkRegistry? WorkRegistryFrom(AgentRepoList? list, string workZone) =>
        list != null && string.Equals(list.Zone, workZone, StringComparison.OrdinalIgnoreCase)
            ? new WorkRegistry(list.Repos.Select(r => r.Path).ToList(), list.HiddenPaths)
            : null;

    public static bool Allows(string folder, string home, WorkRegistry? registry, AgentFolderPolicyOptions options, bool? foldsCase = null)
    {
        var fold = foldsCase ?? !OperatingSystem.IsLinux();
        if (Canonical(folder, home) is not { } path) return false;
        var denied = options.DeniedFolders.Concat(registry?.HiddenRepos ?? Array.Empty<string>());
        foreach (var root in denied)
        {
            // A denied root that does not exist still denies by its plain resolved path.
            var components = Canonical(root, home) ?? Plain(root, home);
            if (components.Count == 0) continue;
            if (IsWithin(path, components, fold) || IsWithin(components, path, fold)) return false;
        }
        return options.WorkRoots.Concat(registry?.AgentRepos ?? Array.Empty<string>())
            .Any(root => Canonical(root, home) is { } c && IsWithin(path, c, fold));
    }

    /// <summary>Whether <paramref name="path"/> is <paramref name="root"/> or inside it, by whole components.</summary>
    internal static bool IsWithin(IReadOnlyList<string> path, IReadOnlyList<string> root, bool foldsCase)
    {
        if (root.Count == 0 || path.Count < root.Count) return false;
        var comparison = foldsCase ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        return !root.Where((part, i) => !string.Equals(path[i], part, comparison)).Any();
    }

    /// <summary>The components of an existing folder with every link followed; null when it does not exist or cannot be resolved.</summary>
    internal static IReadOnlyList<string>? Canonical(string path, string home)
    {
        try
        {
            var full = Path.GetFullPath(Expand(path, home));
            if (!Directory.Exists(full) && !File.Exists(full)) return null;
            return Components(ResolveLinks(full));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return null;
        }
    }

    internal static IReadOnlyList<string> Plain(string path, string home)
    {
        try { return Components(ResolveLinks(Path.GetFullPath(Expand(path, home)))); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return Array.Empty<string>();
        }
    }

    /// <summary>Follow every link on the way down, from the root, so a link in any parent counts.</summary>
    private static string ResolveLinks(string full)
    {
        var root = Path.GetPathRoot(full) ?? "";
        var current = root;
        var pending = new Stack<string>(full[root.Length..].Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
            .Where(p => p.Length > 0).Reverse());
        for (var hops = 0; pending.Count > 0; )
        {
            var next = Path.Combine(current, pending.Pop());
            FileSystemInfo info = Directory.Exists(next) ? new DirectoryInfo(next) : new FileInfo(next);
            if (info.Exists && info.LinkTarget != null)
            {
                if (++hops > 40) throw new IOException("Too many levels of links");
                var target = Path.GetFullPath(info.LinkTarget, current);
                var targetRoot = Path.GetPathRoot(target) ?? "";
                current = targetRoot;
                foreach (var part in target[targetRoot.Length..].Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar).Where(p => p.Length > 0).Reverse())
                    pending.Push(part);
            }
            else current = next;
        }
        return current;
    }

    private static List<string> Components(string full)
    {
        var root = Path.GetPathRoot(full) ?? "";
        var parts = new List<string> { root };
        parts.AddRange(full[root.Length..].Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar).Where(p => p.Length > 0));
        return parts;
    }

    private static string Expand(string path, string home)
    {
        var value = path.Trim();
        if (value == "~") return home;
        if (value.StartsWith("~/") || value.StartsWith("~\\")) return Path.Combine(home, value[2..]);
        return value;
    }
}
