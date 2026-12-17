using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using FleetMate.Core.Services.Terminal;

namespace FleetMate.Core.Services.Teams;

/// <summary>
/// A saved thread. Only the person's own organising lives here (a name and a collection) and a
/// reference to the thread; the message bodies are fetched again when it is opened.
/// </summary>
public sealed record TeamsBookmark(
    string ThreadId,
    string ChannelId,
    string TeamId,
    string Title,
    string TeamName,
    string ChannelName,
    string? WebUrl,
    string Collection,
    DateTimeOffset SavedAt)
{
    public const int MaxTitle = 240;
    public const int MaxCollection = 80;

    [JsonIgnore]
    public string Key => $"{ChannelId}/{ThreadId}";

    public static TeamsBookmark From(TeamsSearchHit hit, string title, string collection, DateTimeOffset now) => new(
        hit.ThreadId, hit.ChannelId, hit.TeamId, Clip(TeamsText.OneLine(title), MaxTitle), hit.TeamName, hit.ChannelName,
        hit.WebUrl, Clip(TeamsText.OneLine(collection), MaxCollection), now);

    /// <summary>The thread as a hit, so a saved thread opens the way a search result does.</summary>
    [JsonIgnore]
    public TeamsSearchHit Reference => new(ThreadId, TeamId, TeamName, ChannelId, ChannelName, Title, "", null, "", "",
        0, Array.Empty<string>(), 0, WebUrl);

    private static string Clip(string text, int length) => text.Length > length ? text[..length] : text;
}

/// <summary>Where the local library is filed, and how it is named.</summary>
public static class TeamsLibraryScope
{
    /// <summary>
    /// A name for this person's file: a hash of the service address, the tenant and the person's
    /// object id from the sign-in token. Storage partitioning only, never token validation or an
    /// authorization decision; the API checks the token itself.
    /// </summary>
    public static string? Key(string endpoint, string token)
    {
        if (Claims(token) is not { } claims) return null;
        var tenant = Claim(claims, "tid");
        var person = Claim(claims, "oid");
        if (tenant == null || person == null) return null;
        var value = endpoint.Trim().TrimEnd('/') + "\n" + tenant.ToLowerInvariant() + "\n" + person.ToLowerInvariant();
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value))).ToLowerInvariant();
    }

    public static bool IsKey(string? key) =>
        key is { Length: 64 } && key.All(c => c is >= '0' and <= '9' or >= 'a' and <= 'f');

    private static string? Claim(JsonElement claims, string name) =>
        claims.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String && value.GetString() is { Length: > 0 } text
            ? text : null;

    private static JsonElement? Claims(string token)
    {
        var parts = token.Split('.');
        if (parts.Length != 3) return null;
        var encoded = parts[1].Replace('-', '+').Replace('_', '/');
        encoded = encoded.PadRight(encoded.Length + (4 - encoded.Length % 4) % 4, '=');
        try
        {
            using var doc = JsonDocument.Parse(Convert.FromBase64String(encoded));
            return doc.RootElement.ValueKind == JsonValueKind.Object ? doc.RootElement.Clone() : null;
        }
        catch (Exception ex) when (ex is FormatException or JsonException)
        {
            return null;
        }
    }
}

/// <summary>The saved threads and followed channels of one person.</summary>
public interface ITeamsLibraryStore
{
    IReadOnlyList<TeamsBookmark> Load();

    IReadOnlyList<string> LoadFollowing();

    void Save(IReadOnlyList<TeamsBookmark> bookmarks);

    void SaveFollowing(IReadOnlyList<string> channelIds);
}

/// <summary>A library that could not be read; the file on disk is left as it was.</summary>
public sealed class TeamsLibraryException : Exception
{
    public TeamsLibraryException(string message, Exception? inner = null) : base(message, inner) { }
}

/// <summary>
/// The library on disk: one JSON file per person (named by <see cref="TeamsLibraryScope.Key"/>) under
/// the edition's own local data folder, readable only by that user. Follows and bookmarks share the file
/// and each write keeps the other. A file that cannot be read is never overwritten.
/// </summary>
public sealed class TeamsLibraryStore : ITeamsLibraryStore
{
    private sealed class Envelope
    {
        public int Version { get; set; } = 1;
        public List<TeamsBookmark> Bookmarks { get; set; } = new();
        public List<string>? FollowedChannels { get; set; }
    }

    public const int MaxFollowed = TeamsSearchService.MaxFollowedChannels;
    private const long MaxFileBytes = 8 * 1024 * 1024;

    private static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        WriteIndented = true,
    };

    private readonly string _directory;
    private readonly bool _restrict;

    public string FilePath { get; }

    /// <param name="restrictAccess">Give the folder and file an owner-only ACL (Windows); tests on another system pass false.</param>
    public TeamsLibraryStore(string directory, string accountKey, bool restrictAccess = true)
    {
        if (!TeamsLibraryScope.IsKey(accountKey))
            throw new TeamsLibraryException("Saved threads need an identifiable signed-in account.");
        _directory = directory;
        _restrict = restrictAccess && OperatingSystem.IsWindows();
        FilePath = Path.Combine(directory, accountKey + ".json");
    }

    public IReadOnlyList<TeamsBookmark> Load() => Read().Bookmarks;

    public IReadOnlyList<string> LoadFollowing() => Read().FollowedChannels ?? new List<string>();

    public void Save(IReadOnlyList<TeamsBookmark> bookmarks)
    {
        var existing = Read();
        existing.Bookmarks = bookmarks.ToList();
        Write(existing);
    }

    public void SaveFollowing(IReadOnlyList<string> channelIds)
    {
        var channels = channelIds.Select(id => id.Trim()).Distinct(StringComparer.Ordinal).OrderBy(id => id, StringComparer.Ordinal).ToList();
        if (channels.Count > MaxFollowed || channels.Any(id => id.Length is 0 or > 500))
            throw new TeamsLibraryException("You can follow up to 500 channels.");
        var existing = Read();
        existing.FollowedChannels = channels;
        Write(existing);
    }

    private Envelope Read()
    {
        if (!File.Exists(FilePath)) return new Envelope();
        try
        {
            if (new FileInfo(FilePath).Length >= MaxFileBytes) throw new JsonException("too large");
            var value = JsonSerializer.Deserialize<Envelope>(File.ReadAllText(FilePath), Json);
            if (value is not { Version: 1 }) throw new JsonException("unsupported version");
            value.Bookmarks ??= new List<TeamsBookmark>();
            return value;
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
        {
            throw new TeamsLibraryException("Saved threads could not be read. The existing file has been preserved.", ex);
        }
    }

    private void Write(Envelope envelope)
    {
        var bytes = JsonSerializer.SerializeToUtf8Bytes(envelope, Json);
        try
        {
            if (_restrict)
            {
                PrivateFile.EnsureDirectory(_directory);
                PrivateFile.Write(FilePath, bytes);
                return;
            }
            Directory.CreateDirectory(_directory);
            var temp = FilePath + ".tmp";
            File.WriteAllBytes(temp, bytes);
            File.Move(temp, FilePath, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new TeamsLibraryException("Saved threads could not be written. " + ex.Message, ex);
        }
    }
}

/// <summary>A library that lives in memory: demo mode's, which never touches the disk, and tests'.</summary>
public sealed class InMemoryTeamsLibraryStore : ITeamsLibraryStore
{
    private List<TeamsBookmark> _bookmarks;
    private List<string> _following;

    public InMemoryTeamsLibraryStore(IEnumerable<TeamsBookmark>? bookmarks = null, IEnumerable<string>? following = null)
    {
        _bookmarks = bookmarks?.ToList() ?? new();
        _following = following?.ToList() ?? new();
    }

    public IReadOnlyList<TeamsBookmark> Load() => _bookmarks.ToList();

    public IReadOnlyList<string> LoadFollowing() => _following.ToList();

    public void Save(IReadOnlyList<TeamsBookmark> bookmarks) => _bookmarks = bookmarks.ToList();

    public void SaveFollowing(IReadOnlyList<string> channelIds) =>
        _following = channelIds.Distinct(StringComparer.Ordinal).OrderBy(id => id, StringComparer.Ordinal).ToList();
}
