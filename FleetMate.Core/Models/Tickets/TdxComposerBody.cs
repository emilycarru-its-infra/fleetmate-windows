namespace FleetMate.Core.Models.Tickets;

/// <summary>
/// How a comment, reply or description being written is held as a string,
/// kept, restored and sent, as FleetMate for Mac does.
/// </summary>
/// <remarks>
/// A draft written in the rich editor is its HTML behind a marker comment, so
/// it can be saved and restored as the plain string drafts always were. A
/// draft saved before the editor existed has no marker and is plain text; it
/// is read as paragraphs, one per line. What is sent to the API is always the
/// HTML the model writes, or nothing when the draft is blank.
/// </remarks>
public static class TdxComposerBody
{
    public const string Marker = "<!--tdx-rich-->";

    /// <summary>The body a draft holds.</summary>
    public static TdxRichBody BodyFromDraft(string? draft)
    {
        draft ??= "";
        if (draft.StartsWith(Marker, StringComparison.Ordinal))
        {
            var html = draft[Marker.Length..];
            return TdxRichBody.Parse(html, null) ?? Plain(TdxRichBody.FallbackPlainText(html));
        }
        return Plain(draft);
    }

    /// <summary>Plain text as paragraphs: a line each, a blank line as a blank paragraph.</summary>
    public static TdxRichBody Plain(string? text)
    {
        var normalized = (text ?? "").Replace("\r\n", "\n").Trim();
        if (normalized.Length == 0) return new TdxRichBody(default);
        var blocks = normalized.Split('\n')
            .Select(line => (TdxBlock)new TdxParagraph(TdxRichBody.FinalizeRuns(line.Length == 0 ? Array.Empty<TdxRun>() : new[] { new TdxRun(line) })))
            .ToList();
        return new TdxRichBody(blocks.AsEquatable());
    }

    /// <summary>A body as a draft string; an empty string when there is nothing to say.</summary>
    public static string DraftFrom(TdxRichBody body) => IsBlank(body) ? "" : Marker + body.Html;

    /// <summary>Nothing but empty paragraphs: no words, no list, no quote, no table.</summary>
    public static bool IsBlank(TdxRichBody body) =>
        body.Blocks.All(b => b is TdxParagraph p && p.Runs.All(r => string.IsNullOrWhiteSpace(r.Text)));

    public static bool IsBlank(string? draft) => string.IsNullOrEmpty(draft) || IsBlank(BodyFromDraft(draft));

    /// <summary>
    /// The HTML to send for a draft: empty when the draft is blank, so a
    /// whitespace-only body is refused where it always was. Blank paragraphs
    /// left at the end, where the cursor rested, are not sent.
    /// </summary>
    public static string HtmlFromDraft(string? draft)
    {
        var body = BodyFromDraft(draft);
        return IsBlank(body) ? "" : TrimTrailingBlank(body).Html;
    }

    /// <summary>
    /// A draft as plain text, trimmed: what a workflow action's comment sends,
    /// because TeamDynamix takes no formatting there.
    /// </summary>
    public static string PlainTextFromDraft(string? draft) => BodyFromDraft(draft).PlainText.Trim();

    /// <summary>The body without blank paragraphs after its last content.</summary>
    public static TdxRichBody TrimTrailingBlank(TdxRichBody body)
    {
        var count = body.Blocks.Count;
        while (count > 0 && body.Blocks[count - 1] is TdxParagraph p && p.Runs.All(r => string.IsNullOrWhiteSpace(r.Text))) count--;
        return count == body.Blocks.Count ? body : new TdxRichBody(body.Blocks.Take(count).ToList().AsEquatable());
    }

    /// <summary>
    /// <paramref name="draft"/> with <paramref name="entryHtml"/> quoted ahead
    /// of it, as a block quote that opens with who wrote it, then an empty
    /// paragraph to type in. What rich text cannot hold (a table, an image) is
    /// flattened to text or left out.
    /// </summary>
    public static string DraftQuoting(string? entryHtml, string? author, string? draft, Uri? webRoot = null)
    {
        var quoted = TdxRichBody.Parse(TdxRichBody.HtmlForDescription(entryHtml), webRoot)?.FlattenedForRichText()
            ?? new TdxRichBody(default);
        var who = string.IsNullOrWhiteSpace(author) ? "Someone" : author.Trim();
        var intro = new TdxParagraph(TdxRichBody.FinalizeRuns([new TdxRun($"{who} wrote:")]));
        var blocks = new List<TdxBlock> { new TdxQuote(new TdxBlock[] { intro }.Concat(quoted.Blocks).ToList().AsEquatable()), new TdxParagraph(default) };
        blocks.AddRange(BodyFromDraft(draft).Blocks);
        return DraftFrom(new TdxRichBody(blocks.AsEquatable()));
    }
}
