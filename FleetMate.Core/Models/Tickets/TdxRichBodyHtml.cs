using System.Text;

namespace FleetMate.Core.Models.Tickets;

/// <summary>How a body is edited: as formatted text or as Markdown.</summary>
public enum TdxEditMode
{
    RichText,
    Markdown,
}

public static class TdxEditModeExtensions
{
    public static string Title(this TdxEditMode mode) => mode == TdxEditMode.RichText ? "Rich Text" : "Markdown";
}

public sealed partial record TdxRichBody
{
    /// <summary>
    /// The body as HTML for saving. Only plain, safe tags are written: p, br,
    /// strong, em, s, u, code, pre, a (http, https and mailto only), ul, ol,
    /// li, blockquote, h1 to h6, hr and table with caption, thead, tbody, tr,
    /// th and td. Every piece of text and every attribute value is escaped, so
    /// nothing a writer typed or pasted can become markup.
    /// </summary>
    /// <remarks>
    /// An image is not written. A body with an image reports it in
    /// <see cref="EditingBlockers"/>, so nothing that edits a body can save one.
    /// </remarks>
    public string Html => TdxHtmlWriter.Blocks(Blocks);

    /// <summary>
    /// Why this body cannot be edited in <paramref name="mode"/> without
    /// losing something, or an empty list when it can. A mode that has
    /// blockers is unavailable for the body, with these as the stated reasons.
    /// </summary>
    public IReadOnlyList<string> EditingBlockers(TdxEditMode mode)
    {
        var reasons = new List<string>();
        void Note(string reason)
        {
            if (!reasons.Contains(reason)) reasons.Add(reason);
        }
        Audit(Blocks, mode, false, false, Note);
        return reasons;
    }

    private static void Audit(IEnumerable<TdxBlock> blocks, TdxEditMode mode, bool inQuote, bool inList, Action<string> note)
    {
        TdxBlock? previous = null;
        foreach (var block in blocks)
        {
            switch (block)
            {
                case TdxParagraph paragraph:
                    AuditRuns(paragraph.Runs, mode, note);
                    break;
                case TdxHeading heading:
                    AuditRuns(heading.Runs, mode, note);
                    if (heading.Runs.Any(r => r.Text.Contains('\n'))) note("a heading with a line break");
                    if (mode == TdxEditMode.RichText)
                    {
                        if (heading.Runs.Any(r => r.Style.HasFlag(TdxStyle.Bold))) note("bold text inside a heading");
                        if (inList) note("a heading inside a list item");
                    }
                    break;
                case TdxCodeBlock:
                    if (mode == TdxEditMode.RichText)
                    {
                        if (inList) note("a code block inside a list item");
                        if (inQuote) note("a code block inside a quote");
                        if (previous is TdxCodeBlock) note("two code blocks in a row");
                    }
                    break;
                case TdxList list:
                    if (previous is TdxList before && before.Ordered == list.Ordered) note("two lists in a row");
                    foreach (var item in list.Items)
                    {
                        if (mode == TdxEditMode.RichText) AuditListItem(item, note);
                        Audit(item, mode, inQuote, true, note);
                    }
                    break;
                case TdxQuote quote:
                    if (mode == TdxEditMode.RichText)
                    {
                        if (inList) note("a quote inside a list item");
                        if (previous is TdxQuote) note("two quotes in a row");
                    }
                    Audit(quote.Blocks, mode, true, inList, note);
                    break;
                case TdxTable table:
                    if (mode == TdxEditMode.RichText)
                    {
                        // A table is carried through untouched as one block.
                        if (inList) note("a table inside a list item");
                    }
                    else
                    {
                        AuditTable(table, note);
                    }
                    break;
                case TdxImageBlock:
                    note("an image");
                    break;
            }
            previous = block;
        }
    }

    private static void AuditRuns(IEnumerable<TdxRun> runs, TdxEditMode mode, Action<string> note)
    {
        if (mode == TdxEditMode.Markdown && runs.Any(r => r.Style.HasFlag(TdxStyle.Underline))) note("underlined text");
    }

    /// <summary>A list item the attributed form can hold: one paragraph, then lists.</summary>
    private static void AuditListItem(EquatableArray<TdxBlock> item, Action<string> note)
    {
        if (item.Count == 0 || item[0] is not TdxParagraph)
        {
            note("a list item that does not start with text");
            return;
        }
        foreach (var block in item.Skip(1))
        {
            if (block is TdxList) continue;
            note("a list item with more than one paragraph");
            return;
        }
    }

    private static void AuditTable(TdxTable table, Action<string> note)
    {
        if (table.Caption.Count > 0) note("a table caption");
        if (table.HeaderRowCount != 1) note("a table without exactly one header row");
        for (var index = 0; index < table.Rows.Count; index++)
        {
            var row = table.Rows[index];
            foreach (var cell in row.Cells)
            {
                if (cell.ColumnSpan > 1) note("a table cell that spans columns");
                if (cell.IsHeader != (index == 0)) note("a table row header cell");
                if (cell.Text.Contains('\n')) note("a table cell with a line break");
                if (cell.Runs.Any(r => r.Style.HasFlag(TdxStyle.Underline))) note("underlined text");
            }
            if (row.Cells.Sum(c => c.ColumnSpan) != table.ColumnCount) note("a table row with missing cells");
        }
    }

    // Editing as plain text

    /// <summary>
    /// The body as text for a plain editing box, or null when saving that
    /// text would remove formatting: anything beyond paragraphs, blank lines
    /// and line breaks (bold, italic, code, strikethrough, headings, lists,
    /// quotes, tables, rules, images, or a link whose text is not its
    /// address). Paragraphs are one line each and a blank paragraph is a
    /// blank line, so <see cref="HtmlFromPlainEdit"/> writes back what was read.
    /// </summary>
    public static string? PlainEditText(string? html)
    {
        var body = Parse(html, null);
        if (body is null) return null;
        var lines = new List<string>();
        foreach (var block in body.Blocks)
        {
            if (block is not TdxParagraph paragraph || !paragraph.Runs.All(IsPlainRun)) return null;
            lines.Add(string.Concat(paragraph.Runs.Select(r => r.Text)));
        }
        return string.Join("\n", lines);
    }

    /// <summary>A link the detector would make from the text alone is plain text.</summary>
    private static bool IsPlainRun(TdxRun run)
    {
        if (run.Style != TdxStyle.None) return false;
        if (run.Link is null) return true;
        var detected = TdxHtmlText.LinkRuns(run.Text);
        return detected.Count == 1 && Equals(detected[0].Link, run.Link);
    }

    /// <summary>
    /// Text from a plain editing box as HTML: one p per line, a blank line as
    /// <c>&lt;p&gt;&lt;br&gt;&lt;/p&gt;</c>, with &amp;, &lt; and &gt; escaped.
    /// </summary>
    public static string HtmlFromPlainEdit(string? text)
    {
        var trimmed = (text ?? "").Replace("\r\n", "\n").Trim();
        if (trimmed.Length == 0) return "";
        var sb = new StringBuilder();
        foreach (var line in trimmed.Split('\n'))
        {
            var escaped = line.Replace("&", "&amp;").Replace("<", "&lt;").Replace(">", "&gt;");
            sb.Append(escaped.Trim(' ', '\t').Length == 0 ? "<p><br></p>" : $"<p>{escaped}</p>");
        }
        return sb.ToString();
    }
}

internal static class TdxHtmlWriter
{
    public static string Escape(string text)
    {
        var sb = new StringBuilder(text.Length);
        foreach (var c in text)
        {
            switch (c)
            {
                case '&': sb.Append("&amp;"); break;
                case '<': sb.Append("&lt;"); break;
                case '>': sb.Append("&gt;"); break;
                case '"': sb.Append("&quot;"); break;
                default: sb.Append(c); break;
            }
        }
        return sb.ToString();
    }

    public static string Blocks(IEnumerable<TdxBlock> blocks) => string.Concat(blocks.Select(Block));

    public static string Block(TdxBlock block)
    {
        switch (block)
        {
            case TdxParagraph p:
                return p.Runs.Count == 0 ? "<p><br></p>" : $"<p>{Inline(p.Runs)}</p>";
            case TdxHeading h:
            {
                var n = Math.Min(Math.Max(h.Level, 1), 6);
                return $"<h{n}>{Inline(h.Runs)}</h{n}>";
            }
            case TdxCodeBlock c:
            {
                // A leading blank line is written twice because reading drops the first.
                var lead = c.Code.StartsWith('\n') ? "\n" : "";
                return $"<pre><code>{lead}{Escape(c.Code)}</code></pre>";
            }
            case TdxList list:
            {
                var tag = list.Ordered ? "ol" : "ul";
                var start = list.Ordered && list.Start != 1 ? $" start=\"{list.Start}\"" : "";
                return $"<{tag}{start}>" + string.Concat(list.Items.Select(Item)) + $"</{tag}>";
            }
            case TdxQuote q:
                return $"<blockquote>{Blocks(q.Blocks)}</blockquote>";
            case TdxTable t:
                return Table(t);
            case TdxRule:
                return "<hr>";
            default:
                return "";
        }
    }

    /// <summary>A list item's first paragraph is written bare, so it reads back as text then any nested list.</summary>
    private static string Item(EquatableArray<TdxBlock> blocks)
    {
        if (blocks.Count > 0 && blocks[0] is TdxParagraph { Runs.Count: > 0 } first)
        {
            return $"<li>{Inline(first.Runs)}{Blocks(blocks.Skip(1))}</li>";
        }
        return $"<li>{Blocks(blocks)}</li>";
    }

    private static string Table(TdxTable table)
    {
        var sb = new StringBuilder("<table>");
        if (table.Caption.Count > 0) sb.Append($"<caption>{Inline(table.Caption)}</caption>");
        var headerCount = table.HeaderRowCount;
        if (headerCount > 0)
        {
            sb.Append("<thead>").Append(string.Concat(table.Rows.Take(headerCount).Select(r => Row(r, true)))).Append("</thead>");
        }
        var body = table.Rows.Skip(headerCount).ToList();
        if (body.Count > 0)
        {
            sb.Append("<tbody>").Append(string.Concat(body.Select(r => Row(r, false)))).Append("</tbody>");
        }
        return sb.Append("</table>").ToString();
    }

    private static string Row(TdxRow row, bool header) =>
        "<tr>" + string.Concat(row.Cells.Select(c => Cell(c, header))) + "</tr>";

    private static string Cell(TdxCell cell, bool header)
    {
        var tag = header || cell.IsHeader ? "th" : "td";
        var attributes = cell.Alignment switch
        {
            TdxAlignment.Center => " align=\"center\"",
            TdxAlignment.Trailing => " align=\"right\"",
            _ => "",
        };
        if (cell.ColumnSpan > 1) attributes += $" colspan=\"{cell.ColumnSpan}\"";
        return $"<{tag}{attributes}>{Inline(cell.Runs)}</{tag}>";
    }

    /// <summary>Runs as HTML. A line break is br, written outside any styling.</summary>
    public static string Inline(IEnumerable<TdxRun> runs)
    {
        var sb = new StringBuilder();
        foreach (var run in runs)
        {
            var lines = run.Text.Split('\n');
            for (var index = 0; index < lines.Length; index++)
            {
                if (index > 0) sb.Append("<br>");
                if (lines[index].Length > 0) sb.Append(Styled(lines[index], run));
            }
        }
        return sb.ToString();
    }

    private static string Styled(string text, TdxRun run)
    {
        var s = Escape(text);
        if (run.Style.HasFlag(TdxStyle.Code)) s = $"<code>{s}</code>";
        if (run.Style.HasFlag(TdxStyle.Strikethrough)) s = $"<s>{s}</s>";
        if (run.Style.HasFlag(TdxStyle.Underline)) s = $"<u>{s}</u>";
        if (run.Style.HasFlag(TdxStyle.Italic)) s = $"<em>{s}</em>";
        if (run.Style.HasFlag(TdxStyle.Bold)) s = $"<strong>{s}</strong>";
        if (SafeLink(run.Link) is { } href) s = $"<a href=\"{Escape(href)}\">{s}</a>";
        return s;
    }

    /// <summary>A link target that may be written: http, https or mailto.</summary>
    public static string? SafeLink(Uri? url)
    {
        if (url is null || !url.IsAbsoluteUri) return null;
        var scheme = url.Scheme.ToLowerInvariant();
        return scheme is "http" or "https" or "mailto" ? url.AbsoluteUri : null;
    }
}
