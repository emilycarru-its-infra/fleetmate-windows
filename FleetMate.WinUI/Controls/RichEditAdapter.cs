using FleetMate.Core.Models.Tickets;
using Microsoft.UI.Text;

namespace FleetMate.WinUI.Controls;

/// <summary>
/// Reads a <c>RichEditBox</c>'s document into <see cref="TdxEditorParagraph"/>s
/// and writes them back, and applies the formatting commands. All the
/// mapping from paragraphs to a body is Core's (<see cref="TdxEditorParagraph"/>,
/// <see cref="TdxEditorCodes"/>); this is only the box's own API. What the
/// box holds is never posted: the body model's HTML is.
/// </summary>
/// <remarks>
/// Only the formatting the editor itself sets is read: bold, italic,
/// underline, strikethrough, a monospace font for code, links, list markers
/// and levels, and the paragraph flags and heading sizes of
/// <see cref="TdxEditorCodes"/>. Fonts, colours and sizes pasted from another
/// app are ignored.
/// </remarks>
internal static class RichEditAdapter
{
    private const string CodeFont = "Consolas";
    private const double CodeSize = 13;
    private const float QuoteIndent = 16;
    private const float ListLevelIndent = 24;

    // MARK: - Reading

    public static IReadOnlyList<TdxEditorParagraph> Read(RichEditTextDocument doc)
    {
        var result = new List<TdxEditorParagraph>();
        foreach (var (start, end) in Spans(doc))
        {
            var text = TextOf(doc.GetRange(start, end), TextGetOptions.AllowFinalEop);
            var contentEnd = Math.Max(text.EndsWith('\r') ? end - 1 : end, start);
            var format = doc.GetRange(start, start).ParagraphFormat;
            var size = SizeAt(doc, start, contentEnd);
            var (kind, level) = TdxEditorCodes.Structure(
                format.NoLineNumber == FormatEffect.On, format.PageBreakBefore == FormatEffect.On, size);
            var quote = TdxEditorCodes.QuoteDepth(format.KeepTogether == FormatEffect.On, format.KeepWithNext == FormatEffect.On);
            var marker = format.ListType switch
            {
                MarkerType.None or MarkerType.Undefined => TdxListMarker.None,
                MarkerType.Bullet => TdxListMarker.Bullet,
                _ => TdxListMarker.Numbered,
            };
            var runs = kind is TdxLineKind.Rule or TdxLineKind.Opaque
                ? default
                : RunsOf(doc, start, contentEnd, kind);
            result.Add(new TdxEditorParagraph(kind, level, quote, marker,
                ListLevelOf(format), Math.Max(format.ListStart, 0), runs));
        }
        return result;
    }

    private static string TextOf(ITextRange range, TextGetOptions options)
    {
        range.GetText(options, out var text);
        return text;
    }

    private static double SizeAt(RichEditTextDocument doc, int start, int contentEnd)
    {
        var probe = contentEnd > start ? doc.GetRange(start, start + 1) : doc.GetRange(start, start);
        return probe.CharacterFormat.Size;
    }

    private static EquatableArray<TdxRun> RunsOf(RichEditTextDocument doc, int start, int contentEnd, TdxLineKind kind)
    {
        var runs = new List<TdxRun>();
        var position = start;
        while (position < contentEnd)
        {
            var span = doc.GetRange(position, position);
            span.Expand(TextRangeUnit.CharacterFormat);
            var from = Math.Max(span.StartPosition, position);
            var to = Math.Min(span.EndPosition, contentEnd);
            if (to <= from) to = Math.Min(from + 1, contentEnd);
            var piece = doc.GetRange(from, to);
            position = to;

            var text = Clean(TextOf(piece, TextGetOptions.NoHidden));
            if (text.Length == 0) continue;
            var format = piece.CharacterFormat;
            var link = LinkOf(piece.Link);
            var style = TdxStyle.None;
            if (format.Bold == FormatEffect.On && kind != TdxLineKind.Heading) style |= TdxStyle.Bold;
            if (format.Italic == FormatEffect.On) style |= TdxStyle.Italic;
            if (format.Strikethrough == FormatEffect.On) style |= TdxStyle.Strikethrough;
            if (link is null && format.Underline is not (UnderlineType.None or UnderlineType.Undefined)) style |= TdxStyle.Underline;
            if (string.Equals(format.Name, CodeFont, StringComparison.OrdinalIgnoreCase)) style |= TdxStyle.Code;
            runs.Add(new TdxRun(text, style, link));
        }
        if (kind == TdxLineKind.Code)
        {
            var code = string.Concat(runs.Select(r => r.Text));
            return code.Length == 0 ? default : EquatableArray<TdxRun>.From([new TdxRun(code, TdxStyle.Code)]);
        }
        return EquatableArray<TdxRun>.From(runs);
    }

    /// <summary>A line break in a paragraph is a vertical tab in the box; object and control characters are dropped.</summary>
    private static string Clean(string text)
    {
        var builder = new System.Text.StringBuilder(text.Length);
        foreach (var c in text)
        {
            if (c is '\v' or '\u2028') builder.Append('\n');
            else if (c == '\t' || !char.IsControl(c) && c != '\uFFFC') builder.Append(c);
        }
        return builder.ToString();
    }

    /// <summary>The target of a link as the box stores it (in quotes), when it is one that may be written.</summary>
    private static Uri? LinkOf(string? link)
    {
        if (string.IsNullOrWhiteSpace(link)) return null;
        var text = link.Trim();
        if (text.Length >= 2 && text[0] == '"' && text[^1] == '"') text = text[1..^1];
        return Uri.TryCreate(text, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https" or "mailto" ? uri : null;
    }

    // MARK: - Writing

    public static void Load(RichEditTextDocument doc, IReadOnlyList<TdxEditorParagraph> paragraphs, Windows.UI.Color? linkColor = null)
    {
        var texts = paragraphs.Select(TextOf).ToList();
        doc.BatchDisplayUpdates();
        try
        {
            doc.SetText(TextSetOptions.None, string.Join("\r", texts));
            var all = doc.GetRange(0, TextConstants.MaxUnitCount);
            var defaults = all.CharacterFormat;
            defaults.Size = (float)TdxEditorCodes.BodySize;
            defaults.Bold = FormatEffect.Off;
            defaults.Italic = FormatEffect.Off;
            defaults.Strikethrough = FormatEffect.Off;
            defaults.Underline = UnderlineType.None;
            defaults.ProtectedText = FormatEffect.Off;
            ResetParagraph(all.ParagraphFormat);

            var links = new List<(int Start, int End, Uri Link)>();
            var position = 0;
            for (var index = 0; index < paragraphs.Count; index++)
            {
                var paragraph = paragraphs[index];
                var end = position + texts[index].Length;
                Apply(doc, paragraph, position, end, links);
                position = end + 1;
            }
            // A link adds hidden field text to the document, so the last go first and the offsets before them hold.
            foreach (var (start, end, link) in Enumerable.Reverse(links))
            {
                var range = doc.GetRange(start, end);
                range.Link = $"\"{link.AbsoluteUri}\"";
                if (linkColor is { } color) range.CharacterFormat.ForegroundColor = color;
            }
        }
        finally
        {
            doc.ApplyDisplayUpdates();
        }
        doc.ClearUndoRedoHistory();
        doc.Selection.SetRange(0, 0);
    }

    private static string TextOf(TdxEditorParagraph paragraph) => paragraph.Kind switch
    {
        TdxLineKind.Rule => TdxEditorCodes.RuleText,
        TdxLineKind.Opaque => new TdxBodyLine(Payload: paragraph.Payload).Summary,
        _ => string.Concat(paragraph.Runs.Select(r => r.Text.Replace("\r", "").Replace('\n', '\v'))),
    };

    private static void ResetParagraph(ITextParagraphFormat format)
    {
        format.ListType = MarkerType.None;
        format.KeepTogether = FormatEffect.Off;
        format.KeepWithNext = FormatEffect.Off;
        format.NoLineNumber = FormatEffect.Off;
        format.PageBreakBefore = FormatEffect.Off;
        format.Alignment = ParagraphAlignment.Left;
        format.SetIndents(0, 0, 0);
    }

    private static void Apply(RichEditTextDocument doc, TdxEditorParagraph paragraph, int start, int end,
        List<(int Start, int End, Uri Link)> links)
    {
        var range = doc.GetRange(start, end);
        var format = range.ParagraphFormat;
        var (quoteA, quoteB) = TdxEditorCodes.QuoteFlags(paragraph.QuoteDepth);
        var (kindA, kindB) = TdxEditorCodes.KindFlags(paragraph.Kind);
        format.KeepTogether = quoteA ? FormatEffect.On : FormatEffect.Off;
        format.KeepWithNext = quoteB ? FormatEffect.On : FormatEffect.Off;
        format.NoLineNumber = kindA ? FormatEffect.On : FormatEffect.Off;
        format.PageBreakBefore = kindB ? FormatEffect.On : FormatEffect.Off;

        var isList = paragraph.Marker != TdxListMarker.None && paragraph.Kind == TdxLineKind.Paragraph;
        if (isList) SetList(format, paragraph.Marker, paragraph.ListLevel, paragraph.ListStart);
        else format.SetIndents(0, paragraph.QuoteDepth * QuoteIndent, 0);

        switch (paragraph.Kind)
        {
            case TdxLineKind.Heading:
                range.CharacterFormat.Size = (float)TdxEditorCodes.HeadingSize(paragraph.HeadingLevel);
                range.CharacterFormat.Bold = FormatEffect.On;
                ApplyRuns(doc, paragraph, start, links);
                break;
            case TdxLineKind.Code:
                range.CharacterFormat.Name = CodeFont;
                range.CharacterFormat.Size = (float)CodeSize;
                break;
            case TdxLineKind.Rule:
                format.Alignment = ParagraphAlignment.Center;
                break;
            case TdxLineKind.Opaque:
                range.CharacterFormat.Italic = FormatEffect.On;
                range.CharacterFormat.ProtectedText = FormatEffect.On;
                break;
            default:
                ApplyRuns(doc, paragraph, start, links);
                break;
        }
    }

    private static void ApplyRuns(RichEditTextDocument doc, TdxEditorParagraph paragraph, int start, List<(int Start, int End, Uri Link)> links)
    {
        var position = start;
        foreach (var run in paragraph.Runs)
        {
            var length = run.Text.Replace("\r", "").Length;
            if (length == 0) continue;
            var format = doc.GetRange(position, position + length).CharacterFormat;
            if (run.Style.HasFlag(TdxStyle.Bold)) format.Bold = FormatEffect.On;
            if (run.Style.HasFlag(TdxStyle.Italic)) format.Italic = FormatEffect.On;
            if (run.Style.HasFlag(TdxStyle.Underline)) format.Underline = UnderlineType.Single;
            if (run.Style.HasFlag(TdxStyle.Strikethrough)) format.Strikethrough = FormatEffect.On;
            if (run.Style.HasFlag(TdxStyle.Code)) format.Name = CodeFont;
            if (run.Link is { } link) links.Add((position, position + length, link));
            position += length;
        }
    }

    private static void SetList(ITextParagraphFormat format, TdxListMarker marker, int level, int start)
    {
        if (marker == TdxListMarker.None)
        {
            format.ListType = MarkerType.None;
            return;
        }
        if (marker == TdxListMarker.Bullet)
        {
            format.ListType = MarkerType.Bullet;
        }
        else
        {
            format.ListType = MarkerType.Arabic;
            format.ListStyle = MarkerStyle.Period;
            format.ListStart = Math.Max(start, 0);
        }
        SetListLevel(format, level);
    }

    /// <summary>
    /// A list item's level. The level index alone does not move the item in a
    /// plain rich edit box, so the level is also written as a left indent and
    /// read back from either.
    /// </summary>
    private static void SetListLevel(ITextParagraphFormat format, int level)
    {
        level = Math.Clamp(level, 0, TdxEditorParagraph.MaxListLevel);
        format.ListLevelIndex = level;
        format.SetIndents(0, level * ListLevelIndent, 0);
    }

    private static int ListLevelOf(ITextParagraphFormat format)
    {
        var indexed = Math.Max(format.ListLevelIndex, 0);
        var indented = (int)Math.Round(Math.Max(format.LeftIndent, 0) / ListLevelIndent);
        return Math.Clamp(Math.Max(indexed, indented), 0, TdxEditorParagraph.MaxListLevel);
    }

    // MARK: - Commands

    private static IEnumerable<(int Start, int End)> Spans(RichEditTextDocument doc)
    {
        var storyEnd = doc.GetRange(0, TextConstants.MaxUnitCount).EndPosition;
        var position = 0;
        while (true)
        {
            var range = doc.GetRange(position, position);
            range.Expand(TextRangeUnit.Paragraph);
            var end = range.EndPosition;
            yield return (Math.Min(range.StartPosition, position), end);
            if (end >= storyEnd || end <= position) yield break;
            position = end;
        }
    }

    /// <summary>The paragraphs a selection touches; one containing the caret when it is empty.</summary>
    private static List<(int Start, int End)> Selected(RichEditTextDocument doc)
    {
        var selection = doc.Selection;
        var from = Math.Min(selection.StartPosition, selection.EndPosition);
        var to = Math.Max(selection.StartPosition, selection.EndPosition);
        var all = Spans(doc).ToList();
        var chosen = to == from
            ? all.Where(s => s.Start <= from && from < s.End).ToList()
            : all.Where(s => s.End > from && s.Start < to).ToList();
        return chosen.Count > 0 ? chosen : [all[^1]];
    }

    private static int ContentEnd(RichEditTextDocument doc, (int Start, int End) span)
    {
        var text = TextOf(doc.GetRange(span.Start, span.End), TextGetOptions.AllowFinalEop);
        return text.EndsWith('\r') ? span.End - 1 : span.End;
    }

    /// <summary>Bold, italic, underline, strikethrough or code on the selection, or on what is typed next.</summary>
    public static void ToggleInline(RichEditTextDocument doc, TdxStyle style)
    {
        var format = doc.Selection.CharacterFormat;
        switch (style)
        {
            case TdxStyle.Bold: format.Bold = FormatEffect.Toggle; break;
            case TdxStyle.Italic: format.Italic = FormatEffect.Toggle; break;
            case TdxStyle.Strikethrough: format.Strikethrough = FormatEffect.Toggle; break;
            case TdxStyle.Underline:
                format.Underline = format.Underline is UnderlineType.None ? UnderlineType.Single : UnderlineType.None;
                break;
            case TdxStyle.Code:
                format.Name = string.Equals(format.Name, CodeFont, StringComparison.OrdinalIgnoreCase)
                    ? doc.GetDefaultCharacterFormat().Name
                    : CodeFont;
                break;
        }
    }

    /// <summary>The selection's link target, or null.</summary>
    public static string? LinkAt(RichEditTextDocument doc) => LinkOf(doc.Selection.Link)?.AbsoluteUri;

    /// <summary>
    /// Link the selection to <paramref name="target"/>; with nothing selected the
    /// address itself is inserted as the link. Null removes the link.
    /// </summary>
    public static void SetLink(RichEditTextDocument doc, Uri? target, Windows.UI.Color? linkColor = null)
    {
        var selection = doc.Selection;
        if (target is null)
        {
            selection.Link = "";
            return;
        }
        if (selection.StartPosition == selection.EndPosition) selection.SetText(TextSetOptions.None, target.AbsoluteUri);
        selection.Link = $"\"{target.AbsoluteUri}\"";
        if (linkColor is { } color) selection.CharacterFormat.ForegroundColor = color;
    }

    /// <summary>Make the selected paragraphs a heading of <paramref name="level"/>, or plain paragraphs with 0.</summary>
    public static void SetHeading(RichEditTextDocument doc, int level)
    {
        foreach (var span in Selected(doc))
        {
            ClearKind(doc, span);
            var content = doc.GetRange(span.Start, ContentEnd(doc, span));
            var format = doc.GetRange(span.Start, span.End).ParagraphFormat;
            if (level == 0)
            {
                content.CharacterFormat.Size = (float)TdxEditorCodes.BodySize;
                content.CharacterFormat.Bold = FormatEffect.Off;
                continue;
            }
            format.ListType = MarkerType.None;
            content.CharacterFormat.Size = (float)TdxEditorCodes.HeadingSize(level);
            content.CharacterFormat.Bold = FormatEffect.On;
        }
    }

    /// <summary>Selected paragraphs become a code block, or plain paragraphs when they all are one already.</summary>
    public static void ToggleCodeBlock(RichEditTextDocument doc)
    {
        var spans = Selected(doc);
        var allCode = spans.All(s => doc.GetRange(s.Start, s.Start).ParagraphFormat.NoLineNumber == FormatEffect.On
            && doc.GetRange(s.Start, s.Start).ParagraphFormat.PageBreakBefore == FormatEffect.Off);
        foreach (var span in spans)
        {
            ClearKind(doc, span);
            if (allCode) continue;
            var range = doc.GetRange(span.Start, span.End);
            var format = range.ParagraphFormat;
            format.ListType = MarkerType.None;
            format.SetIndents(0, 0, 0);
            format.KeepTogether = FormatEffect.Off;
            format.KeepWithNext = FormatEffect.Off;
            format.NoLineNumber = FormatEffect.On;
            var content = doc.GetRange(span.Start, ContentEnd(doc, span)).CharacterFormat;
            content.Name = CodeFont;
            content.Size = (float)CodeSize;
            content.Bold = FormatEffect.Off;
            content.Italic = FormatEffect.Off;
            content.Underline = UnderlineType.None;
            content.Strikethrough = FormatEffect.Off;
        }
    }

    /// <summary>Quote the selected paragraphs one level deeper, or one level less when they are all quoted already.</summary>
    public static void ToggleQuote(RichEditTextDocument doc)
    {
        var spans = Selected(doc);
        var formats = spans.Select(s => doc.GetRange(s.Start, s.Start).ParagraphFormat).ToList();
        var depths = formats.Select(f => TdxEditorCodes.QuoteDepth(f.KeepTogether == FormatEffect.On, f.KeepWithNext == FormatEffect.On)).ToList();
        var lessen = depths.All(d => d > 0);
        for (var index = 0; index < spans.Count; index++)
        {
            var format = doc.GetRange(spans[index].Start, spans[index].End).ParagraphFormat;
            if (format.NoLineNumber == FormatEffect.On) ClearKind(doc, spans[index]);
            var depth = Math.Clamp(depths[index] + (lessen ? -1 : 1), 0, TdxEditorParagraph.MaxQuoteDepth);
            var (a, b) = TdxEditorCodes.QuoteFlags(depth);
            format.KeepTogether = a ? FormatEffect.On : FormatEffect.Off;
            format.KeepWithNext = b ? FormatEffect.On : FormatEffect.Off;
            if (format.ListType is MarkerType.None or MarkerType.Undefined) format.SetIndents(0, depth * QuoteIndent, 0);
        }
    }

    /// <summary>Make the selected paragraphs a list of <paramref name="marker"/>, or plain when they all are one already.</summary>
    public static void ToggleList(RichEditTextDocument doc, TdxListMarker marker)
    {
        var spans = Selected(doc);
        var wanted = marker == TdxListMarker.Bullet ? MarkerType.Bullet : MarkerType.Arabic;
        var already = spans.All(s => doc.GetRange(s.Start, s.Start).ParagraphFormat.ListType == wanted);
        foreach (var span in spans)
        {
            var format = doc.GetRange(span.Start, span.End).ParagraphFormat;
            if (already)
            {
                format.ListType = MarkerType.None;
                var depth = TdxEditorCodes.QuoteDepth(format.KeepTogether == FormatEffect.On, format.KeepWithNext == FormatEffect.On);
                format.SetIndents(0, depth * QuoteIndent, 0);
                continue;
            }
            ClearKind(doc, span);
            var level = format.ListType is MarkerType.None or MarkerType.Undefined ? 0 : ListLevelOf(format);
            SetList(format, marker, level, 1);
        }
    }

    /// <summary>Move selected list items one level in or out.</summary>
    public static void Indent(RichEditTextDocument doc, int by)
    {
        foreach (var span in Selected(doc))
        {
            var format = doc.GetRange(span.Start, span.End).ParagraphFormat;
            if (format.ListType is MarkerType.None or MarkerType.Undefined) continue;
            SetListLevel(format, ListLevelOf(format) + by);
        }
    }

    /// <summary>Back to a plain paragraph's look and flags, keeping its quote depth and list.</summary>
    private static void ClearKind(RichEditTextDocument doc, (int Start, int End) span)
    {
        var format = doc.GetRange(span.Start, span.End).ParagraphFormat;
        var wasCode = format.NoLineNumber == FormatEffect.On;
        format.NoLineNumber = FormatEffect.Off;
        format.PageBreakBefore = FormatEffect.Off;
        var content = doc.GetRange(span.Start, ContentEnd(doc, span)).CharacterFormat;
        if (wasCode) content.Name = doc.GetDefaultCharacterFormat().Name;
        content.Size = (float)TdxEditorCodes.BodySize;
        content.Bold = FormatEffect.Off;
    }

    /// <summary>The caret's paragraph is an empty heading, which a new line after a heading leaves behind.</summary>
    public static bool CaretInEmptyHeading(RichEditTextDocument doc)
    {
        var selection = doc.Selection;
        if (selection.StartPosition != selection.EndPosition) return false;
        var span = Selected(doc)[0];
        if (ContentEnd(doc, span) > span.Start) return false;
        var format = doc.GetRange(span.Start, span.Start);
        return TdxEditorCodes.HeadingLevel(format.CharacterFormat.Size) > 0
            && format.ParagraphFormat.NoLineNumber == FormatEffect.Off && format.ParagraphFormat.PageBreakBefore == FormatEffect.Off;
    }
}
