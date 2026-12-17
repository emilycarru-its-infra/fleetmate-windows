namespace FleetMate.Core.Config;

/// <summary>
/// One tab of an edition's tab bar. <see cref="Tag"/> names it in code, in
/// automation ids and in Settings; <see cref="Title"/> is what the tab bar
/// shows; <see cref="Glyph"/> is a Segoe Fluent Icons code point. A tab that
/// is one of <see cref="AppModules"/> shows that module's page. A placeholder
/// (one with a <see cref="Summary"/>) is not a module: it shows what the tab
/// will hold, and search, hidden modules and Recent Activity pass it by.
/// </summary>
public sealed record EditionTab(string Tag, string Title, string Glyph)
{
    /// <summary>What a placeholder tab will show, or null for a module's tab.</summary>
    public string? Summary { get; init; }

    /// <summary>A placeholder's further lines, shown under the summary.</summary>
    public IReadOnlyList<string> Details { get; init; } = Array.Empty<string>();

    /// <summary>True for a tab with no page behind it yet.</summary>
    public bool IsPlaceholder => Summary is not null;

    /// <summary>
    /// The tab's name in a <c>&lt;scheme&gt;://&lt;tab&gt;</c> link: the title
    /// in lower case, each run of other characters a hyphen ("Data &amp; IR"
    /// is <c>data-ir</c>), as the Mac apps name them.
    /// </summary>
    public string Slug => SlugFor(Title);

    /// <summary>The tab for module <paramref name="tag"/>, with the module's title and glyph.</summary>
    public static EditionTab Module(string tag) =>
        AppModules.All.FirstOrDefault(m => m.Tag == tag) is { } module
            ? new EditionTab(module.Tag, module.Title, module.Glyph)
            : new EditionTab(tag, tag, "");

    /// <summary>A tab that says what it will show; it opens no module.</summary>
    public static EditionTab Placeholder(string tag, string title, string glyph, string summary, params string[] details) =>
        new(tag, title, glyph) { Summary = summary, Details = details };

    /// <summary>See <see cref="Slug"/>.</summary>
    public static string SlugFor(string title)
    {
        var words = new List<string>();
        var word = new System.Text.StringBuilder();
        foreach (var c in title)
        {
            if (char.IsLetterOrDigit(c)) word.Append(char.ToLowerInvariant(c));
            else if (word.Length > 0) { words.Add(word.ToString()); word.Clear(); }
        }
        if (word.Length > 0) words.Add(word.ToString());
        return string.Join('-', words);
    }

    public bool Equals(EditionTab? other) =>
        other is not null && Tag == other.Tag && Title == other.Title && Glyph == other.Glyph
        && Summary == other.Summary && Details.SequenceEqual(other.Details);

    public override int GetHashCode() => HashCode.Combine(Tag, Title, Glyph, Summary);
}
