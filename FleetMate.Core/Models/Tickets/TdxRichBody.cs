using System.Collections.Immutable;

namespace FleetMate.Core.Models.Tickets;

/// <summary>Bold, italic and the other inline styles a run can carry.</summary>
[Flags]
public enum TdxStyle
{
    None = 0,
    Bold = 1 << 0,
    Italic = 1 << 1,
    Code = 1 << 2,
    Strikethrough = 1 << 3,
    Underline = 1 << 4,
}

/// <summary>A stretch of text with one style and, optionally, one link target.</summary>
/// <remarks>A line break inside a paragraph is a "\n" in <see cref="Text"/>.</remarks>
public sealed record TdxRun(string Text, TdxStyle Style = TdxStyle.None, Uri? Link = null);

public enum TdxAlignment
{
    Leading,
    Center,
    Trailing,
}

public sealed record TdxCell(
    EquatableArray<TdxRun> Runs,
    bool IsHeader = false,
    TdxAlignment Alignment = TdxAlignment.Leading,
    int ColumnSpan = 1)
{
    public string Text => string.Concat(Runs.Select(r => r.Text));
}

public sealed record TdxRow(EquatableArray<TdxCell> Cells, bool IsHeader = false);

/// <summary>An image a body refers to. Nothing here loads it.</summary>
/// <param name="Source">What to show: the full-size image when the HTML names one.</param>
/// <param name="Fallback">The displayed <c>src</c> when <paramref name="Source"/> is a different, full-size image.</param>
public sealed record TdxBodyImage(TdxImageSource Source, TdxImageSource? Fallback, string? Alt)
{
    public Uri? RemoteUri => Source.RemoteUri;

    /// <summary>The sources worth trying, in order: the image, then its fallback.</summary>
    public IReadOnlyList<TdxImageSource> Sources => Fallback is { } fallback ? [Source, fallback] : [Source];

    /// <summary>True when the image or its fallback lives off the TeamDynamix host, so loading either would contact a third party.</summary>
    public bool HasExternalSource(Uri? tdxBase) => Sources.Any(s => TdxImageAuthPolicy.IsExternal(s, tdxBase));

    /// <summary>The sources that may be fetched now: inline data and TeamDynamix-host images always, anything else only once external images are allowed.</summary>
    public IReadOnlyList<TdxImageSource> LoadableSources(Uri? tdxBase, bool allowExternal) =>
        Sources.Where(s => allowExternal || !TdxImageAuthPolicy.IsExternal(s, tdxBase)).ToList();

    /// <summary>
    /// A file name for saves, given the image's bytes. The extension always
    /// comes from the sniffed type, never from the URL, so a comment cannot
    /// stage an <c>.exe</c> or <c>.html</c> by naming it that; the base name
    /// comes from the URL only after it is made a plain name, else "image".
    /// Null when the bytes are not an accepted image.
    /// </summary>
    public string? FileName(ReadOnlySpan<byte> data) =>
        TdxImageTypes.Sniff(data) is { } type
            ? $"{(RemoteUri is { } uri ? TdxImageFileNaming.BaseName(uri) : null) ?? "image"}.{type.Extension()}"
            : null;
}

/// <summary>Either an http(s) address or bytes carried in the HTML as a <c>data:</c> URI.</summary>
public sealed record TdxImageSource(Uri? RemoteUri, EquatableArray<byte> InlineData, string? MimeType)
{
    public static TdxImageSource Remote(Uri uri) => new(uri, default, null);

    public static TdxImageSource Inline(byte[] data, string mimeType) =>
        new(null, EquatableArray<byte>.From(data), mimeType);
}

/// <summary>A block of a ticket body.</summary>
public abstract record TdxBlock;

public sealed record TdxParagraph(EquatableArray<TdxRun> Runs) : TdxBlock;

public sealed record TdxHeading(int Level, EquatableArray<TdxRun> Runs) : TdxBlock;

public sealed record TdxCodeBlock(string Code) : TdxBlock;

/// <summary>A list. Each item is a sequence of blocks: usually a paragraph, then any nested list.</summary>
public sealed record TdxList(bool Ordered, int Start, EquatableArray<EquatableArray<TdxBlock>> Items) : TdxBlock;

public sealed record TdxQuote(EquatableArray<TdxBlock> Blocks) : TdxBlock;

public sealed record TdxTable(EquatableArray<TdxRun> Caption, EquatableArray<TdxRow> Rows, int ColumnCount) : TdxBlock
{
    /// <summary>How many rows at the top are headers.</summary>
    public int HeaderRowCount => Rows.TakeWhile(r => r.IsHeader).Count();

    /// <summary>
    /// Tab-separated rows, which Excel and a text editor both paste as a
    /// grid. Line breaks inside a cell become spaces.
    /// </summary>
    public string TabSeparated =>
        string.Join("\n", Rows.Select(row => string.Join("\t", row.Cells.Select(c => c.Text.Replace('\n', ' ')))));
}

public sealed record TdxRule : TdxBlock;

public sealed record TdxImageBlock(TdxBodyImage Image) : TdxBlock;

/// <summary>
/// A ticket comment's or description's HTML as formatted blocks: headings,
/// paragraphs with bold, italic and code runs, lists, quotes, code blocks,
/// tables and images.
/// </summary>
/// <remarks>
/// <para>
/// The input is another person's HTML, so the parser never executes or loads
/// anything: <c>script</c>, <c>style</c> and similar elements are dropped with
/// their contents, an unknown tag shows only its text, links are limited to
/// http(s) and mailto, and image sources are limited to http(s) and
/// <c>data:image/…</c>. It records a reference to an image and nothing more.
/// </para>
/// <para>
/// <see cref="Parse"/> returns null when the input is too large or too deeply
/// nested to trust; the caller then shows <see cref="PlainTextFromHtml"/>.
/// </para>
/// </remarks>
public sealed partial record TdxRichBody(EquatableArray<TdxBlock> Blocks)
{
    /// <summary>Longest HTML the parser will take, in characters.</summary>
    public const int MaxInputLength = 200_000;

    /// <summary>Largest ordered-list start accepted; anything else starts at 1.</summary>
    public const int MaxListStart = 1_000_000;

    internal const char HardBreak = '\u2028';

    public bool IsEmpty => Blocks.Count == 0;

    /// <summary>Every image in the body, in reading order, including those inside lists and quotes.</summary>
    public IReadOnlyList<TdxBodyImage> Images
    {
        get
        {
            var found = new List<TdxBodyImage>();
            Collect(Blocks, found);
            return found;
        }
    }

    private static void Collect(IEnumerable<TdxBlock> blocks, List<TdxBodyImage> found)
    {
        foreach (var block in blocks)
        {
            switch (block)
            {
                case TdxImageBlock image: found.Add(image.Image); break;
                case TdxQuote quote: Collect(quote.Blocks, found); break;
                case TdxList list:
                    foreach (var item in list.Items) Collect(item, found);
                    break;
            }
        }
    }

    /// <summary>
    /// The text alone, laid out the way a plain-text copy should read:
    /// blocks separated by a blank line, list items one per line with their
    /// numbers or bullets, table rows tab-separated, a line break as a new line.
    /// </summary>
    public string PlainText =>
        string.Join("\n\n", Blocks.Select(TextOf).Where(t => t.Length > 0));

    private static string TextOf(TdxBlock block)
    {
        switch (block)
        {
            case TdxParagraph p: return Join(p.Runs);
            case TdxHeading h: return Join(h.Runs);
            case TdxCodeBlock c: return c.Code;
            case TdxList list:
            {
                var lines = new List<string>();
                for (var index = 0; index < list.Items.Count; index++)
                {
                    var marker = list.Ordered ? $"{list.Start + index}. " : "• ";
                    var body = string.Join("\n", list.Items[index].Select(TextOf).Where(t => t.Length > 0));
                    var indent = new string(' ', marker.Length);
                    var parts = body.Split('\n');
                    for (var i = 0; i < parts.Length; i++)
                    {
                        lines.Add((i == 0 ? marker : indent) + parts[i]);
                    }
                }
                return string.Join("\n", lines);
            }
            case TdxQuote q:
            {
                var inner = string.Join("\n\n", q.Blocks.Select(TextOf).Where(t => t.Length > 0));
                return string.Join("\n", inner.Split('\n').Select(line => "> " + line));
            }
            case TdxTable t: return t.TabSeparated;
            case TdxRule: return "---";
            case TdxImageBlock i: return i.Image.Alt ?? "";
            default: return "";
        }
    }

    private static string Join(EquatableArray<TdxRun> runs) => string.Concat(runs.Select(r => r.Text));

    /// <summary>
    /// Parse <paramref name="html"/>, resolving relative links and image
    /// sources against <paramref name="webRoot"/>. Null when the input is too
    /// large, too deep or too busy to trust.
    /// </summary>
    public static TdxRichBody? Parse(string? html, Uri? webRoot = null)
    {
        html ??= "";
        if (html.Length > MaxInputLength) return null;

        var dom = new TdxDomBuilder();
        dom.Run(html);
        if (dom.Failed) return null;

        var walker = new TdxBlockWalker(webRoot);
        var blocks = new List<TdxBlock>();
        var pending = new List<TdxRun>();
        walker.Walk(dom.Root.Children, TdxStyle.None, null, blocks, pending);
        walker.Flush(pending, blocks);
        return new TdxRichBody(blocks.ToImmutableArray());
    }

    /// <summary>
    /// A body as plain text for copying, quoting and previews. Uses the
    /// formatted parse, and <see cref="FallbackPlainText"/> when the input is
    /// too large or deep for it.
    /// </summary>
    public static string PlainTextFromHtml(string? html, Uri? webRoot = null)
    {
        if (string.IsNullOrEmpty(html)) return "";
        var body = Parse(html, webRoot);
        return body is not null ? body.PlainText : FallbackPlainText(html);
    }

    /// <summary>
    /// Flatten HTML without building blocks: every closing block tag and
    /// <c>&lt;br&gt;</c> ends a line, list items start with a bullet, then tags
    /// go and entities decode. Blocks never run together. Runs in one linear
    /// pass, however large or hostile the input.
    /// </summary>
    public static string FallbackPlainText(string? html) => TdxHtmlText.FallbackPlainText(html ?? "");

    /// <summary>
    /// A ticket description as HTML for <see cref="Parse"/>. TeamDynamix stores
    /// them as HTML, but one saved as plain text has no tags and keeps its
    /// lines with newlines, which HTML would collapse; those are escaped and
    /// given line breaks.
    /// </summary>
    public static string HtmlForDescription(string? description)
    {
        description ??= "";
        if (description.Contains('<')) return description;
        return description
            .Replace("&", "&amp;")
            .Replace("\r\n", "\n")
            .Replace("\n", "<br>");
    }

}
