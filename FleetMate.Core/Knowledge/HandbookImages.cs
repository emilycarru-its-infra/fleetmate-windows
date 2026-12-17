namespace FleetMate.Core.Knowledge;

/// <summary>
/// Where a Handbook page's image may come from. The path is written in the page,
/// which anyone with access to the Handbook repository can edit, so it is
/// resolved against the page's own folder inside FleetMate's local copy and
/// nowhere else. Anything that could leave the copy is refused: a path with
/// <c>..</c>, an absolute or drive or UNC path, a web address, a query or
/// fragment, an encoded form of any of these, and a file reached through a
/// link (a symbolic link or junction). Remote images never load.
/// </summary>
public static class HandbookImages
{
    /// <summary>The largest image shown, in bytes.</summary>
    public const long MaxBytes = 10 * 1024 * 1024;

    private static readonly HashSet<string> Extensions = new(StringComparer.OrdinalIgnoreCase)
        { ".png", ".jpg", ".jpeg", ".gif", ".bmp", ".webp" };

    /// <summary>
    /// The full path of the image <paramref name="source"/> names on <paramref name="pagePath"/>
    /// (the page's path under the content folder, as the index holds it), or null when it
    /// is not a plain relative path to an ordinary image file inside <paramref name="contentRoot"/>.
    /// </summary>
    public static string? Resolve(string? contentRoot, string? pagePath, string? source)
    {
        if (string.IsNullOrWhiteSpace(contentRoot) || string.IsNullOrWhiteSpace(pagePath) || string.IsNullOrWhiteSpace(source))
            return null;
        string decoded;
        try { decoded = Uri.UnescapeDataString(source.Trim()); }
        catch (UriFormatException) { return null; }
        // Checked as written and decoded, so %2e%2e and %5c do not slip through.
        if (!IsPlainRelative(source.Trim()) || !IsPlainRelative(decoded)) return null;
        if (!Extensions.Contains(Path.GetExtension(decoded))) return null;

        var root = Path.GetFullPath(contentRoot).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        var pageFolder = Path.GetDirectoryName(pagePath.Replace('/', Path.DirectorySeparatorChar)) ?? "";
        var file = Path.GetFullPath(Path.Combine(root, pageFolder, decoded.Replace('/', Path.DirectorySeparatorChar)));
        if (!file.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)) return null;
        try
        {
            if (!File.Exists(file) || new FileInfo(file).Length > MaxBytes) return null;
            return ThroughALink(root, file) ? null : file;
        }
        catch (IOException) { return null; }
        catch (UnauthorizedAccessException) { return null; }
    }

    private static bool IsPlainRelative(string path)
    {
        if (path.Length == 0 || path.Any(char.IsControl)) return false;
        // Schemes and drives (:), queries and fragments, backslashes, a leading slash or UNC.
        if (path.IndexOfAny(new[] { ':', '?', '#', '\\', '|', '*', '<', '>', '"' }) >= 0) return false;
        if (path[0] == '/' || path[0] == '~') return false;
        // Any part made only of dots and spaces other than "." itself: "..", "...", ". ." (Windows reads these as the parent).
        return !path.Split('/').Any(part => part != "." && part.Length > 0 && part.TrimEnd('.', ' ').Length == 0);
    }

    /// <summary>Whether the file, or any folder between the content folder and it, is a link.</summary>
    private static bool ThroughALink(string root, string file)
    {
        var current = file;
        while (current.Length > root.Length)
        {
            if (new FileInfo(current).Attributes.HasFlag(FileAttributes.ReparsePoint)) return true;
            current = Path.GetDirectoryName(current) ?? root;
        }
        return false;
    }
}
