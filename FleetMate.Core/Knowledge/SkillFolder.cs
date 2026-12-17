using System.Text.Json;

namespace FleetMate.Core.Knowledge;

/// <summary>A folder of skills, hooks and standards the person added in Settings, listed under <see cref="Source"/>.</summary>
public sealed record SkillFolder(string Source, string Path)
{
    /// <summary>The heading its entries are listed under: the name given, else the folder's own name.</summary>
    public string Heading => string.IsNullOrWhiteSpace(Source) ? SkillFolderEditing.NameOf(Path) : Source.Trim();
}

/// <summary>Adding, removing and saving the extra folders, apart from the page so the rules can be tested.</summary>
public static class SkillFolderEditing
{
    public static string NameOf(string path)
    {
        var trimmed = path.TrimEnd('\\', '/');
        var name = System.IO.Path.GetFileName(trimmed);
        return name.Length > 0 ? name : trimmed;
    }

    private static string Normal(string path) =>
        System.IO.Path.TrimEndingDirectorySeparator(System.IO.Path.GetFullPath(path));

    /// <summary>
    /// The list with each folder added once, under its own name. A folder already listed (by its full path,
    /// ignoring case), or that is not a folder, is left out.
    /// </summary>
    public static IReadOnlyList<SkillFolder> Adding(IEnumerable<string> paths, IReadOnlyList<SkillFolder> folders,
        Func<string, bool>? isFolder = null)
    {
        isFolder ??= Directory.Exists;
        var result = folders.ToList();
        foreach (var raw in paths)
        {
            if (string.IsNullOrWhiteSpace(raw)) continue;
            string path;
            try { path = Normal(raw); }
            catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException) { continue; }
            if (!isFolder(path)) continue;
            if (result.Any(f => string.Equals(Normal(f.Path), path, StringComparison.OrdinalIgnoreCase))) continue;
            result.Add(new SkillFolder(NameOf(path), path));
        }
        return result;
    }

    public static IReadOnlyList<SkillFolder> Removing(IEnumerable<string> paths, IReadOnlyList<SkillFolder> folders)
    {
        var drop = new HashSet<string>(paths, StringComparer.OrdinalIgnoreCase);
        return folders.Where(f => !drop.Contains(f.Path)).ToList();
    }

    public static IReadOnlyList<SkillFolder> Renaming(string path, string heading, IReadOnlyList<SkillFolder> folders) =>
        folders.Select(f => string.Equals(f.Path, path, StringComparison.OrdinalIgnoreCase) ? f with { Source = heading.Trim() } : f).ToList();

    public static string Format(IEnumerable<SkillFolder> folders) =>
        JsonSerializer.Serialize(folders.Select(f => new Stored(f.Source, f.Path)).ToList());

    /// <summary>The saved list; anything unreadable, or an entry with no path, gives nothing.</summary>
    public static IReadOnlyList<SkillFolder> Parse(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return Array.Empty<SkillFolder>();
        try
        {
            var stored = JsonSerializer.Deserialize<List<Stored>>(json);
            return stored?.Where(s => !string.IsNullOrWhiteSpace(s.Path)).Select(s => new SkillFolder(s.Source ?? "", s.Path!)).ToList()
                ?? (IReadOnlyList<SkillFolder>)Array.Empty<SkillFolder>();
        }
        catch (JsonException) { return Array.Empty<SkillFolder>(); }
    }

    private sealed record Stored(string? Source, string? Path);
}
