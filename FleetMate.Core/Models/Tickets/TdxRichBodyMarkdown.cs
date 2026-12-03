using System.Text;

namespace FleetMate.Core.Models.Tickets;

public sealed partial record TdxRichBody
{
    /// <summary>Longest Markdown the parser will take, in characters.</summary>
    public const int MaxMarkdownLength = 200_000;

    /// <summary>
    /// The body as Markdown: headings, bold, italic, strikethrough, inline
    /// code, code blocks, links, ordered and unordered lists with nesting,
    /// block quotes, rules and pipe tables. <see cref="ParseMarkdown"/> reads
    /// it back to the same body for everything
    /// <c>EditingBlockers(TdxEditMode.Markdown)</c> does not list.
    /// </summary>
    public string Markdown => string.Join("\n", TdxMarkdownWriter.Lines(Blocks));

    /// <summary>
    /// Parse Markdown into a body. Null when the input is too large. Text that
    /// is not Markdown syntax is plain text; nothing is ever treated as HTML,
    /// so a tag typed in Markdown stays text.
    /// </summary>
    public static TdxRichBody? ParseMarkdown(string? markdown)
    {
        markdown ??= "";
        if (markdown.Length > MaxMarkdownLength) return null;
        var normalized = markdown.Replace("\r\n", "\n").Replace('\r', '\n');
        var lines = normalized.Split('\n').Select(TdxMarkdownReader.ExpandTabs).ToList();
        return new TdxRichBody(TdxMarkdownReader.Blocks(lines, 0, lines.Count, 0).AsEquatable());
    }
}

internal static class TdxBlockListExtensions
{
    public static EquatableArray<TdxBlock> AsEquatable(this List<TdxBlock> blocks) =>
        System.Collections.Immutable.ImmutableArray.CreateRange(blocks);
}

internal static class TdxMarkdownWriter
{
    public static List<string> Lines(IEnumerable<TdxBlock> blocks)
    {
        var output = new List<string>();
        foreach (var block in blocks)
        {
            var rendered = Lines(block);
            if (rendered.Count == 0) continue;
            if (output.Count > 0) output.Add("");
            output.AddRange(rendered);
        }
        return output;
    }

    private static List<string> Lines(TdxBlock block)
    {
        switch (block)
        {
            case TdxParagraph p:
                return p.Runs.Count == 0 ? ["&nbsp;"] : [.. Inline(p.Runs).Split('\n')];
            case TdxHeading h:
                return [new string('#', Math.Min(Math.Max(h.Level, 1), 6)) + " " + Inline(h.Runs).Replace('\n', ' ')];
            case TdxCodeBlock c:
            {
                var fence = new string('`', Math.Max(3, LongestBacktickRun(c.Code) + 1));
                return [fence, .. c.Code.Split('\n'), fence];
            }
            case TdxList list:
                return ListLines(list);
            case TdxQuote q:
                return Lines(q.Blocks).Select(l => l.Length == 0 ? ">" : "> " + l).ToList();
            case TdxTable t:
                return TableLines(t);
            case TdxRule:
                return ["---"];
            default:
                return [];
        }
    }

    private static int LongestBacktickRun(string text)
    {
        int longest = 0, current = 0;
        foreach (var c in text)
        {
            if (c == '`') { current++; longest = Math.Max(longest, current); }
            else current = 0;
        }
        return longest;
    }

    private static List<string> ListLines(TdxList list)
    {
        var output = new List<string>();
        for (var index = 0; index < list.Items.Count; index++)
        {
            var item = list.Items[index];
            var marker = list.Ordered ? $"{list.Start + index}. " : "- ";
            var indent = new string(' ', marker.Length);
            var body = new List<string>();
            for (var blockIndex = 0; blockIndex < item.Count; blockIndex++)
            {
                var rendered = Lines(item[blockIndex]);
                if (rendered.Count == 0) continue;
                // A nested list follows its paragraph directly; other blocks are separated by a blank line.
                if (blockIndex > 0 && item[blockIndex] is not TdxList) body.Add("");
                body.AddRange(rendered);
            }
            if (body.Count == 0) body.Add("");
            output.Add(marker + body[0]);
            foreach (var line in body.Skip(1)) output.Add(line.Length == 0 ? "" : indent + line);
        }
        return output;
    }

    private static List<string> TableLines(TdxTable table)
    {
        static string Row(IEnumerable<string> cells) => "| " + string.Join(" | ", cells) + " |";
        if (table.Rows.Count == 0) return [];
        var header = table.Rows[0];
        var columns = table.ColumnCount;
        var alignments = Enumerable.Repeat(TdxAlignment.Leading, columns).ToArray();
        for (var i = 0; i < header.Cells.Count && i < columns; i++) alignments[i] = header.Cells[i].Alignment;
        var rule = alignments.Select(a => a switch
        {
            TdxAlignment.Center => ":---:",
            TdxAlignment.Trailing => "---:",
            _ => "---",
        });
        var output = new List<string> { Row(header.Cells.Select(CellText)), Row(rule) };
        foreach (var body in table.Rows.Skip(1)) output.Add(Row(body.Cells.Select(CellText)));
        return output;
    }

    private static string CellText(TdxCell cell)
    {
        var text = Inline(cell.Runs, true).Replace('\n', ' ');
        return text.Length == 0 ? " " : text;
    }

    // Inline

    private enum Emphasis
    {
        Bold,
        Italic,
        Strike,
    }

    private static string Delimiter(Emphasis e) => e switch
    {
        Emphasis.Bold => "**",
        Emphasis.Italic => "*",
        _ => "~~",
    };

    private static List<Emphasis> EmphasisOf(TdxStyle style)
    {
        var list = new List<Emphasis>();
        if (style.HasFlag(TdxStyle.Bold)) list.Add(Emphasis.Bold);
        if (style.HasFlag(TdxStyle.Italic)) list.Add(Emphasis.Italic);
        if (style.HasFlag(TdxStyle.Strikethrough)) list.Add(Emphasis.Strike);
        return list;
    }

    /// <summary>
    /// Runs as Markdown. Emphasis is opened and closed in one fixed order so
    /// neighbouring runs share delimiters, and an emphasis that closes right
    /// before another opens is separated by an empty HTML comment so the
    /// delimiters cannot run together.
    /// </summary>
    public static string Inline(IReadOnlyList<TdxRun> runs, bool inTable = false)
    {
        var sb = new StringBuilder();
        var open = new List<Emphasis>();
        var atLineStart = true;
        var lastWasCloser = false;

        void CloseAll(int count)
        {
            while (open.Count > count)
            {
                var last = open[^1];
                open.RemoveAt(open.Count - 1);
                sb.Append(Delimiter(last));
                lastWasCloser = true;
            }
        }

        for (var index = 0; index < runs.Count; index++)
        {
            var run = runs[index];
            var target = EmphasisOf(run.Style);
            var common = 0;
            while (common < open.Count && common < target.Count && open[common] == target[common]) common++;
            CloseAll(common);
            foreach (var emphasis in target.Skip(common))
            {
                if (lastWasCloser) sb.Append("<!---->");
                sb.Append(Delimiter(emphasis));
                open.Add(emphasis);
                lastWasCloser = false;
            }
            char? before = index > 0 && runs[index - 1].Text.Length > 0 ? runs[index - 1].Text[^1] : null;
            char? after = index + 1 < runs.Count && runs[index + 1].Text.Length > 0 ? runs[index + 1].Text[0] : null;
            var segments = run.Text.Split('\n');
            for (var s = 0; s < segments.Length; s++)
            {
                if (s > 0)
                {
                    sb.Append("\\\n");
                    atLineStart = true;
                }
                if (segments[s].Length == 0) continue;
                sb.Append(Piece(segments[s], run, atLineStart, inTable,
                    segments.Length == 1 && IsBoundary(before) && IsBoundary(after)));
                atLineStart = false;
                lastWasCloser = false;
            }
        }
        CloseAll(0);
        return sb.ToString();
    }

    /// <summary>A character that cannot run on into a bare address: a space, a line break, or nothing at all.</summary>
    private static bool IsBoundary(char? c) => c is null || c == ' ' || c == '\n';

    private static string Piece(string text, TdxRun run, bool atLineStart, bool inTable, bool bareAllowed)
    {
        var href = TdxHtmlWriter.SafeLink(run.Link);
        // An address that reads back as the same link needs no brackets.
        if (bareAllowed && run.Style == TdxStyle.None && href is not null && (href == text || href == "mailto:" + text))
        {
            var detected = TdxHtmlText.LinkRuns(text);
            if (detected.Count == 1 && Equals(detected[0].Link, run.Link)) return Escape(text, atLineStart, inTable);
        }
        string content = run.Style.HasFlag(TdxStyle.Code)
            ? CodeSpan(text, inTable)
            : Escape(text, atLineStart && run.Link is null, inTable);
        if (href is not null)
        {
            var destination = href.Replace("\\", "\\\\").Replace("(", "\\(").Replace(")", "\\)");
            content = $"[{content}]({destination})";
        }
        return content;
    }

    private static string CodeSpan(string text, bool inTable)
    {
        var fence = new string('`', LongestBacktickRun(text) + 1);
        var body = inTable ? text.Replace("|", "\\|") : text;
        if (body.StartsWith('`') || body.EndsWith('`') || body.StartsWith(' ') || body.EndsWith(' ')) body = " " + body + " ";
        return fence + body + fence;
    }

    /// <summary>Backslash-escape what Markdown would read as syntax, and a block marker at the start of a line.</summary>
    public static string Escape(string text, bool atLineStart, bool inTable)
    {
        var sb = new StringBuilder(text.Length + 8);
        var index = 0;
        if (atLineStart && text.Length > 0)
        {
            if ("#>-+|=".Contains(text[0]))
            {
                sb.Append('\\');
            }
            else
            {
                var digits = 0;
                while (digits < text.Length && text[digits] >= '0' && text[digits] <= '9') digits++;
                if (digits > 0 && digits < text.Length && (text[digits] == '.' || text[digits] == ')'))
                {
                    sb.Append(text, 0, digits).Append('\\');
                    index = digits;
                }
            }
        }
        for (; index < text.Length; index++)
        {
            var c = text[index];
            if ("\\*_`[]<&~".Contains(c) || (inTable && c == '|')) sb.Append('\\');
            sb.Append(c);
        }
        return sb.ToString();
    }
}

internal static class TdxMarkdownReader
{
    private const int MaxDepth = 24;
    private const int MaxTableRows = 500;
    private const char HardBreak = TdxRichBody.HardBreak;
    private static readonly TdxBlockWalker Finalizer = new(null);

    public static string ExpandTabs(string line)
    {
        if (!line.Contains('\t')) return line;
        var sb = new StringBuilder();
        var column = 0;
        foreach (var c in line)
        {
            if (c == '\t')
            {
                var spaces = 4 - column % 4;
                sb.Append(' ', spaces);
                column += spaces;
            }
            else
            {
                sb.Append(c);
                column++;
            }
        }
        return sb.ToString();
    }

    private static List<TdxRun> Finalize(List<TdxRun> runs) => Finalizer.Finalize(runs);

    // Line helpers

    private static int Indent(string line)
    {
        var n = 0;
        while (n < line.Length && line[n] == ' ') n++;
        return n;
    }

    private static bool IsBlank(string line) => Indent(line) == line.Length;

    private static string StripIndent(string line, int count)
    {
        var n = 0;
        while (n < count && n < line.Length && line[n] == ' ') n++;
        return line[n..];
    }

    private readonly record struct Fence(char Char, int Count, string Rest);

    private static Fence? FenceOf(string line)
    {
        var lead = Indent(line);
        if (lead > 3 || lead >= line.Length) return null;
        var first = line[lead];
        if (first != '`' && first != '~') return null;
        var count = 0;
        while (lead + count < line.Length && line[lead + count] == first) count++;
        if (count < 3) return null;
        var rest = line[(lead + count)..];
        if (first == '`' && rest.Contains('`')) return null;
        return new Fence(first, count, rest);
    }

    private static (int Level, string Text)? HeadingOf(string line)
    {
        var lead = Indent(line);
        if (lead > 3) return null;
        var hashes = 0;
        while (lead + hashes < line.Length && line[lead + hashes] == '#') hashes++;
        if (hashes < 1 || hashes > 6) return null;
        var rest = line[(lead + hashes)..];
        if (rest.Length > 0 && rest[0] != ' ') return null;
        var trimmed = rest.TrimStart(' ').TrimEnd(' ');
        var closing = 0;
        while (closing < trimmed.Length && trimmed[trimmed.Length - 1 - closing] == '#') closing++;
        if (closing > 0)
        {
            var before = trimmed[..^closing];
            if (before.Length == 0 || before[^1] == ' ') return (hashes, before.TrimEnd(' '));
        }
        return (hashes, trimmed);
    }

    private static bool IsRule(string line)
    {
        if (Indent(line) > 3) return false;
        var body = line.Replace(" ", "");
        if (body.Length < 3) return false;
        var first = body[0];
        if (first != '-' && first != '*' && first != '_') return false;
        return body.All(c => c == first);
    }

    private static bool IsQuote(string line)
    {
        var lead = Indent(line);
        return lead <= 3 && lead < line.Length && line[lead] == '>';
    }

    private sealed record ListMarker(int Indent, bool Ordered, int Number, char Kind, int ContentIndent, string Rest);

    private static ListMarker? MarkerOf(string line)
    {
        var lead = Indent(line);
        if (lead > 3 || lead >= line.Length) return null;
        var body = line[lead..];
        var first = body[0];
        int markerWidth;
        var ordered = false;
        var number = 1;
        var kind = first;
        if (first is '-' or '+' or '*')
        {
            markerWidth = 1;
        }
        else if (first >= '0' && first <= '9')
        {
            var digits = 0;
            while (digits < body.Length && body[digits] >= '0' && body[digits] <= '9') digits++;
            if (digits > 9 || digits >= body.Length) return null;
            var delimiter = body[digits];
            if (delimiter != '.' && delimiter != ')') return null;
            markerWidth = digits + 1;
            ordered = true;
            number = int.Parse(body[..digits], System.Globalization.CultureInfo.InvariantCulture);
            kind = delimiter;
        }
        else
        {
            return null;
        }
        var afterMarker = body[markerWidth..];
        if (afterMarker.Length > 0 && afterMarker[0] != ' ') return null;
        var spaces = 0;
        while (spaces < afterMarker.Length && afterMarker[spaces] == ' ') spaces++;
        var rest = afterMarker[spaces..];
        if (rest.Length == 0) return new ListMarker(lead, ordered, number, kind, lead + markerWidth + 1, rest);
        var gap = spaces > 4 ? 1 : spaces;
        var restStart = spaces > 4 ? afterMarker[1..] : rest;
        return new ListMarker(lead, ordered, number, kind, lead + markerWidth + gap, restStart);
    }

    /// <summary>A table's delimiter row: optional edge pipes, cells of dashes with optional colons.</summary>
    private static bool IsDelimiterRow(string line)
    {
        if (!line.Contains('-')) return false;
        var i = 0;
        var n = line.Length;
        var lead = 0;
        while (i < n && line[i] == ' ' && lead < 3) { i++; lead++; }
        if (i < n && line[i] == '|') i++;
        while (i < n && line[i] == ' ') i++;
        while (true)
        {
            if (i < n && line[i] == ':') i++;
            var dashes = 0;
            while (i < n && line[i] == '-') { i++; dashes++; }
            if (dashes == 0) return false;
            if (i < n && line[i] == ':') i++;
            while (i < n && line[i] == ' ') i++;
            if (i >= n) return true;
            if (line[i] != '|') return false;
            i++;
            while (i < n && line[i] == ' ') i++;
            if (i >= n) return true;
        }
    }

    private static List<string> SplitCells(string line)
    {
        var cells = new List<string>();
        var current = new StringBuilder();
        var escaped = false;
        foreach (var c in line)
        {
            if (escaped)
            {
                // Keep the escape for everything but a pipe, which the cell text no longer needs.
                if (c == '|') current.Append('|');
                else current.Append('\\').Append(c);
                escaped = false;
            }
            else if (c == '\\')
            {
                escaped = true;
            }
            else if (c == '|')
            {
                cells.Add(current.ToString());
                current.Clear();
            }
            else
            {
                current.Append(c);
            }
        }
        if (escaped) current.Append('\\');
        cells.Add(current.ToString());
        var trimmed = cells.Select(c => c.Trim(' ', '\t')).ToList();
        if (line.TrimStart(' ').StartsWith('|') && trimmed.Count > 0) trimmed.RemoveAt(0);
        if (line.EndsWith('|') && !(line.Length >= 2 && line[^2] == '\\') && trimmed.Count > 0) trimmed.RemoveAt(trimmed.Count - 1);
        return trimmed;
    }

    private static bool StartsBlock(List<string> lines, int end, int index)
    {
        var line = lines[index];
        if (FenceOf(line) is not null || HeadingOf(line) is not null || IsRule(line) || IsQuote(line)) return true;
        if (MarkerOf(line) is { Rest.Length: > 0 }) return true;
        return line.Contains('|') && index + 1 < end && IsDelimiterRow(lines[index + 1]);
    }

    // Blocks

    public static List<TdxBlock> Blocks(List<string> lines, int start, int end, int depth)
    {
        var output = new List<TdxBlock>();
        var index = start;
        while (index < end)
        {
            var line = lines[index];
            if (IsBlank(line))
            {
                index++;
                continue;
            }
            if (depth >= MaxDepth)
            {
                // Too deeply nested to trust: the rest is plain text.
                var text = string.Join(" ", lines.Skip(index).Take(end - index).Select(l => l.Trim(' ', '\t')));
                output.Add(Paragraph(text));
                break;
            }
            if (FenceOf(line) is { } open)
            {
                var code = new List<string>();
                index++;
                while (index < end)
                {
                    var candidate = lines[index];
                    if (FenceOf(candidate) is { } close && close.Char == open.Char && close.Count >= open.Count
                        && close.Rest.All(c => c == ' '))
                    {
                        index++;
                        break;
                    }
                    code.Add(StripIndent(candidate, Indent(line)));
                    index++;
                }
                output.Add(new TdxCodeBlock(string.Join("\n", code)));
                continue;
            }
            if (HeadingOf(line) is { } heading)
            {
                output.Add(new TdxHeading(heading.Level, Finalize(InlineRuns(heading.Text)).AsEquatable()));
                index++;
                continue;
            }
            if (IsRule(line))
            {
                output.Add(new TdxRule());
                index++;
                continue;
            }
            if (IsQuote(line))
            {
                var inner = new List<string>();
                while (index < end && IsQuote(lines[index]))
                {
                    var body = lines[index].TrimStart(' ')[1..];
                    if (body.StartsWith(' ')) body = body[1..];
                    inner.Add(body);
                    index++;
                }
                output.Add(new TdxQuote(Blocks(inner, 0, inner.Count, depth + 1).AsEquatable()));
                continue;
            }
            if (MarkerOf(line) is { } marker)
            {
                var (list, next) = ReadList(lines, index, end, marker, depth);
                output.Add(list);
                index = next;
                continue;
            }
            if (line.Contains('|') && index + 1 < end && IsDelimiterRow(lines[index + 1]))
            {
                var headerCells = SplitCells(line);
                var delimiterCells = SplitCells(lines[index + 1]);
                if (headerCells.Count == delimiterCells.Count && headerCells.Count > 0)
                {
                    var rows = new List<List<string>>();
                    var next = index + 2;
                    while (next < end && !IsBlank(lines[next]) && (lines[next].Contains('|') || !StartsBlock(lines, end, next)))
                    {
                        var cells = SplitCells(lines[next]);
                        while (cells.Count < headerCells.Count) cells.Add("");
                        rows.Add(cells.Take(headerCells.Count).ToList());
                        next++;
                        if (rows.Count >= MaxTableRows) break;
                    }
                    output.Add(BuildTable(headerCells, delimiterCells, rows));
                    index = next;
                    continue;
                }
            }
            // A paragraph runs until a blank line or the start of another block.
            var para = new List<string>();
            var stop = index;
            while (stop < end && !IsBlank(lines[stop]))
            {
                if (stop > index && StartsBlock(lines, end, stop)) break;
                para.Add(lines[stop]);
                stop++;
            }
            output.Add(Paragraph(JoinParagraph(para)));
            index = stop;
        }
        return output;
    }

    /// <summary>Lines of a paragraph with its soft breaks as spaces and its hard breaks (a trailing backslash or two spaces) as line separators.</summary>
    private static string JoinParagraph(List<string> lines)
    {
        var sb = new StringBuilder();
        for (var index = 0; index < lines.Count; index++)
        {
            var line = lines[index].TrimStart(' ');
            if (index < lines.Count - 1)
            {
                var hard = line.EndsWith("  ", StringComparison.Ordinal);
                var trimmed = line.TrimEnd(' ');
                if (trimmed.EndsWith('\\'))
                {
                    var backslashes = 0;
                    while (backslashes < trimmed.Length && trimmed[trimmed.Length - 1 - backslashes] == '\\') backslashes++;
                    if (backslashes % 2 == 1)
                    {
                        hard = true;
                        trimmed = trimmed[..^1];
                    }
                }
                sb.Append(trimmed).Append(hard ? HardBreak : ' ');
            }
            else
            {
                sb.Append(line.TrimEnd(' '));
            }
        }
        return sb.ToString();
    }

    private static TdxBlock Paragraph(string text)
    {
        if (text.Trim(' ', '\t') == "&nbsp;") return new TdxParagraph(default);
        return new TdxParagraph(Finalize(InlineRuns(text)).AsEquatable());
    }

    private static (TdxList, int) ReadList(List<string> lines, int start, int end, ListMarker first, int depth)
    {
        var items = new List<EquatableArray<TdxBlock>>();
        var index = start;
        var marker = first;
        while (true)
        {
            var itemLines = new List<string> { marker.Rest };
            var next = index + 1;
            var pendingBlank = 0;
            while (next < end)
            {
                var line = lines[next];
                if (IsBlank(line))
                {
                    pendingBlank++;
                    next++;
                    continue;
                }
                if (Indent(line) >= marker.ContentIndent)
                {
                    for (var b = 0; b < pendingBlank; b++) itemLines.Add("");
                    pendingBlank = 0;
                    itemLines.Add(StripIndent(line, marker.ContentIndent));
                    next++;
                    continue;
                }
                if (pendingBlank == 0 && !StartsBlock(lines, end, next) && MarkerOf(line) is null)
                {
                    // Lazy continuation of the item's paragraph.
                    itemLines.Add(line.TrimStart(' '));
                    next++;
                    continue;
                }
                break;
            }
            items.Add(Blocks(itemLines, 0, itemLines.Count, depth + 1).AsEquatable());
            index = next;
            if (index >= end || MarkerOf(lines[index]) is not { } following || IsRule(lines[index])
                || following.Ordered != first.Ordered || following.Kind != first.Kind)
            {
                break;
            }
            marker = following;
        }
        var startNumber = Math.Min(Math.Max(first.Number, 0), TdxRichBody.MaxListStart);
        return (new TdxList(first.Ordered, startNumber, System.Collections.Immutable.ImmutableArray.CreateRange(items)), index);
    }

    private static TdxTable BuildTable(List<string> header, List<string> delimiter, List<List<string>> rows)
    {
        var alignments = delimiter.Select(cell =>
        {
            var left = cell.StartsWith(':');
            var right = cell.EndsWith(':');
            if (left && right) return TdxAlignment.Center;
            return right ? TdxAlignment.Trailing : TdxAlignment.Leading;
        }).ToList();

        TdxCell Cell(string text, int index, bool isHeader) =>
            new(Finalize(InlineRuns(text)).AsEquatable(), isHeader, alignments[index], 1);

        var output = new List<TdxRow>
        {
            new(System.Collections.Immutable.ImmutableArray.CreateRange(header.Select((t, i) => Cell(t, i, true))), true),
        };
        foreach (var row in rows)
        {
            output.Add(new TdxRow(System.Collections.Immutable.ImmutableArray.CreateRange(row.Select((t, i) => Cell(t, i, false))), false));
        }
        return new TdxTable(default, System.Collections.Immutable.ImmutableArray.CreateRange(output), header.Count);
    }

    // Inline

    private abstract class Node;

    private sealed class TextNode(string text) : Node
    {
        public string Text { get; } = text;
    }

    private sealed class CodeNode(string text) : Node
    {
        public string Text { get; } = text;
    }

    private sealed class LinkNode(List<TdxRun> runs, Uri? url) : Node
    {
        public List<TdxRun> Runs { get; } = runs;

        public Uri? Url { get; } = url;
    }

    private sealed class DelimiterNode(char ch, int count, bool canOpen, bool canClose) : Node
    {
        public char Char { get; } = ch;

        public int Count { get; set; } = count;

        public bool CanOpen { get; set; } = canOpen;

        public bool CanClose { get; set; } = canClose;
    }

    private sealed class BreakNode : Node;

    private sealed record Span(int From, int To, TdxStyle Style);

    /// <summary>
    /// Bounds the scanning a hostile line can cause: every look-ahead for a
    /// closing bracket or backtick spends from it, and past the limit those
    /// look-aheads stop finding anything. Emphasis pairing is skipped when a
    /// line holds too many delimiters.
    /// </summary>
    private sealed class Budget
    {
        public int Remaining = 100_000;
    }

    private const int MaxDelimiters = 2_000;
    private const int MaxLinkScan = 4_000;

    private static bool IsPunctuation(char c) => char.IsPunctuation(c) || char.IsSymbol(c);

    private static bool IsAsciiPunctuation(char c) => c < 128 && IsPunctuation(c);

    /// <summary>
    /// Runs for inline Markdown text (soft breaks already spaces, hard breaks
    /// the line separator). Not yet whitespace-collapsed or linked: callers
    /// pass the result through Finalize.
    /// </summary>
    private static List<TdxRun> InlineRuns(string text) => InlineRuns(text, 0, new Budget());

    private static List<TdxRun> InlineRuns(string text, int depth, Budget budget)
    {
        var chars = text;
        var nodes = new List<Node>();
        var buffer = new StringBuilder();
        var delimiterCount = 0;
        void Flush()
        {
            if (buffer.Length == 0) return;
            nodes.Add(new TextNode(buffer.ToString()));
            buffer.Clear();
        }
        var i = 0;
        while (i < chars.Length)
        {
            var c = chars[i];
            if (c == '\\' && i + 1 < chars.Length && IsAsciiPunctuation(chars[i + 1]))
            {
                buffer.Append(chars[i + 1]);
                i += 2;
            }
            else if (c == HardBreak)
            {
                Flush();
                nodes.Add(new BreakNode());
                i++;
            }
            else if (c == '`')
            {
                var run = RunLength(chars, i, '`');
                var close = ClosingBackticks(chars, i + run, run, budget);
                if (close >= 0)
                {
                    Flush();
                    var body = chars.Substring(i + run, close - (i + run));
                    if (body.Length >= 2 && body[0] == ' ' && body[^1] == ' ' && !body.All(x => x == ' '))
                    {
                        body = body[1..^1];
                    }
                    nodes.Add(new CodeNode(body));
                    i = close + run;
                }
                else
                {
                    buffer.Append('`', run);
                    i += run;
                }
            }
            else if (c == '<')
            {
                if (string.CompareOrdinal(chars, i, "<!---->", 0, 7) == 0)
                {
                    i += 7;
                }
                else if (AutolinkEnd(chars, i) is var end and >= 0)
                {
                    Flush();
                    var address = chars.Substring(i + 1, end - i - 1);
                    nodes.Add(new LinkNode([new TdxRun(address)], TdxHtmlText.LinkTarget(address, null)));
                    i = end + 1;
                }
                else
                {
                    buffer.Append(c);
                    i++;
                }
            }
            else if (c == '[' && depth < 8 && ParseLink(chars, i, depth, budget) is { } link)
            {
                Flush();
                nodes.Add(link.Node);
                i = link.End;
            }
            else if (c == '*' || c == '_' || c == '~')
            {
                var run = RunLength(chars, i, c);
                if (c == '~' && run != 2)
                {
                    buffer.Append(c, run);
                    i += run;
                    continue;
                }
                char? before = i > 0 ? chars[i - 1] : null;
                char? after = i + run < chars.Length ? chars[i + run] : null;
                var nextIsSpace = after is null || char.IsWhiteSpace(after.Value);
                var prevIsSpace = before is null || char.IsWhiteSpace(before.Value);
                var canOpen = !nextIsSpace;
                var canClose = !prevIsSpace;
                if (c == '_')
                {
                    // An underscore inside a word is not emphasis.
                    canOpen = canOpen && (before is null || char.IsWhiteSpace(before.Value) || IsPunctuation(before.Value));
                    canClose = canClose && (after is null || char.IsWhiteSpace(after.Value) || IsPunctuation(after.Value));
                }
                Flush();
                nodes.Add(new DelimiterNode(c, run, canOpen, canClose));
                delimiterCount++;
                i += run;
            }
            else
            {
                buffer.Append(c);
                i++;
            }
        }
        Flush();
        return Assemble(nodes, delimiterCount <= MaxDelimiters);
    }

    private static int RunLength(string s, int from, char c)
    {
        var n = 0;
        while (from + n < s.Length && s[from + n] == c) n++;
        return n;
    }

    private static int ClosingBackticks(string chars, int from, int count, Budget budget)
    {
        var i = from;
        while (i < chars.Length && budget.Remaining > 0)
        {
            if (chars[i] == '`')
            {
                var run = RunLength(chars, i, '`');
                if (run == count) return i;
                i += run;
                budget.Remaining -= run;
            }
            else
            {
                i++;
                budget.Remaining--;
            }
        }
        return -1;
    }

    private static int AutolinkEnd(string chars, int from)
    {
        if (from + 1 >= chars.Length) return -1;
        var i = from + 1;
        var scheme = 0;
        while (i + scheme < chars.Length && char.IsLetter(chars[i + scheme])) scheme++;
        if (scheme == 0 || i + scheme >= chars.Length || chars[i + scheme] != ':') return -1;
        var name = chars.Substring(i, scheme).ToLowerInvariant();
        if (name is not ("http" or "https" or "mailto")) return -1;
        var limit = Math.Min(chars.Length, i + MaxLinkScan);
        while (i < limit)
        {
            if (chars[i] == '>') return i;
            if (char.IsWhiteSpace(chars[i]) || chars[i] == '<') return -1;
            i++;
        }
        return -1;
    }

    private sealed record ParsedLink(LinkNode Node, int End);

    private static ParsedLink? ParseLink(string chars, int from, int depth, Budget budget)
    {
        var i = from + 1;
        var nesting = 1;
        var limit = Math.Min(chars.Length, from + MaxLinkScan);
        while (i < limit && budget.Remaining > 0)
        {
            var c = chars[i];
            budget.Remaining--;
            if (c == '\\') { i += 2; continue; }
            if (c == '`')
            {
                var run = RunLength(chars, i, '`');
                var close = ClosingBackticks(chars, i + run, run, budget);
                i = close >= 0 ? close + run : i + run;
                continue;
            }
            if (c == '[') nesting++;
            if (c == ']')
            {
                nesting--;
                if (nesting == 0) break;
            }
            i++;
        }
        if (i >= chars.Length || chars[i] != ']' || i + 1 >= chars.Length || chars[i + 1] != '(') return null;
        var textEnd = i;
        var j = i + 2;
        while (j < chars.Length && chars[j] == ' ') j++;
        var destination = new StringBuilder();
        if (j < chars.Length && chars[j] == '<')
        {
            j++;
            while (j < chars.Length && chars[j] != '>' && chars[j] != '<' && destination.Length < MaxLinkScan && budget.Remaining-- > 0)
            {
                destination.Append(chars[j]);
                j++;
            }
            if (j >= chars.Length || chars[j] != '>') return null;
            j++;
        }
        else
        {
            var parens = 0;
            while (j < chars.Length && destination.Length < MaxLinkScan && budget.Remaining-- > 0)
            {
                var c = chars[j];
                if (c == '\\' && j + 1 < chars.Length && IsPunctuation(chars[j + 1]))
                {
                    destination.Append(chars[j + 1]);
                    j += 2;
                    continue;
                }
                if (c == ' ') break;
                if (c == '(') parens++;
                if (c == ')')
                {
                    if (parens == 0) break;
                    parens--;
                }
                destination.Append(c);
                j++;
            }
        }
        while (j < chars.Length && chars[j] == ' ') j++;
        if (j < chars.Length && (chars[j] == '"' || chars[j] == '\''))
        {
            var quote = chars[j];
            j++;
            var titleLimit = Math.Min(chars.Length, j + MaxLinkScan);
            while (j < titleLimit && chars[j] != quote && budget.Remaining-- > 0) j++;
            if (j >= chars.Length || chars[j] != quote) return null;
            j++;
            while (j < chars.Length && chars[j] == ' ') j++;
        }
        if (j >= chars.Length || chars[j] != ')') return null;
        var inner = InlineRuns(chars.Substring(from + 1, textEnd - from - 1), depth + 1, budget);
        var url = TdxHtmlText.LinkTarget(destination.ToString(), null);
        return new ParsedLink(new LinkNode(inner, url), j + 1);
    }

    /// <summary>
    /// Pair up emphasis delimiters the way CommonMark does, then lay the nodes
    /// out as runs, each carrying the styles of the spans around it.
    /// </summary>
    private static List<TdxRun> Assemble(List<Node> nodes, bool pair)
    {
        var spans = new List<Span>();
        if (pair)
        {
            var delimiterIndexes = new List<int>();
            for (var k = 0; k < nodes.Count; k++)
            {
                if (nodes[k] is DelimiterNode) delimiterIndexes.Add(k);
            }
            for (var position = 0; position < delimiterIndexes.Count;)
            {
                var closer = delimiterIndexes[position];
                var close = (DelimiterNode)nodes[closer];
                if (!close.CanClose || close.Count <= 0)
                {
                    position++;
                    continue;
                }
                DelimiterNode? open = null;
                var openIndex = -1;
                for (var back = position - 1; back >= 0; back--)
                {
                    var candidate = (DelimiterNode)nodes[delimiterIndexes[back]];
                    if (candidate.Char == close.Char && candidate.CanOpen && candidate.Count > 0)
                    {
                        open = candidate;
                        openIndex = delimiterIndexes[back];
                        break;
                    }
                }
                if (open is null)
                {
                    position++;
                    continue;
                }
                int use;
                TdxStyle style;
                if (close.Char == '~')
                {
                    use = 2;
                    style = TdxStyle.Strikethrough;
                }
                else if (open.Count >= 2 && close.Count >= 2)
                {
                    use = 2;
                    style = TdxStyle.Bold;
                }
                else
                {
                    use = 1;
                    style = TdxStyle.Italic;
                }
                spans.Add(new Span(openIndex, closer, style));
                open.Count -= use;
                close.Count -= use;
                close.CanOpen = false;
                close.CanClose = close.Count > 0;
                for (var between = 0; between < delimiterIndexes.Count; between++)
                {
                    var index = delimiterIndexes[between];
                    if (index > openIndex && index < closer)
                    {
                        var d = (DelimiterNode)nodes[index];
                        d.CanOpen = false;
                        d.CanClose = false;
                    }
                }
                if (close.Count == 0) position++;
            }
        }

        // Each style's count over the nodes strictly inside a span, by difference array.
        var bold = new int[nodes.Count + 1];
        var italic = new int[nodes.Count + 1];
        var strike = new int[nodes.Count + 1];
        foreach (var span in spans)
        {
            var target = span.Style switch
            {
                TdxStyle.Bold => bold,
                TdxStyle.Italic => italic,
                _ => strike,
            };
            if (span.From + 1 < span.To)
            {
                target[span.From + 1]++;
                target[span.To]--;
            }
        }
        int boldRun = 0, italicRun = 0, strikeRun = 0;

        var runs = new List<TdxRun>();
        for (var index = 0; index < nodes.Count; index++)
        {
            boldRun += bold[index];
            italicRun += italic[index];
            strikeRun += strike[index];
            var around = TdxStyle.None;
            if (boldRun > 0) around |= TdxStyle.Bold;
            if (italicRun > 0) around |= TdxStyle.Italic;
            if (strikeRun > 0) around |= TdxStyle.Strikethrough;
            switch (nodes[index])
            {
                case TextNode t:
                    runs.Add(new TdxRun(t.Text, around));
                    break;
                case CodeNode c:
                    runs.Add(new TdxRun(c.Text, around | TdxStyle.Code));
                    break;
                case DelimiterNode d:
                    if (d.Count > 0) runs.Add(new TdxRun(new string(d.Char, d.Count), around));
                    break;
                case BreakNode:
                    runs.Add(new TdxRun(HardBreak.ToString(), around));
                    break;
                case LinkNode link:
                    foreach (var run in link.Runs) runs.Add(new TdxRun(run.Text, run.Style | around, link.Url ?? run.Link));
                    break;
            }
        }
        return runs;
    }
}

internal static class TdxRunListExtensions
{
    public static EquatableArray<TdxRun> AsEquatable(this List<TdxRun> runs) =>
        System.Collections.Immutable.ImmutableArray.CreateRange(runs);
}
