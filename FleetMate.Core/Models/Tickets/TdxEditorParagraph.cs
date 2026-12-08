namespace FleetMate.Core.Models.Tickets;

public enum TdxListMarker
{
    None,
    Bullet,
    Numbered,
}

/// <summary>
/// One paragraph as a rich text box holds it: its text runs, and its
/// structure as the plain values the box can store on a paragraph (what kind
/// of line, quote depth, list marker, list level and start). The box has no
/// place for custom attributes, so <see cref="TdxEditorCodes"/> says how the
/// structure is kept in paragraph and font settings; everything else about
/// how the text looks is the editor's own and is never read back.
/// </summary>
public sealed record TdxEditorParagraph(
    TdxLineKind Kind,
    int HeadingLevel,
    int QuoteDepth,
    TdxListMarker Marker,
    int ListLevel,
    int ListStart,
    EquatableArray<TdxRun> Runs,
    TdxBlock? Payload = null)
{
    /// <summary>The longest list nesting an editor paragraph carries.</summary>
    public const int MaxListLevel = 7;

    /// <summary>The deepest quote an editor paragraph carries.</summary>
    public const int MaxQuoteDepth = 3;

    public string Text => string.Concat(Runs.Select(r => r.Text));

    public static TdxEditorParagraph Blank { get; } = new(TdxLineKind.Paragraph, 0, 0, TdxListMarker.None, 0, 1, default);

    /// <summary>The paragraphs an editor shows for a body's lines.</summary>
    public static IReadOnlyList<TdxEditorParagraph> From(IReadOnlyList<TdxBodyLine> lines)
    {
        var output = new List<TdxEditorParagraph>(lines.Count);
        foreach (var line in lines)
        {
            var depth = Math.Min(line.List.Count, MaxListLevel + 1);
            var marker = depth == 0 ? TdxListMarker.None : line.List[depth - 1].Ordered ? TdxListMarker.Numbered : TdxListMarker.Bullet;
            var start = depth == 0 ? 1 : Math.Clamp(line.List[depth - 1].Start, 0, TdxRichBody.MaxListStart);
            output.Add(new TdxEditorParagraph(line.Kind, line.HeadingLevel, Math.Min(line.QuoteDepth, MaxQuoteDepth),
                marker, Math.Max(depth - 1, 0), start, line.Runs, line.Payload));
        }
        return output;
    }

    /// <summary>
    /// The lines an editor's paragraphs hold. A list paragraph's ancestors
    /// are those of the paragraph before it, and a paragraph that continues a
    /// list at the same level and kind keeps that list's start, so adding an
    /// item never splits a list. Text the editor cannot have formatted (pasted
    /// from another app) has already been reduced to runs by the reader.
    /// </summary>
    public static IReadOnlyList<TdxBodyLine> ToLines(IReadOnlyList<TdxEditorParagraph> paragraphs)
    {
        var output = new List<TdxBodyLine>(paragraphs.Count);
        var previous = new List<TdxListLevel>();
        foreach (var paragraph in paragraphs)
        {
            var path = new List<TdxListLevel>();
            if (paragraph.Marker != TdxListMarker.None && paragraph.Kind is TdxLineKind.Paragraph)
            {
                var level = Math.Clamp(paragraph.ListLevel, 0, MaxListLevel);
                path.AddRange(previous.Take(level));
                while (path.Count < level) path.Add(new TdxListLevel(false));
                var ordered = paragraph.Marker == TdxListMarker.Numbered;
                path.Add(previous.Count > level && previous[level].Ordered == ordered
                    ? previous[level]
                    : new TdxListLevel(ordered, ordered ? Math.Clamp(paragraph.ListStart, 0, TdxRichBody.MaxListStart) : 1));
            }
            previous = path;
            output.Add(new TdxBodyLine(paragraph.Kind, paragraph.HeadingLevel, Math.Clamp(paragraph.QuoteDepth, 0, 8),
                EquatableArray<TdxListLevel>.From(path), paragraph.Runs, paragraph.Payload));
        }
        return output;
    }
}

/// <summary>
/// How the structure of a paragraph is kept in a rich text box's own paragraph
/// and font settings: heading levels in the font size, the quote depth and
/// the kind of line in four paragraph flags no one sets by hand. Reading is
/// deliberately tolerant: a size or flags that match nothing here read as a
/// plain paragraph, so formatting pasted from another app never becomes
/// structure.
/// </summary>
public static class TdxEditorCodes
{
    public const double BodySize = 14;

    private static readonly double[] HeadingSizes = [22, 19, 17, 16, 15, 14.5];

    public static double HeadingSize(int level) => HeadingSizes[Math.Clamp(level, 1, 6) - 1];

    /// <summary>The heading level whose size this is, or 0 when it is not one.</summary>
    public static int HeadingLevel(double size)
    {
        for (var index = 0; index < HeadingSizes.Length; index++)
        {
            if (Math.Abs(HeadingSizes[index] - size) < 0.2) return index + 1;
        }
        return 0;
    }

    /// <summary>The two flags (KeepTogether, KeepWithNext) that say how deeply a paragraph is quoted.</summary>
    public static (bool A, bool B) QuoteFlags(int depth) => Math.Clamp(depth, 0, 3) switch
    {
        0 => (false, false),
        1 => (true, false),
        2 => (false, true),
        _ => (true, true),
    };

    public static int QuoteDepth(bool a, bool b) => (a ? 1 : 0) + (b ? 2 : 0);

    /// <summary>The two flags (NoLineNumber, PageBreakBefore) that say what kind of line a paragraph is.</summary>
    public static (bool A, bool B) KindFlags(TdxLineKind kind) => kind switch
    {
        TdxLineKind.Code => (true, false),
        TdxLineKind.Rule => (false, true),
        TdxLineKind.Opaque => (true, true),
        _ => (false, false),
    };

    /// <summary>The kind the flags say, before a heading size is looked at.</summary>
    public static TdxLineKind Kind(bool a, bool b) => (a, b) switch
    {
        (true, false) => TdxLineKind.Code,
        (false, true) => TdxLineKind.Rule,
        (true, true) => TdxLineKind.Opaque,
        _ => TdxLineKind.Paragraph,
    };

    /// <summary>The text an editor shows for a rule.</summary>
    public static readonly string RuleText = new('─', 24);

    /// <summary>
    /// A paragraph read from the box: its flags, size and runs. A paragraph
    /// whose flags say a plain paragraph is a heading when its font size is a
    /// heading's.
    /// </summary>
    public static (TdxLineKind Kind, int HeadingLevel) Structure(bool kindA, bool kindB, double size)
    {
        var kind = Kind(kindA, kindB);
        if (kind != TdxLineKind.Paragraph) return (kind, 0);
        var level = HeadingLevel(size);
        return level > 0 ? (TdxLineKind.Heading, level) : (TdxLineKind.Paragraph, 0);
    }
}
