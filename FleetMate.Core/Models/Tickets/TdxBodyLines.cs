using System.Collections.Immutable;

namespace FleetMate.Core.Models.Tickets;

public enum TdxLineKind
{
    Paragraph,
    Heading,
    Code,
    Rule,

    /// <summary>A block rich text cannot edit (a table), carried through untouched in <see cref="TdxBodyLine.Payload"/>.</summary>
    Opaque,
}

/// <summary>One level of list nesting: bulleted or numbered, and the number a numbered list starts at.</summary>
public readonly record struct TdxListLevel(bool Ordered, int Start = 1);

/// <summary>
/// One paragraph of a body as a text editor holds it: the kind of line, the
/// quote depth and list nesting it sits in, and its text. A body converts to
/// and from a flat list of these, which is the shape a rich text box has.
/// </summary>
public sealed record TdxBodyLine(
    TdxLineKind Kind = TdxLineKind.Paragraph,
    int HeadingLevel = 0,
    int QuoteDepth = 0,
    EquatableArray<TdxListLevel> List = default,
    EquatableArray<TdxRun> Runs = default,
    TdxBlock? Payload = null)
{
    public string Text => string.Concat(Runs.Select(r => r.Text));

    /// <summary>What an opaque line says in the editor.</summary>
    public string Summary
    {
        get
        {
            if (Payload is not TdxTable table) return "Block that can’t be edited here";
            var rows = table.Rows.Count;
            var columns = table.ColumnCount;
            return $"Table, {rows} row{(rows == 1 ? "" : "s")} by {columns} column{(columns == 1 ? "" : "s")}. Not editable here; kept as it is.";
        }
    }
}

public sealed partial record TdxRichBody
{
    /// <summary>
    /// The body as lines, or null when it holds something lines cannot:
    /// <c>EditingBlockers(TdxEditMode.RichText)</c> says what. A table is one
    /// opaque line that carries the table.
    /// </summary>
    public IReadOnlyList<TdxBodyLine>? Lines
    {
        get
        {
            if (EditingBlockers(TdxEditMode.RichText).Count > 0) return null;
            var output = new List<TdxBodyLine>();
            AppendLines(Blocks, 0, ImmutableArray<TdxListLevel>.Empty, output);
            return output;
        }
    }

    private static void AppendLines(IEnumerable<TdxBlock> blocks, int quote, ImmutableArray<TdxListLevel> list, List<TdxBodyLine> output)
    {
        foreach (var block in blocks)
        {
            switch (block)
            {
                case TdxParagraph p:
                    output.Add(new TdxBodyLine(TdxLineKind.Paragraph, 0, quote, list, p.Runs));
                    break;
                case TdxHeading h:
                    output.Add(new TdxBodyLine(TdxLineKind.Heading, h.Level, quote, list, h.Runs));
                    break;
                case TdxCodeBlock c:
                    foreach (var line in c.Code.Split('\n'))
                    {
                        EquatableArray<TdxRun> runs = line.Length == 0 ? default : EquatableArray<TdxRun>.From([new TdxRun(line, TdxStyle.Code)]);
                        output.Add(new TdxBodyLine(TdxLineKind.Code, 0, quote, list, runs));
                    }
                    break;
                case TdxRule:
                    output.Add(new TdxBodyLine(TdxLineKind.Rule, 0, quote, list));
                    break;
                case TdxQuote q:
                    AppendLines(q.Blocks, quote + 1, list, output);
                    break;
                case TdxList value:
                {
                    var level = list.Add(new TdxListLevel(value.Ordered, value.Start));
                    foreach (var item in value.Items)
                    {
                        var rest = item.AsEnumerable();
                        if (item.Count > 0 && item[0] is TdxParagraph first)
                        {
                            output.Add(new TdxBodyLine(TdxLineKind.Paragraph, 0, quote, level, first.Runs));
                            rest = item.Skip(1);
                        }
                        else
                        {
                            output.Add(new TdxBodyLine(TdxLineKind.Paragraph, 0, quote, level));
                        }
                        AppendLines(rest, quote, level, output);
                    }
                    break;
                }
                case TdxTable:
                    output.Add(new TdxBodyLine(TdxLineKind.Opaque, 0, quote, list, default, block));
                    break;
                case TdxImageBlock:
                    break;
            }
        }
    }

    /// <summary>
    /// A body from lines, as an editor's text reads back. Consecutive code
    /// lines are one code block, consecutive quoted lines one quote, and list
    /// lines nest by their level; whitespace in text is collapsed and bare
    /// addresses are linked, the way parsed HTML is.
    /// </summary>
    public static TdxRichBody FromLines(IReadOnlyList<TdxBodyLine> lines) =>
        new(BlocksFrom(lines, 0, lines.Count, 0).AsEquatable());

    private static List<TdxBlock> BlocksFrom(IReadOnlyList<TdxBodyLine> lines, int start, int end, int quote)
    {
        var output = new List<TdxBlock>();
        var index = start;
        while (index < end)
        {
            var line = lines[index];
            if (line.QuoteDepth > quote)
            {
                var stop = index;
                while (stop < end && lines[stop].QuoteDepth > quote) stop++;
                output.Add(new TdxQuote(BlocksFrom(lines, index, stop, quote + 1).AsEquatable()));
                index = stop;
            }
            else if (line.List.Count > 0)
            {
                var stop = index;
                while (stop < end && lines[stop].QuoteDepth == quote && lines[stop].List.Count > 0) stop++;
                var cursor = index;
                while (cursor < stop)
                {
                    var (list, next) = ReadList(lines, cursor, stop, 0);
                    output.Add(list);
                    cursor = next;
                }
                index = stop;
            }
            else
            {
                switch (line.Kind)
                {
                    case TdxLineKind.Heading:
                        output.Add(new TdxHeading(Math.Min(Math.Max(line.HeadingLevel, 1), 6), Tidy(line.Runs)));
                        index++;
                        break;
                    case TdxLineKind.Code:
                    {
                        var code = new List<string>();
                        while (index < end && lines[index].QuoteDepth == quote && lines[index].List.Count == 0
                            && lines[index].Kind == TdxLineKind.Code)
                        {
                            code.Add(lines[index].Text);
                            index++;
                        }
                        output.Add(new TdxCodeBlock(string.Join("\n", code)));
                        break;
                    }
                    case TdxLineKind.Rule:
                        output.Add(new TdxRule());
                        index++;
                        break;
                    case TdxLineKind.Opaque:
                        if (line.Payload is { } payload) output.Add(payload);
                        index++;
                        break;
                    default:
                        output.Add(new TdxParagraph(Tidy(line.Runs)));
                        index++;
                        break;
                }
            }
        }
        return output;
    }

    /// <summary>A line's runs as a paragraph's: line breaks marked for the whitespace pass, which collapses spaces, links bare addresses and merges runs.</summary>
    private static EquatableArray<TdxRun> Tidy(EquatableArray<TdxRun> runs) =>
        FinalizeRuns(runs.Select(r => new TdxRun(r.Text.Replace('\n', HardBreak), r.Style, r.Link)));

    /// <summary>Runs as the parser would settle them: whitespace collapsed, addresses linked, neighbours merged.</summary>
    internal static EquatableArray<TdxRun> FinalizeRuns(IEnumerable<TdxRun> runs) =>
        new TdxBlockWalker(null).Finalize(runs.ToList()).AsEquatable();

    /// <summary>One list at nesting <paramref name="level"/>, starting at <paramref name="from"/>: its items, with the deeper lines after each item as that item's nested lists.</summary>
    private static (TdxList List, int Next) ReadList(IReadOnlyList<TdxBodyLine> lines, int from, int end, int level)
    {
        var first = lines[from].List[level];
        var items = new List<List<TdxBlock>>();
        var index = from;
        while (index < end)
        {
            var line = lines[index];
            if (line.List.Count <= level || line.List[level] != first) break;
            if (line.List.Count == level + 1)
            {
                items.Add([new TdxParagraph(Tidy(line.Runs))]);
                index++;
            }
            else
            {
                // Deeper lines before any item at this level belong to an empty item.
                if (items.Count == 0) items.Add([new TdxParagraph(default)]);
                index = AppendNested(lines, index, end, level, first, items[^1]);
                continue;
            }
            index = AppendNested(lines, index, end, level, first, items[^1]);
        }
        var start = Math.Min(Math.Max(first.Start, 0), TdxRichBody.MaxListStart);
        var result = new TdxList(first.Ordered, start,
            items.Select(i => i.AsEquatable()).ToImmutableArray());
        return (result, index);
    }

    private static int AppendNested(IReadOnlyList<TdxBodyLine> lines, int index, int end, int level, TdxListLevel first, List<TdxBlock> item)
    {
        var cursor = index;
        while (cursor < end && lines[cursor].List.Count > level + 1 && lines[cursor].List[level] == first)
        {
            var (nested, next) = ReadList(lines, cursor, end, level + 1);
            item.Add(nested);
            cursor = next;
        }
        return cursor;
    }

    /// <summary>
    /// The body with what rich text cannot hold turned into text it can: each
    /// table row becomes a paragraph of its cells, and images are dropped.
    /// For content pasted or quoted from elsewhere.
    /// </summary>
    public TdxRichBody FlattenedForRichText() => new(Flatten(Blocks).AsEquatable());

    private static List<TdxBlock> Flatten(IEnumerable<TdxBlock> blocks)
    {
        var output = new List<TdxBlock>();
        foreach (var block in blocks)
        {
            switch (block)
            {
                case TdxTable table:
                    foreach (var row in table.Rows)
                    {
                        var runs = row.Cells.SelectMany(c => c.Runs.Append(new TdxRun("  ")));
                        output.Add(new TdxParagraph(FinalizeRuns(runs)));
                    }
                    break;
                case TdxImageBlock:
                    break;
                case TdxQuote q:
                    output.Add(new TdxQuote(Flatten(q.Blocks).AsEquatable()));
                    break;
                case TdxList list:
                    output.Add(new TdxList(list.Ordered, list.Start,
                        list.Items.Select(item => Flatten(item).AsEquatable()).ToImmutableArray()));
                    break;
                default:
                    output.Add(block);
                    break;
            }
        }
        return output;
    }
}
