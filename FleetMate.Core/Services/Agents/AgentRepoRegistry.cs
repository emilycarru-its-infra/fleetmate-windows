using System.Text.Json;
using FleetMate.Core.Config;

namespace FleetMate.Core.Services.Agents;

/// <summary>One repository (or plain folder) the registry gives the agent terminal a row for, resolved to a folder on this PC.</summary>
public sealed record AgentRepoEntry(
    string Id, string Name, string Path, string Section, string? Host = null, string? Kind = null, bool Shared = false,
    string? Remote = null, string? Provider = null, string? Icon = null, bool Fork = false, string? Upstream = null)
{
    /// <summary>A directory that is not a repository; it counts only as itself.</summary>
    public bool IsFolder => string.Equals(Kind, "folder", StringComparison.OrdinalIgnoreCase);

    /// <summary>Whether <see cref="Path"/> exists on this PC. An entry that is not here is listed but never started.</summary>
    public bool IsHere { get; init; } = true;
}

/// <summary>Where a registry entry shows besides the agent sidebar: its <c>surfaces</c>, with the remote that names it.</summary>
public sealed record AgentRepoSurface(string Id, string? Provider, string? Remote, bool Agents, bool Development, bool Projects);

/// <summary>The registry's <c>settings</c> block. Every value has a plain default so a file may leave any of them out.</summary>
public sealed record AgentRegistrySettings(
    IReadOnlyList<string> ScanRoots, int ScanDepth, IReadOnlyList<string> SkipDirectories, string? CloneRoot,
    IReadOnlyList<string> GitHubOwners, IReadOnlyList<string> ProtectedBranches, int Concurrency)
{
    public static AgentRegistrySettings Defaults { get; } = new(
        Array.Empty<string>(), 1, Array.Empty<string>(), null, Array.Empty<string>(), Array.Empty<string>(), 4);
}

public enum AgentRegistryErrorKind { Malformed, UnsupportedSchema, WrongApp, UnusableCloneRoot }

/// <summary>Why a registry file was not used, with words the app can show.</summary>
public sealed record AgentRegistryError(AgentRegistryErrorKind Kind, string? Detail = null)
{
    public string Message => Kind switch
    {
        AgentRegistryErrorKind.UnsupportedSchema => $"The repository list uses schema {Detail}, which this version of the app does not know.",
        AgentRegistryErrorKind.WrongApp => "The repository list belongs to a different app.",
        AgentRegistryErrorKind.UnusableCloneRoot => "The repository list has no usable folder to find repositories under.",
        _ => "The repository list could not be read.",
    };
}

/// <summary>What a registry file says, resolved against this PC.</summary>
public sealed record AgentRepoList(
    IReadOnlyList<AgentRepoEntry> Repos,
    /// <summary>Folders of repositories hidden from agents (<c>surfaces.agents: false</c>), whether or not they exist here.</summary>
    IReadOnlyList<string> HiddenPaths,
    AgentRegistrySettings Settings,
    string? Zone,
    /// <summary>Ids the file lists that were refused because they would leave the clone root, or are not a folder name.</summary>
    IReadOnlyList<string> RefusedIds)
{
    /// <summary>
    /// Every entry offered to agents, in the file's order and sections, including those whose folder is not on
    /// this PC (<see cref="AgentRepoEntry.IsHere"/> false). <see cref="Repos"/> holds only those that are here.
    /// </summary>
    public IReadOnlyList<AgentRepoEntry> Listed { get; init; } = Array.Empty<AgentRepoEntry>();

    /// <summary>Every entry's surfaces, whether it is offered to agents or exists here, for scoping Development and Projects.</summary>
    public IReadOnlyList<AgentRepoSurface> Surfaces { get; init; } = Array.Empty<AgentRepoSurface>();
}

/// <summary>What to show after reading the registry file.</summary>
public sealed record AgentRegistryResolution(
    /// <summary>Null means no usable list: the caller scans folders instead.</summary>
    AgentRepoList? List,
    /// <summary>The bytes to keep as the last good list, when this read was good.</summary>
    byte[]? GoodData,
    /// <summary>Why the file on disk was not used, when it exists and was refused.</summary>
    AgentRegistryError? Problem);

/// <summary>
/// Reads the repository registry the Mac and Windows apps share, from
/// <c>%USERPROFILE%\.config\agent-apps\repos\&lt;file&gt;.json</c> (schema 1).
/// The app never writes there.
///
/// Paths inside the file are absolute paths on the computer that rendered it,
/// so none is used. Each repository is found by its <c>id</c> under
/// <c>settings.cloneRoot</c> (with <c>~</c> the Windows profile folder), and
/// only those that exist here are kept.
/// </summary>
public static class AgentRepoRegistry
{
    public const int SchemaVersion = 1;

    /// <summary>The folder the registry files live in.</summary>
    public static string DefaultDirectory(string? home = null) =>
        Path.Combine(home ?? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".config", "agent-apps", "repos");

    /// <summary>The <c>app.key</c> an edition's file carries: its name in lower case.</summary>
    public static string KeyFor(AppEdition edition) => edition.Name.ToLowerInvariant();

    /// <summary>
    /// The file for <paramref name="appKey"/>: <paramref name="configuredPath"/>
    /// when given, else the first file in <paramref name="directory"/> whose
    /// <c>app.key</c> matches. Null when there is none. Other apps' files are left alone.
    /// </summary>
    public static string? Locate(string appKey, string? configuredPath = null, string? directory = null, string? home = null)
    {
        if (!string.IsNullOrWhiteSpace(configuredPath))
            return File.Exists(configuredPath) ? configuredPath : null;
        directory ??= DefaultDirectory(home);
        if (!Directory.Exists(directory)) return null;
        IEnumerable<string> files;
        try { files = Directory.EnumerateFiles(directory, "*.json").OrderBy(f => f, StringComparer.OrdinalIgnoreCase).ToList(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
        foreach (var file in files)
        {
            try
            {
                using var doc = JsonDocument.Parse(File.ReadAllBytes(file));
                if (KeyOf(doc.RootElement) is { } key && SameKey(key, appKey)) return file;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { }
        }
        // A file that cannot be read for its key is still the app's when it is
        // named for it (<c>&lt;key&gt;.json</c>, or a bundle id ending in the key),
        // so it is reported as bad rather than taken for no file at all.
        return files.FirstOrDefault(file => Path.GetFileNameWithoutExtension(file) is var name
            && (SameKey(name, appKey) || name.EndsWith("." + appKey, StringComparison.OrdinalIgnoreCase)));
    }

    private static bool SameKey(string a, string b) => string.Equals(a.Trim(), b.Trim(), StringComparison.OrdinalIgnoreCase);

    private static string? KeyOf(JsonElement root) =>
        root.ValueKind == JsonValueKind.Object && root.TryGetProperty("app", out var app) && app.ValueKind == JsonValueKind.Object
            && app.TryGetProperty("key", out var key) && key.ValueKind == JsonValueKind.String ? key.GetString() : null;

    /// <summary>
    /// Decode and resolve a file. Throws <see cref="AgentRegistryException"/>
    /// when it is malformed, of another schema, or another app's.
    /// </summary>
    /// <param name="exists">Whether a folder exists here; <see cref="Directory.Exists(string)"/> by default.</param>
    public static AgentRepoList Decode(ReadOnlySpan<byte> data, string appKey, string? home = null, Func<string, bool>? exists = null)
    {
        exists ??= Directory.Exists;
        home ??= Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        JsonDocument doc;
        try { doc = JsonDocument.Parse(data.ToArray()); }
        catch (JsonException) { throw new AgentRegistryException(new(AgentRegistryErrorKind.Malformed)); }
        using (doc)
        {
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("schema_version", out var version)
                || version.ValueKind != JsonValueKind.Number || !version.TryGetInt32(out var schema))
                throw new AgentRegistryException(new(AgentRegistryErrorKind.Malformed));
            if (schema != SchemaVersion)
                throw new AgentRegistryException(new(AgentRegistryErrorKind.UnsupportedSchema, schema.ToString()));
            if (!root.TryGetProperty("app", out var app) || app.ValueKind != JsonValueKind.Object
                || !root.TryGetProperty("sections", out var sections) || sections.ValueKind != JsonValueKind.Array)
                throw new AgentRegistryException(new(AgentRegistryErrorKind.Malformed));
            var key = KeyOf(root);
            if (key == null) throw new AgentRegistryException(new(AgentRegistryErrorKind.Malformed));
            if (!SameKey(key, appKey)) throw new AgentRegistryException(new(AgentRegistryErrorKind.WrongApp, key));

            var settings = ReadSettings(root);
            var cloneRoot = ExpandHome(settings.CloneRoot, home);
            if (cloneRoot == null || !Path.IsPathFullyQualified(cloneRoot))
                throw new AgentRegistryException(new(AgentRegistryErrorKind.UnusableCloneRoot));
            cloneRoot = Path.GetFullPath(cloneRoot);
            settings = settings with { CloneRoot = cloneRoot };

            var repos = new List<AgentRepoEntry>();
            var listed = new List<AgentRepoEntry>();
            var surfaces = new List<AgentRepoSurface>();
            var hidden = new List<string>();
            var refused = new List<string>();
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var section in sections.EnumerateArray())
            {
                var sectionName = Str(section, "name") ?? "";
                if (!section.TryGetProperty("repos", out var list) || list.ValueKind != JsonValueKind.Array)
                    continue;
                foreach (var repo in list.EnumerateArray())
                {
                    if (repo.ValueKind != JsonValueKind.Object || Str(repo, "id") is not { Length: > 0 } id)
                        throw new AgentRegistryException(new(AgentRegistryErrorKind.Malformed));
                    var kind = Str(repo, "kind");
                    var offered = AgentsSurface(repo);
                    surfaces.Add(new AgentRepoSurface(id, Str(repo, "provider"), Str(repo, "remote"), offered,
                        Surface(repo, "development"), Surface(repo, "projects")));
                    if (offered && !seen.Add(id)) continue;
                    var folder = ResolveUnder(cloneRoot, id, string.Equals(kind, "folder", StringComparison.OrdinalIgnoreCase));
                    if (folder == null) { refused.Add(id); continue; }
                    if (!offered) { hidden.Add(folder); continue; }
                    var entry = new AgentRepoEntry(id, Str(repo, "name") ?? id, folder, sectionName, Str(repo, "host"), kind,
                        Bool(repo, "shared"), Str(repo, "remote"), Str(repo, "provider"), Str(repo, "icon"),
                        Bool(repo, "fork"), Str(repo, "upstream")) { IsHere = exists(folder) };
                    listed.Add(entry);
                    if (entry.IsHere) repos.Add(entry);
                }
            }
            return new AgentRepoList(repos, hidden, settings, Str(app, "zone"), refused) { Listed = listed, Surfaces = surfaces };
        }
    }

    /// <summary>
    /// A missing file means no registry. A file that cannot be used keeps the
    /// last good list, so rows never silently vanish.
    /// </summary>
    public static AgentRegistryResolution Resolve(byte[]? current, byte[]? lastGood, string appKey, string? home = null, Func<string, bool>? exists = null)
    {
        if (current == null) return new(null, null, null);
        try { return new(Decode(current, appKey, home, exists), current, null); }
        catch (AgentRegistryException ex)
        {
            AgentRepoList? kept = null;
            if (lastGood != null)
            {
                try { kept = Decode(lastGood, appKey, home, exists); }
                catch (AgentRegistryException) { }
            }
            return new(kept, null, ex.Error);
        }
    }

    /// <summary>
    /// <paramref name="id"/> as a folder under <paramref name="root"/>, or null when it is not a plain
    /// relative name: empty, rooted, with a drive letter, <c>..</c>, or a character a folder cannot hold.
    /// A folder entry's id may carry <c>@host</c>, which is not part of the name.
    /// </summary>
    public static string? ResolveUnder(string root, string id, bool isFolder)
    {
        var name = isFolder && id.IndexOf('@') is var at and >= 0 ? id[..at] : id;
        if (name.Length == 0 || Path.IsPathRooted(name)) return null;
        var invalid = Path.GetInvalidFileNameChars();
        var parts = name.Split('/', '\\');
        foreach (var part in parts)
            if (part.Length == 0 || part == "." || part == ".." || part.Contains(':') || part.IndexOfAny(invalid) >= 0
                || part.TrimEnd().Length != part.Length || part.EndsWith('.'))
                return null;
        var fullRoot = Path.GetFullPath(root);
        var full = Path.GetFullPath(Path.Combine(new[] { fullRoot }.Concat(parts).ToArray()));
        var prefix = fullRoot.EndsWith(Path.DirectorySeparatorChar) ? fullRoot : fullRoot + Path.DirectorySeparatorChar;
        var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        return full.StartsWith(prefix, comparison) && full.Length > prefix.Length ? full : null;
    }

    /// <summary><c>~</c> as the profile folder; null for an empty value.</summary>
    public static string? ExpandHome(string? path, string home)
    {
        if (string.IsNullOrWhiteSpace(path)) return null;
        var value = path.Trim();
        if (value == "~") return home;
        if (value.StartsWith("~/") || value.StartsWith("~\\")) return Path.Combine(home, value[2..].Replace('/', Path.DirectorySeparatorChar));
        return value;
    }

    /// <summary>
    /// Whether <paramref name="directory"/> is a shared repository of
    /// <paramref name="repos"/>, or a worktree under one. A folder entry
    /// counts only as itself.
    /// </summary>
    public static bool IsShared(string? directory, IEnumerable<AgentRepoEntry> repos)
    {
        if (string.IsNullOrWhiteSpace(directory)) return false;
        var path = LaneScope.Normalized(directory);
        if (path.Length == 0) return false;
        return repos.Any(repo =>
        {
            if (!repo.Shared) return false;
            var root = LaneScope.Normalized(repo.Path);
            return path == root || (!repo.IsFolder && LaneScope.IsWorktree(path, root));
        });
    }

    private static AgentRegistrySettings ReadSettings(JsonElement root)
    {
        var d = AgentRegistrySettings.Defaults;
        if (!root.TryGetProperty("settings", out var s) || s.ValueKind != JsonValueKind.Object) return d;
        return new AgentRegistrySettings(
            Strings(s, "scanRoots"), Int(s, "scanDepth") ?? d.ScanDepth, Strings(s, "skipDirectories"), Str(s, "cloneRoot"),
            Strings(s, "gitHubOwners"), Strings(s, "protectedBranches"), Math.Max(1, Int(s, "concurrency") ?? d.Concurrency));
    }

    private static bool AgentsSurface(JsonElement repo) => Surface(repo, "agents");

    /// <summary>A surface is on unless the entry sets it to false.</summary>
    private static bool Surface(JsonElement repo, string name) =>
        !(repo.TryGetProperty("surfaces", out var surfaces) && surfaces.ValueKind == JsonValueKind.Object
          && surfaces.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.False);

    private static string? Str(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    private static bool Bool(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.True;

    private static int? Int(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out var n) ? n : null;

    private static IReadOnlyList<string> Strings(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Array
            ? v.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.String).Select(x => x.GetString()!).ToList()
            : Array.Empty<string>();
}

/// <summary>A registry file that cannot be used, and why.</summary>
public sealed class AgentRegistryException : Exception
{
    public AgentRegistryException(AgentRegistryError error) : base(error.Message) => Error = error;
    public AgentRegistryError Error { get; }
}

/// <summary>
/// Reads the edition's registry file and keeps the last good list in memory, so a file
/// that goes bad (a half-written render, a newer schema) never empties the rows. Nothing is written.
/// </summary>
public sealed class AgentRepoRegistryReader
{
    private readonly string _appKey;
    private readonly string? _configuredPath;
    private readonly string? _directory;
    private readonly string? _home;
    private readonly Func<string, bool>? _exists;
    private byte[]? _lastGood;
    private string? _lastFile;

    /// <param name="appKey">The file's <c>app.key</c>: <see cref="AgentRepoRegistry.KeyFor"/> of the edition.</param>
    /// <param name="configuredPath">A path from configuration that overrides the search.</param>
    public AgentRepoRegistryReader(string appKey, string? configuredPath = null, string? directory = null, string? home = null, Func<string, bool>? exists = null)
    {
        _appKey = appKey;
        _configuredPath = configuredPath;
        _directory = directory;
        _home = home;
        _exists = exists;
    }

    public static AgentRepoRegistryReader For(AppEdition edition, string? configuredPath = null) => new(AgentRepoRegistry.KeyFor(edition), configuredPath);

    /// <summary>Read the file now. <see cref="AgentRegistryResolution.List"/> is null when the caller should scan folders.</summary>
    public AgentRegistryResolution Refresh()
    {
        byte[]? current = null;
        // The file read last is still the app's while it exists, even when it no longer parses far enough to name its key.
        var located = AgentRepoRegistry.Locate(_appKey, _configuredPath, _directory, _home)
            ?? (_lastFile != null && File.Exists(_lastFile) ? _lastFile : null);
        if (located is { } file)
        {
            _lastFile = file;
            try { current = File.ReadAllBytes(file); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                return new(Keep(), null, new AgentRegistryError(AgentRegistryErrorKind.Malformed));
            }
        }
        else if (!string.IsNullOrWhiteSpace(_configuredPath)) { return new(null, null, null); }
        var result = AgentRepoRegistry.Resolve(current, _lastGood, _appKey, _home, _exists);
        if (result.GoodData != null) _lastGood = result.GoodData;
        return result;
    }

    private AgentRepoList? Keep()
    {
        if (_lastGood == null) return null;
        try { return AgentRepoRegistry.Decode(_lastGood, _appKey, _home, _exists); }
        catch (AgentRegistryException) { return null; }
    }
}
