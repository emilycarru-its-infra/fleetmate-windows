namespace FleetMate.Core.Services.Agents;

/// <summary>
/// The rows when there is no registry file: the folders the app is configured with, one section each,
/// holding the repositories found in them.
/// </summary>
public static class AgentFolderScan
{
    /// <summary>One configured folder and the repositories found in it.</summary>
    public sealed record Section(string Name, string Path, IReadOnlyList<AgentRepoEntry> Repos);

    /// <param name="folders">The configured folders; <c>~</c> is the profile folder. One that does not exist gives an empty section.</param>
    /// <param name="depth">How many levels below a folder to look; 1 is its direct children.</param>
    /// <param name="skipDirectories">Folder names never entered or listed (compared without regard to case).</param>
    public static IReadOnlyList<Section> Scan(IEnumerable<string> folders, int depth = 1, IEnumerable<string>? skipDirectories = null, string? home = null)
    {
        home ??= Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var skip = new HashSet<string>(skipDirectories ?? Array.Empty<string>(), StringComparer.OrdinalIgnoreCase);
        var sections = new List<Section>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var configured in folders)
        {
            if (AgentRepoRegistry.ExpandHome(configured, home) is not { } expanded) continue;
            string root;
            try { root = System.IO.Path.GetFullPath(expanded); }
            catch (Exception ex) when (ex is ArgumentException or NotSupportedException) { continue; }
            if (!seen.Add(root)) continue;
            var repos = new List<AgentRepoEntry>();
            var name = System.IO.Path.GetFileName(root.TrimEnd(System.IO.Path.DirectorySeparatorChar, System.IO.Path.AltDirectorySeparatorChar));
            if (name.Length == 0) name = root;
            Walk(root, root, Math.Max(1, depth), skip, name, repos);
            sections.Add(new Section(name, root, repos));
        }
        return sections;
    }

    private static void Walk(string root, string directory, int depth, HashSet<string> skip, string section, List<AgentRepoEntry> into)
    {
        IEnumerable<string> children;
        try { children = Directory.EnumerateDirectories(directory).OrderBy(d => d, StringComparer.OrdinalIgnoreCase).ToList(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return; }
        foreach (var child in children)
        {
            var leaf = System.IO.Path.GetFileName(child);
            if (skip.Contains(leaf) || leaf.StartsWith('.')) continue;
            if (Directory.Exists(System.IO.Path.Combine(child, ".git")) || File.Exists(System.IO.Path.Combine(child, ".git")))
            {
                var id = System.IO.Path.GetRelativePath(root, child).Replace('\\', '/');
                into.Add(new AgentRepoEntry(id, leaf, child, section, Kind: "repo"));
            }
            else if (depth > 1) Walk(root, child, depth - 1, skip, section, into);
        }
    }
}
