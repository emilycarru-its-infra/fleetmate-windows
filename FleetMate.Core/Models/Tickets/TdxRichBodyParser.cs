using System.Collections.Immutable;
using System.Text;

namespace FleetMate.Core.Models.Tickets;

internal sealed class TdxNode
{
    public const string TextTag = "#text";

    private readonly StringBuilder? _builder;
    private string? _text;

    public TdxNode(string tag, string attrs = "")
    {
        Tag = tag;
        Attrs = attrs;
    }

    private TdxNode(string text)
    {
        Tag = TextTag;
        Attrs = "";
        _builder = new StringBuilder(text);
    }

    public static TdxNode ForText(string text) => new(text);

    public string Tag { get; }

    public string Attrs { get; }

    public List<TdxNode> Children { get; } = [];

    public bool IsText => Tag == TextTag;

    public string Text => _text ??= _builder?.ToString() ?? "";

    /// <summary>Adjacent text joins into one node; a builder keeps that linear.</summary>
    public void Append(string text)
    {
        _builder!.Append(text);
        _text = null;
    }
}

/// <summary>
/// A forgiving HTML reader: it builds a tree from whatever it is given and
/// never throws. Unmatched, misnested and unknown tags all produce some tree.
/// Every scan moves forward only, and the work the document can cause is
/// capped (nodes, depth, quote scanning), so the whole read is linear.
/// </summary>
internal sealed class TdxDomBuilder
{
    private static readonly HashSet<string> VoidTags = new(StringComparer.Ordinal)
    {
        "br", "hr", "img", "input", "meta", "link", "col", "wbr", "area", "base", "embed", "source", "track", "param",
    };

    /// <summary>Elements whose contents are never shown and may not be parsed as markup.</summary>
    private static readonly HashSet<string> SkippedTags = new(StringComparer.Ordinal)
    {
        "script", "style", "template", "head", "title", "noscript",
    };

    private const int MaxDepth = 64;
    private const int MaxNodes = 20_000;
    private const int MaxTagScan = 2_000;
    private const int MaxAttributeLength = 4_000;

    private readonly List<TdxNode> _stack = [];
    private int _nodeCount;
    private int _gtCacheFrom = -1;
    private int _gtCache = -1;
    private bool _noMoreGreaterThan;
    private int _quoteBudget = 1_000_000;

    public TdxDomBuilder()
    {
        Root = new TdxNode("#root");
        _stack.Add(Root);
    }

    public TdxNode Root { get; }

    public bool Failed { get; private set; }

    private TdxNode Top => _stack[^1];

    public void Run(string html)
    {
        var index = 0;
        var end = html.Length;
        while (index < end && !Failed)
        {
            if (html[index] != '<')
            {
                var next = html.IndexOf('<', index);
                if (next < 0) next = end;
                AppendText(html.Substring(index, next - index));
                index = next;
                continue;
            }
            var afterLt = index + 1;
            if (afterLt >= end)
            {
                AppendText("<");
                break;
            }
            var c = html[afterLt];
            if (c == '!')
            {
                if (string.CompareOrdinal(html, index, "<!--", 0, 4) == 0)
                {
                    var close = html.IndexOf("-->", index, StringComparison.Ordinal);
                    index = close < 0 ? end : close + 3;
                }
                else
                {
                    var gt = html.IndexOf('>', index);
                    index = gt < 0 ? end : gt + 1;
                }
            }
            else if (c == '?')
            {
                var gt = html.IndexOf('>', index);
                index = gt < 0 ? end : gt + 1;
            }
            else if (c == '/')
            {
                var nameStart = afterLt + 1;
                int close;
                if (nameStart >= end || !IsAsciiLetter(html[nameStart]) || (close = TagEnd(html, nameStart)) < 0)
                {
                    AppendText("<");
                    index = afterLt;
                    continue;
                }
                CloseTag(TagName(html, nameStart, close));
                index = close + 1;
            }
            else if (IsAsciiLetter(c))
            {
                var close = TagEnd(html, afterLt);
                if (close < 0)
                {
                    AppendText("<");
                    index = afterLt;
                    continue;
                }
                var name = TagName(html, afterLt, close);
                var attrStart = afterLt + name.Length;
                var attrs = html.Substring(attrStart, Math.Min(close - attrStart, MaxAttributeLength));
                var selfClosing = html[close - 1] == '/';
                var afterTag = close + 1;
                if (SkippedTags.Contains(name))
                {
                    index = selfClosing ? afterTag : SkipRaw(name, html, afterTag);
                }
                else
                {
                    OpenTag(name, attrs, selfClosing);
                    index = afterTag;
                }
            }
            else
            {
                AppendText("<");
                index = afterLt;
            }
        }
    }

    // MARK: Tokens

    private static bool IsAsciiLetter(char c) => (c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z');

    private static string TagName(string html, int start, int end)
    {
        var i = start;
        while (i < end && (IsAsciiLetter(html[i]) || (html[i] >= '0' && html[i] <= '9'))) i++;
        return html.Substring(start, i - start).ToLowerInvariant();
    }

    /// <summary>
    /// The first '>' at or after <paramref name="from"/>, found without
    /// rescanning: a search that has already passed <paramref name="from"/>
    /// and found its '>' is reused, and one that found none means no later
    /// position will either. Total work over a document stays linear however
    /// many '&lt;' it holds.
    /// </summary>
    private int NextGreaterThan(string html, int from)
    {
        if (_noMoreGreaterThan) return -1;
        if (_gtCache >= 0 && from >= _gtCacheFrom && from <= _gtCache) return _gtCache;
        var found = html.IndexOf('>', from);
        if (found < 0)
        {
            _noMoreGreaterThan = true;
            return -1;
        }
        _gtCache = found;
        _gtCacheFrom = from;
        return found;
    }

    /// <summary>
    /// The '>' that ends the tag starting at <paramref name="from"/>,
    /// skipping any inside a quoted attribute value. Quote scanning is limited
    /// per tag and across the document; past either limit, or when quotes are
    /// unbalanced, the first '>' ends the tag, so a stray apostrophe cannot
    /// swallow the document or make the scan quadratic.
    /// </summary>
    private int TagEnd(string html, int from)
    {
        var plain = NextGreaterThan(html, from);
        if (plain < 0) return -1;
        if (_quoteBudget <= 0) return plain;
        char quote = '\0';
        var index = from;
        var scanned = 0;
        while (index < html.Length && scanned < MaxTagScan)
        {
            var c = html[index];
            if (quote != '\0')
            {
                if (c == quote) quote = '\0';
            }
            else if (c == '"' || c == '\'')
            {
                quote = c;
            }
            else if (c == '>')
            {
                _quoteBudget -= scanned;
                return index;
            }
            index++;
            scanned++;
        }
        _quoteBudget -= scanned;
        return plain;
    }

    /// <summary>
    /// Past the closing tag of a skipped element, or the end of the input when
    /// it never closes, so an unterminated script drops the rest rather than
    /// showing it.
    /// </summary>
    private static int SkipRaw(string name, string html, int from)
    {
        var close = html.IndexOf("</" + name, from, StringComparison.OrdinalIgnoreCase);
        if (close < 0) return html.Length;
        var gt = html.IndexOf('>', close + name.Length + 2);
        return gt < 0 ? html.Length : gt + 1;
    }

    // MARK: Tree

    private void AppendText(string raw)
    {
        if (raw.Length == 0) return;
        var text = TdxHtmlText.DecodeEntities(raw.Replace("&nbsp;", "\u00A0"));
        if (Top.Children.Count > 0 && Top.Children[^1].IsText)
        {
            Top.Children[^1].Append(text);
            return;
        }
        if (!Count()) return;
        Top.Children.Add(TdxNode.ForText(text));
    }

    private bool Count()
    {
        _nodeCount++;
        if (_nodeCount > MaxNodes) Failed = true;
        return !Failed;
    }

    private void OpenTag(string name, string attrs, bool selfClosing)
    {
        CloseImplied(name);
        if (!Count()) return;
        var node = new TdxNode(name, attrs);
        Top.Children.Add(node);
        if (VoidTags.Contains(name) || selfClosing) return;
        if (_stack.Count >= MaxDepth)
        {
            Failed = true;
            return;
        }
        _stack.Add(node);
    }

    private static readonly string[] ListBarriers = ["table", "td", "th", "blockquote"];
    private static readonly string[] TableBarriers = ["blockquote"];
    private static readonly string[] RowBarriers = ["table"];
    private static readonly string[] CellBarriers = ["tr", "table"];
    private static readonly string[] ItemBarriers = ["ul", "ol"];
    private static readonly string[] DefaultBarriers = ["td", "th", "table", "li", "blockquote"];

    private void CloseTag(string name)
    {
        if (VoidTags.Contains(name)) return;
        // Don't let a stray close tag reach out of a table cell, list item or
        // quote and cut off its parent. Structural tags may close the unclosed
        // items inside them, which HTML allows.
        var barriers = name switch
        {
            "ul" or "ol" => ListBarriers,
            "table" => TableBarriers,
            "tr" or "thead" or "tbody" or "tfoot" => RowBarriers,
            "td" or "th" => CellBarriers,
            "li" => ItemBarriers,
            _ => DefaultBarriers,
        };
        for (var index = _stack.Count - 1; index >= 1; index--)
        {
            var tag = _stack[index].Tag;
            if (tag == name)
            {
                _stack.RemoveRange(index, _stack.Count - index);
                return;
            }
            if (Array.IndexOf(barriers, tag) >= 0) return;
        }
    }

    /// <summary>
    /// HTML closes some elements implicitly: a new &lt;li&gt; ends the open
    /// one, a new &lt;tr&gt; ends the open row, a block ends an open paragraph.
    /// </summary>
    private void CloseImplied(string name)
    {
        switch (name)
        {
            case "li": PopIfOpen(["li"], ["ul", "ol"]); break;
            case "td" or "th": PopIfOpen(["td", "th"], ["tr", "table"]); break;
            case "tr": PopIfOpen(["tr"], ["table"]); break;
            case "thead" or "tbody" or "tfoot": PopIfOpen(["thead", "tbody", "tfoot"], ["table"]); break;
            case "p" or "div" or "ul" or "ol" or "table" or "pre" or "blockquote" or "hr"
                or "h1" or "h2" or "h3" or "h4" or "h5" or "h6"
                or "section" or "article" or "dl" or "figure":
                PopIfOpen(["p"], ["td", "th", "li", "blockquote", "div", "table"]);
                break;
        }
    }

    private void PopIfOpen(string[] targets, string[] barrier)
    {
        for (var index = _stack.Count - 1; index >= 1; index--)
        {
            var tag = _stack[index].Tag;
            if (Array.IndexOf(targets, tag) >= 0)
            {
                _stack.RemoveRange(index, _stack.Count - index);
                return;
            }
            if (Array.IndexOf(barrier, tag) >= 0) return;
        }
    }
}

/// <summary>Turns the tree into blocks.</summary>
internal sealed class TdxBlockWalker(Uri? webRoot)
{
    private const int MaxTableRows = 500;
    private const int MaxTableColumns = 50;

    private static readonly HashSet<string> BlockContainers = new(StringComparer.Ordinal)
    {
        "p", "div", "section", "article", "aside", "header", "footer", "main", "nav", "figure", "figcaption",
        "details", "summary", "address", "center", "form", "fieldset", "legend", "dl", "dt", "dd", "body", "html",
        "hgroup", "li", "tr", "thead", "tbody", "tfoot", "td", "th", "caption", "colgroup",
    };

    private static readonly HashSet<string> InlineBlocks = new(StringComparer.Ordinal)
    {
        "h1", "h2", "h3", "h4", "h5", "h6", "ul", "ol", "table", "pre", "blockquote",
    };

    private const char HardBreak = TdxRichBody.HardBreak;

    public void Walk(IReadOnlyList<TdxNode> nodes, TdxStyle style, Uri? link, List<TdxBlock> output, List<TdxRun> pending)
    {
        foreach (var node in nodes)
        {
            if (node.IsText)
            {
                pending.Add(new TdxRun(node.Text, style, link));
                continue;
            }
            var tag = node.Tag;
            if (Inline(tag, node.Attrs, style, link, out var innerStyle, out var innerLink))
            {
                Walk(node.Children, innerStyle, innerLink, output, pending);
                continue;
            }
            switch (tag)
            {
                case "br":
                    pending.Add(new TdxRun(HardBreak.ToString(), style, link));
                    break;
                case "img":
                    Flush(pending, output);
                    if (Image(node) is { } image) output.Add(new TdxImageBlock(image));
                    break;
                case "hr":
                    Flush(pending, output);
                    output.Add(new TdxRule());
                    break;
                case "h1" or "h2" or "h3" or "h4" or "h5" or "h6":
                {
                    Flush(pending, output);
                    var level = tag[1] - '0';
                    var runs = Finalize(CollectInline(node.Children, style, link));
                    if (runs.Count > 0) output.Add(new TdxHeading(level, runs.ToImmutableArray()));
                    break;
                }
                case "pre":
                {
                    Flush(pending, output);
                    var code = Preformatted(node);
                    if (!string.IsNullOrWhiteSpace(code)) output.Add(new TdxCodeBlock(code));
                    break;
                }
                case "ul" or "ol":
                {
                    Flush(pending, output);
                    if (BuildList(node, tag == "ol", style, link) is { } list) output.Add(list);
                    break;
                }
                case "blockquote":
                {
                    Flush(pending, output);
                    var inner = new List<TdxBlock>();
                    var innerPending = new List<TdxRun>();
                    Walk(node.Children, style, link, inner, innerPending);
                    Flush(innerPending, inner);
                    if (inner.Count > 0) output.Add(new TdxQuote(inner.ToImmutableArray()));
                    break;
                }
                case "table":
                {
                    Flush(pending, output);
                    if (BuildTable(node, style, link) is { } table)
                    {
                        output.Add(table);
                    }
                    else
                    {
                        Walk(node.Children, style, link, output, pending);
                        Flush(pending, output);
                    }
                    break;
                }
                default:
                    if (BlockContainers.Contains(tag))
                    {
                        Flush(pending, output);
                        var before = output.Count;
                        Walk(node.Children, style, link, output, pending);
                        Flush(pending, output);
                        // A paragraph holding only a line break is a deliberate blank line.
                        if (output.Count == before && IsBlankLine(node)) output.Add(new TdxParagraph(default));
                    }
                    else
                    {
                        // An unknown tag shows only its text.
                        Walk(node.Children, style, link, output, pending);
                    }
                    break;
            }
        }
    }

    /// <summary>
    /// A &lt;p&gt; that is empty or holds only whitespace, non-breaking spaces
    /// and line breaks, or a &lt;div&gt; that holds a line break or
    /// non-breaking space and nothing else. Editors write these for a blank line.
    /// </summary>
    private static bool IsBlankLine(TdxNode node)
    {
        if (node.Tag != "p" && node.Tag != "div") return false;
        var sawBreak = false;
        foreach (var child in node.Children)
        {
            if (child.IsText)
            {
                if (!child.Text.All(c => IsCollapsible(c) || c == '\u00A0')) return false;
                if (child.Text.Contains('\u00A0')) sawBreak = true;
            }
            else if (child.Tag == "br")
            {
                sawBreak = true;
            }
            else
            {
                return false;
            }
        }
        return node.Tag == "p" || sawBreak;
    }

    public void Flush(List<TdxRun> pending, List<TdxBlock> output)
    {
        var runs = Finalize(pending);
        pending.Clear();
        if (runs.Count > 0) output.Add(new TdxParagraph(runs.ToImmutableArray()));
    }

    // MARK: Inline

    /// <summary>
    /// The style and link in force inside <paramref name="tag"/>; false when
    /// it is not an inline formatting element.
    /// </summary>
    private bool Inline(string tag, string attrs, TdxStyle style, Uri? link, out TdxStyle newStyle, out Uri? newLink)
    {
        newStyle = style;
        newLink = link;
        switch (tag)
        {
            case "b" or "strong": newStyle |= TdxStyle.Bold; break;
            case "i" or "em" or "cite" or "dfn" or "var": newStyle |= TdxStyle.Italic; break;
            case "u" or "ins": newStyle |= TdxStyle.Underline; break;
            case "s" or "strike" or "del": newStyle |= TdxStyle.Strikethrough; break;
            case "code" or "kbd" or "samp" or "tt": newStyle |= TdxStyle.Code; break;
            case "a":
                if (TdxHtmlText.Attribute("href", attrs) is { } href)
                {
                    newLink = TdxHtmlText.LinkTarget(TdxHtmlText.DecodeEntities(href), webRoot);
                }
                break;
            case "span" or "font" or "mark" or "small" or "big" or "sub" or "sup" or "abbr" or "acronym" or "label"
                or "q" or "time" or "bdi" or "bdo" or "data" or "wbr" or "ruby" or "rt" or "rp":
                break;
            default:
                return false;
        }
        newStyle |= CssStyle(attrs);
        return true;
    }

    /// <summary>
    /// Formatting an inline <c>style</c> attribute asks for. Editors that paste
    /// from other apps write bold and italic this way instead of with tags.
    /// </summary>
    private static TdxStyle CssStyle(string attrs)
    {
        if (TdxHtmlText.Attribute("style", attrs)?.ToLowerInvariant() is not { } css) return TdxStyle.None;
        var style = TdxStyle.None;
        foreach (var declaration in css.Split(';'))
        {
            var parts = declaration.Split(':', 2);
            if (parts.Length != 2) continue;
            var value = parts[1].Trim();
            switch (parts[0].Trim())
            {
                case "font-weight":
                    if (value is "bold" or "bolder"
                        || (int.TryParse(value, System.Globalization.NumberStyles.AllowLeadingSign,
                            System.Globalization.CultureInfo.InvariantCulture, out var weight) && weight >= 600))
                    {
                        style |= TdxStyle.Bold;
                    }
                    break;
                case "font-style":
                    if (value is "italic" or "oblique") style |= TdxStyle.Italic;
                    break;
                case "text-decoration" or "text-decoration-line":
                    if (value.Contains("underline", StringComparison.Ordinal)) style |= TdxStyle.Underline;
                    if (value.Contains("line-through", StringComparison.Ordinal)) style |= TdxStyle.Strikethrough;
                    break;
            }
        }
        return style;
    }

    /// <summary>
    /// Inline content of <paramref name="nodes"/>, for a heading or a table
    /// cell: block elements inside become line breaks, list items get a bullet.
    /// </summary>
    private List<TdxRun> CollectInline(IReadOnlyList<TdxNode> nodes, TdxStyle style, Uri? link)
    {
        var runs = new List<TdxRun>();
        CollectInline(nodes, style, link, runs);
        return runs;
    }

    private void CollectInline(IReadOnlyList<TdxNode> nodes, TdxStyle style, Uri? link, List<TdxRun> runs)
    {
        void EnsureBreak()
        {
            if (runs.Count == 0 || runs[^1].Text.EndsWith(HardBreak)) return;
            runs.Add(new TdxRun(HardBreak.ToString()));
        }

        foreach (var node in nodes)
        {
            if (node.IsText)
            {
                runs.Add(new TdxRun(node.Text, style, link));
                continue;
            }
            if (Inline(node.Tag, node.Attrs, style, link, out var innerStyle, out var innerLink))
            {
                CollectInline(node.Children, innerStyle, innerLink, runs);
                continue;
            }
            switch (node.Tag)
            {
                case "br":
                    runs.Add(new TdxRun(HardBreak.ToString()));
                    break;
                case "img":
                    break;
                case "td" or "th":
                    CollectInline(node.Children, style, link, runs);
                    runs.Add(new TdxRun(" "));
                    break;
                case "li":
                    EnsureBreak();
                    runs.Add(new TdxRun("• "));
                    CollectInline(node.Children, style, link, runs);
                    EnsureBreak();
                    break;
                default:
                {
                    var isBlock = BlockContainers.Contains(node.Tag) || InlineBlocks.Contains(node.Tag);
                    if (isBlock) EnsureBreak();
                    CollectInline(node.Children, style, link, runs);
                    if (isBlock) EnsureBreak();
                    break;
                }
            }
        }
    }

    // MARK: Whitespace and links

    private static bool IsCollapsible(char c) => c is ' ' or '\t' or '\n' or '\r' or '\f';

    private sealed class Piece(string text, TdxStyle style, Uri? link)
    {
        public string Text { get; set; } = text;

        public TdxStyle Style { get; } = style;

        public Uri? Link { get; } = link;
    }

    /// <summary>
    /// Collapse whitespace the way a browser does, turn hard breaks into
    /// newlines, trim both ends, link bare web and email addresses, and merge
    /// neighbours that share a style. Empty when nothing visible is left.
    /// </summary>
    public List<TdxRun> Finalize(List<TdxRun> runs)
    {
        var collapsed = new List<Piece>();
        var atLineStart = true;
        var afterSpace = false;
        foreach (var run in runs)
        {
            var text = new StringBuilder(run.Text.Length);
            foreach (var c in run.Text)
            {
                if (c == HardBreak)
                {
                    // No space dangles at the end of a line.
                    if (afterSpace)
                    {
                        if (text.Length > 0 && text[^1] == ' ')
                        {
                            text.Length--;
                        }
                        else if (collapsed.Count > 0 && collapsed[^1].Text.EndsWith(' '))
                        {
                            collapsed[^1].Text = collapsed[^1].Text[..^1];
                        }
                    }
                    text.Append('\n');
                    atLineStart = true;
                    afterSpace = false;
                }
                else if (IsCollapsible(c))
                {
                    if (!atLineStart && !afterSpace)
                    {
                        text.Append(' ');
                        afterSpace = true;
                    }
                }
                else
                {
                    text.Append(c);
                    atLineStart = false;
                    afterSpace = false;
                }
            }
            if (text.Length > 0) collapsed.Add(new Piece(text.ToString(), run.Style, run.Link));
        }

        // Newlines at either end are not content.
        var low = 0;
        while (low < collapsed.Count)
        {
            var trimmed = collapsed[low].Text.TrimStart('\n');
            if (trimmed.Length == 0) { low++; continue; }
            collapsed[low].Text = trimmed;
            break;
        }
        var high = collapsed.Count;
        while (high > low)
        {
            var trimmed = collapsed[high - 1].Text.TrimEnd('\n', ' ');
            if (trimmed.Length == 0) { high--; continue; }
            collapsed[high - 1].Text = trimmed;
            break;
        }
        var kept = collapsed.GetRange(low, high - low);
        if (!kept.Any(p => !string.IsNullOrWhiteSpace(p.Text))) return [];

        var linked = new List<Piece>(kept.Count);
        foreach (var piece in kept)
        {
            if (piece.Link is not null || piece.Style.HasFlag(TdxStyle.Code))
            {
                linked.Add(piece);
                continue;
            }
            foreach (var (text, link) in TdxHtmlText.LinkRuns(piece.Text))
            {
                linked.Add(new Piece(text, piece.Style, link));
            }
        }
        return CanonicalRuns(linked);
    }

    /// <summary>
    /// Runs in their one canonical form: whitespace at the edge of a styled or
    /// linked run sits outside it as plain text, empty runs are gone and
    /// neighbours with the same style and link are merged.
    /// </summary>
    private static List<TdxRun> CanonicalRuns(List<Piece> pieces)
    {
        static bool IsEdge(char c) => c == ' ' || c == '\n';

        var split = new List<(string Text, TdxStyle Style, Uri? Link)>();
        foreach (var piece in pieces)
        {
            var text = piece.Text;
            if (text.Length == 0) continue;
            if (piece.Style == TdxStyle.None && piece.Link is null)
            {
                split.Add((text, TdxStyle.None, null));
                continue;
            }
            var leading = 0;
            while (leading < text.Length && IsEdge(text[leading])) leading++;
            if (leading == text.Length)
            {
                split.Add((text, TdxStyle.None, null));
                continue;
            }
            var trailing = 0;
            while (IsEdge(text[text.Length - 1 - trailing])) trailing++;
            if (leading > 0) split.Add((text[..leading], TdxStyle.None, null));
            split.Add((text.Substring(leading, text.Length - leading - trailing), piece.Style, piece.Link));
            if (trailing > 0) split.Add((text[^trailing..], TdxStyle.None, null));
        }

        var merged = new List<TdxRun>();
        var builder = new StringBuilder();
        TdxStyle currentStyle = TdxStyle.None;
        Uri? currentLink = null;
        var open = false;
        foreach (var (text, style, link) in split)
        {
            if (open && currentStyle == style && Equals(currentLink, link))
            {
                builder.Append(text);
                continue;
            }
            if (open) merged.Add(new TdxRun(builder.ToString(), currentStyle, currentLink));
            builder.Clear().Append(text);
            currentStyle = style;
            currentLink = link;
            open = true;
        }
        if (open) merged.Add(new TdxRun(builder.ToString(), currentStyle, currentLink));
        return merged;
    }

    // MARK: Elements

    private TdxBodyImage? Image(TdxNode node)
    {
        var shown = TdxHtmlText.Attribute("src", node.Attrs) is { } src
            ? TdxHtmlText.ResolveImage(TdxHtmlText.DecodeEntities(src), webRoot)
            : null;
        // TeamDynamix's uploader writes a thumbnail in src and the original in
        // data-image-url; a card wants the original.
        var full = TdxHtmlText.Attribute("data-image-url", node.Attrs) is { } dataUrl
            ? TdxHtmlText.ResolveImage(TdxHtmlText.DecodeEntities(dataUrl), webRoot)
            : null;
        var source = full ?? shown;
        if (source is null) return null;
        string? alt = null;
        if (TdxHtmlText.Attribute("alt", node.Attrs) is { } rawAlt)
        {
            var trimmed = TdxHtmlText.DecodeEntities(rawAlt).Trim();
            if (trimmed.Length > 0) alt = trimmed;
        }
        return new TdxBodyImage(source, source == shown ? null : shown, alt);
    }

    /// <summary>The text of a &lt;pre&gt;, line breaks and indentation intact.</summary>
    private static string Preformatted(TdxNode node)
    {
        var text = new StringBuilder();
        void Gather(IReadOnlyList<TdxNode> nodes)
        {
            foreach (var child in nodes)
            {
                if (child.IsText) text.Append(child.Text);
                else if (child.Tag == "br") text.Append('\n');
                else Gather(child.Children);
            }
        }
        Gather(node.Children);
        var result = text.ToString().Replace("\r\n", "\n").Replace('\r', '\n').Replace('\u00A0', ' ');
        if (result.StartsWith('\n')) result = result[1..];
        return result.TrimEnd('\n');
    }

    private TdxList? BuildList(TdxNode node, bool ordered, TdxStyle style, Uri? link)
    {
        var items = new List<EquatableArray<TdxBlock>>();
        foreach (var child in node.Children)
        {
            var inner = new List<TdxBlock>();
            var pending = new List<TdxRun>();
            if (child.Tag == "li")
            {
                Walk(child.Children, style, link, inner, pending);
            }
            else if (child.IsText && string.IsNullOrWhiteSpace(child.Text))
            {
                continue;
            }
            else
            {
                Walk([child], style, link, inner, pending);
            }
            Flush(pending, inner);
            if (inner.Count > 0) items.Add(inner.ToImmutableArray());
        }
        if (items.Count == 0) return null;

        // A hostile start near the integer limit would overflow the item numbering.
        var start = 1;
        if (ordered
            && TdxHtmlText.Attribute("start", node.Attrs) is { } rawStart
            && int.TryParse(rawStart, System.Globalization.NumberStyles.AllowLeadingSign,
                System.Globalization.CultureInfo.InvariantCulture, out var parsed)
            && parsed >= 0 && parsed <= TdxRichBody.MaxListStart)
        {
            start = parsed;
        }
        return new TdxList(ordered, start, items.ToImmutableArray());
    }

    // MARK: Tables

    private sealed record RawCell(List<TdxRun> Runs, bool IsHeader, TdxAlignment? Alignment, int Span);

    private sealed class RawRow(List<RawCell> cells, bool header)
    {
        public List<RawCell> Cells { get; } = cells;

        public bool Header { get; set; } = header;
    }

    private TdxTable? BuildTable(TdxNode node, TdxStyle style, Uri? link)
    {
        var rowNodes = new List<(TdxNode Node, bool InHead)>();
        var caption = new List<TdxRun>();
        void Gather(IReadOnlyList<TdxNode> nodes, bool inHead)
        {
            foreach (var child in nodes)
            {
                switch (child.Tag)
                {
                    case "tr": rowNodes.Add((child, inHead)); break;
                    case "thead": Gather(child.Children, true); break;
                    case "tbody" or "tfoot": Gather(child.Children, false); break;
                    case "caption": caption = Finalize(CollectInline(child.Children, style, link)); break;
                }
            }
        }
        Gather(node.Children, false);
        if (rowNodes.Count == 0 || rowNodes.Count > MaxTableRows) return null;

        var rawRows = new List<RawRow>();
        foreach (var (rowNode, inHead) in rowNodes)
        {
            var cells = new List<RawCell>();
            foreach (var cell in rowNode.Children.Where(c => c.Tag is "td" or "th"))
            {
                long rawValue = 1;
                if (TdxHtmlText.Attribute("colspan", cell.Attrs) is { } rawSpan
                    && long.TryParse(rawSpan, System.Globalization.NumberStyles.AllowLeadingSign,
                        System.Globalization.CultureInfo.InvariantCulture, out var parsedSpan))
                {
                    rawValue = parsedSpan;
                }
                var span = (int)Math.Min(Math.Max(rawValue, 1), MaxTableColumns);
                cells.Add(new RawCell(
                    Finalize(CollectInline(cell.Children, style, link)),
                    cell.Tag == "th",
                    AlignmentOf(cell.Attrs),
                    span));
            }
            if (cells.Count == 0) continue;
            rawRows.Add(new RawRow(cells, inHead || cells.All(c => c.IsHeader)));
        }
        if (rawRows.Count == 0) return null;

        // A first row made only of bold cells is a header written without
        // <th>, which editors commonly produce.
        if (rawRows.Count > 1 && !rawRows[0].Header
            && rawRows[0].Cells.All(c => c.Runs.Count > 0 && c.Runs.All(r => r.Style.HasFlag(TdxStyle.Bold))))
        {
            rawRows[0].Header = true;
        }
        var columnCount = rawRows.Max(r => r.Cells.Sum(c => c.Span));
        if (columnCount <= 0 || columnCount > MaxTableColumns) return null;

        // A column takes the first alignment any of its cells states.
        var columnAlignment = new TdxAlignment?[columnCount];
        foreach (var row in rawRows)
        {
            var column = 0;
            foreach (var cell in row.Cells)
            {
                if (cell.Span == 1 && column < columnCount && columnAlignment[column] is null)
                {
                    columnAlignment[column] = cell.Alignment;
                }
                column += cell.Span;
            }
        }

        // Only the rows at the top that are headers count as the header.
        var leadingHeader = true;
        var rows = new List<TdxRow>();
        foreach (var row in rawRows)
        {
            leadingHeader = leadingHeader && row.Header;
            var column = 0;
            var cells = new List<TdxCell>();
            foreach (var cell in row.Cells)
            {
                var resolved = cell.Alignment
                    ?? (column < columnCount ? columnAlignment[column] : null)
                    ?? TdxAlignment.Leading;
                cells.Add(new TdxCell(cell.Runs.ToImmutableArray(), cell.IsHeader || leadingHeader, resolved, cell.Span));
                column += cell.Span;
            }
            rows.Add(new TdxRow(cells.ToImmutableArray(), leadingHeader));
        }
        return new TdxTable(caption.ToImmutableArray(), rows.ToImmutableArray(), columnCount);
    }

    private static TdxAlignment? AlignmentOf(string attrs)
    {
        var value = TdxHtmlText.Attribute("align", attrs)?.ToLowerInvariant();
        if (TdxHtmlText.Attribute("style", attrs)?.ToLowerInvariant() is { } css)
        {
            foreach (var declaration in css.Split(';'))
            {
                var parts = declaration.Split(':', 2);
                if (parts.Length == 2 && parts[0].Trim() == "text-align") value = parts[1].Trim();
            }
        }
        return value switch
        {
            "right" or "end" => TdxAlignment.Trailing,
            "center" => TdxAlignment.Center,
            "left" or "start" or "justify" => TdxAlignment.Leading,
            _ => null,
        };
    }
}
