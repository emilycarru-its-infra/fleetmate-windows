using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace FleetMate.Core.Services.Repos;

/// <summary>The icon and colour a person chose for one repository.</summary>
public sealed record RepoIconChoice
{
    /// <summary>The icon in its stored form, such as <c>sf:hammer</c>, as FleetMate for Mac writes it.</summary>
    [JsonPropertyName("icon")] public string Icon { get; init; } = "";
    /// <summary>The colour as <c>#RRGGBB</c>; null draws the icon in the accent colour.</summary>
    [JsonPropertyName("tint")] public string? Tint { get; init; }
}

/// <summary>One icon offered for a repository: its stored id, a name to read out, and the Segoe Fluent glyph it shows as.</summary>
public sealed record RepoIconOption(string Id, string Name, string Glyph);

/// <summary>One colour offered for a repository's icon.</summary>
public sealed record RepoColourOption(string Name, string Hex);

/// <summary>
/// What a repository's icon and colour can be. The ids are the SF Symbol
/// names FleetMate for Mac stores, so a choice reads the same on either. No
/// colour is red: red means danger in FleetMate, so it is never offered, and a
/// red tint read from the file is dropped.
/// </summary>
public static class RepoIconPalette
{
    public static readonly IReadOnlyList<RepoIconOption> Icons = new RepoIconOption[]
    {
        new("sf:chevron.left.forwardslash.chevron.right", "Code", "\uE943"),
        new("sf:folder", "Folder", "\uE8B7"),
        new("sf:wrench.and.screwdriver", "Tools", "\uE90F"),
        new("sf:shippingbox", "Package", "\uE7B8"),
        new("sf:globe", "Web", "\uE774"),
        new("sf:desktopcomputer", "Computer", "\uE7F4"),
        new("sf:books.vertical", "Library", "\uE8F1"),
        new("sf:doc.text", "Document", "\uE8A5"),
        new("sf:gearshape", "Settings", "\uE713"),
        new("sf:ladybug", "Bug", "\uEBE8"),
        new("sf:key", "Key", "\uE8D7"),
        new("sf:lock", "Lock", "\uE72E"),
        new("sf:cloud", "Cloud", "\uE753"),
        new("sf:person.2", "People", "\uE716"),
        new("sf:house", "Home", "\uE80F"),
        new("sf:graduationcap", "School", "\uE7BE"),
        new("sf:star", "Star", "\uE734"),
        new("sf:flag", "Flag", "\uE7C1"),
    };

    public static readonly IReadOnlyList<RepoColourOption> Colours = new RepoColourOption[]
    {
        new("Blue", "#2F7FEA"),
        new("Indigo", "#5B5FD6"),
        new("Purple", "#8E5CD9"),
        new("Pink", "#C2549E"),
        new("Orange", "#E07B20"),
        new("Yellow", "#C99A06"),
        new("Green", "#2E9E5B"),
        new("Teal", "#1C9A9A"),
        new("Graphite", "#7A7F87"),
    };

    public static RepoIconOption? Icon(string? id) => Icons.FirstOrDefault(i => string.Equals(i.Id, id, StringComparison.Ordinal));

    /// <summary>A <c>#RRGGBB</c> colour, or null when it is not one or it is red.</summary>
    public static (byte R, byte G, byte B)? Colour(string? hex)
    {
        if (hex is not { Length: 7 } || hex[0] != '#'
            || !int.TryParse(hex.AsSpan(1), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var value)) return null;
        var rgb = ((byte)(value >> 16), (byte)(value >> 8), (byte)value);
        return IsRed(rgb.Item1, rgb.Item2, rgb.Item3) ? null : rgb;
    }

    /// <summary>Hue within 20° of red and saturated enough to read as red, not brown or grey.</summary>
    public static bool IsRed(byte r, byte g, byte b)
    {
        double rr = r / 255.0, gg = g / 255.0, bb = b / 255.0;
        var max = Math.Max(rr, Math.Max(gg, bb));
        var min = Math.Min(rr, Math.Min(gg, bb));
        var delta = max - min;
        if (max == 0 || delta / max < 0.45 || max < 0.35) return false;
        double hue = max == rr ? 60 * (((gg - bb) / delta) % 6) : max == gg ? 60 * ((bb - rr) / delta + 2) : 60 * ((rr - gg) / delta + 4);
        if (hue < 0) hue += 360;
        return hue <= 20 || hue >= 340;
    }
}

/// <summary>
/// Per-repository icons and colours, in a small file of FleetMate's own beside
/// the repository registry (<c>repo-icons.json</c>, the name and shape FleetMate
/// for Mac uses), so the registry the command-line tool reads keeps its format.
/// Keyed by registry id, which stays the same when a clone moves on disk. It
/// lives in this computer's local app data, so each computer keeps its own.
/// </summary>
public sealed class RepoIconStore
{
    public string FilePath { get; }

    public static string DefaultPath => Path.Combine(RepoRegistryStore.SupportFolder, "repo-icons.json");

    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };

    public RepoIconStore(string? path = null)
    {
        FilePath = path ?? DefaultPath;
    }

    /// <summary>Every saved choice whose icon is offered here. A missing or unreadable file is no choices.</summary>
    public Dictionary<string, RepoIconChoice> Load()
    {
        try
        {
            if (!File.Exists(FilePath)) return new();
            var choices = JsonSerializer.Deserialize<Dictionary<string, RepoIconChoice>>(File.ReadAllText(FilePath), Json) ?? new();
            return choices
                .Where(p => RepoIconPalette.Icon(p.Value.Icon) != null)
                .ToDictionary(p => p.Key, p => p.Value with { Tint = RepoIconPalette.Colour(p.Value.Tint) != null ? p.Value.Tint : null });
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            return new();
        }
    }

    public void Save(IReadOnlyDictionary<string, RepoIconChoice> choices)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
        var sorted = choices.OrderBy(p => p.Key, StringComparer.Ordinal).ToDictionary(p => p.Key, p => p.Value);
        var temp = FilePath + ".tmp";
        File.WriteAllText(temp, JsonSerializer.Serialize(sorted, Json));
        File.Move(temp, FilePath, overwrite: true);
    }

    /// <summary>
    /// Records a choice for a repository, or removes it when <paramref name="choice"/>
    /// is null. A red tint is dropped. Returns the choices as they are afterwards.
    /// </summary>
    public Dictionary<string, RepoIconChoice> Set(string repoId, RepoIconChoice? choice)
    {
        var choices = Load();
        if (choice != null && RepoIconPalette.Icon(choice.Icon) == null)
            throw RepoException.InvalidArgument($"'{choice.Icon}' is not an icon FleetMate offers.");
        if (choice != null) choices[repoId] = choice with { Tint = RepoIconPalette.Colour(choice.Tint) != null ? choice.Tint : null };
        else choices.Remove(repoId);
        Save(choices);
        return choices;
    }
}
