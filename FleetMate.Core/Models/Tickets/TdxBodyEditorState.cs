namespace FleetMate.Core.Models.Tickets;

/// <summary>What is being edited: a ticket's description, or a draft comment or reply.</summary>
public enum TdxBodyEditorKind
{
    Description,
    Draft,
}

public static class TdxEditModePreference
{
    /// <summary>The stored form of a mode, the same words FleetMate for Mac keeps.</summary>
    public static string Key(this TdxEditMode mode) => mode == TdxEditMode.Markdown ? "markdown" : "richText";

    /// <summary>The mode a stored value names; Rich Text when there is none.</summary>
    public static TdxEditMode FromKey(string? key) =>
        string.Equals(key, "markdown", StringComparison.OrdinalIgnoreCase) ? TdxEditMode.Markdown : TdxEditMode.RichText;
}

/// <summary>
/// The state behind the ticket body editor, shared by the description, comment
/// and reply boxes: the body being written, which of Rich Text and Markdown
/// holds it, and why a mode is unavailable. It carries no controls. Whatever
/// is saved or posted is <see cref="TdxRichBody.Html"/> of the body, written
/// by the model, never what a text box produced.
/// </summary>
/// <remarks>
/// A mode that cannot hold the body without losing something is unavailable,
/// with the reason shown; a body that neither mode can hold is not editable
/// (<see cref="Mode"/> is null) and is kept as it is.
/// </remarks>
public sealed class TdxBodyEditorState
{
    private readonly TdxBodyEditorKind _kind;
    private readonly TdxRichBody? _original;
    private List<TdxBlock> _payloads = [];

    private TdxBodyEditorState(TdxBodyEditorKind kind, TdxRichBody? original)
    {
        _kind = kind;
        _original = original;
        Working = original ?? new TdxRichBody(default);
    }

    /// <summary>Edit a ticket description from its HTML.</summary>
    public static TdxBodyEditorState ForDescription(string? html, TdxEditMode preferred, Uri? webRoot = null)
    {
        var parsed = TdxRichBody.Parse(TdxRichBody.HtmlForDescription(html), webRoot);
        var state = new TdxBodyEditorState(TdxBodyEditorKind.Description, parsed);
        if (parsed is null)
        {
            state.Notice = Unavailable(["the body is too large"]);
            return state;
        }
        state.Choose(preferred, "body");
        return state;
    }

    /// <summary>Edit a comment or reply from the draft string it is held as.</summary>
    public static TdxBodyEditorState ForDraft(string? draft, TdxEditMode preferred)
    {
        var state = new TdxBodyEditorState(TdxBodyEditorKind.Draft, null) { Working = TdxComposerBody.BodyFromDraft(draft) };
        state.Choose(preferred, "text");
        return state;
    }

    /// <summary>
    /// Why a description cannot be edited in either mode, or null when it can
    /// be edited in at least one. For disabling an Edit button with a reason.
    /// </summary>
    public static string? UnavailableNotice(string? html, Uri? webRoot = null)
    {
        var body = TdxRichBody.Parse(TdxRichBody.HtmlForDescription(html), webRoot);
        if (body is null) return Unavailable(["the body is too large"]);
        var rich = body.EditingBlockers(TdxEditMode.RichText);
        var markdown = body.EditingBlockers(TdxEditMode.Markdown);
        if (rich.Count == 0 || markdown.Count == 0) return null;
        return Unavailable(rich.Concat(markdown).Distinct().ToList());
    }

    public static string Unavailable(IReadOnlyList<string> reasons) =>
        $"This body has formatting that can’t be edited here without losing it: {string.Join(", ", reasons)}. It is kept as it is.";

    /// <summary>The mode in use, or null when neither can hold the body.</summary>
    public TdxEditMode? Mode { get; private set; }

    /// <summary>Why a mode is unavailable, or null when nothing needs saying.</summary>
    public string? Notice { get; private set; }

    /// <summary>The body as last written.</summary>
    public TdxRichBody Working { get; private set; }

    /// <summary>The Markdown shown in Markdown mode; set again each time the mode is entered.</summary>
    public string MarkdownText { get; private set; } = "";

    /// <summary>The paragraphs to load in Rich Text mode; set again each time the mode is entered.</summary>
    public IReadOnlyList<TdxEditorParagraph> Paragraphs { get; private set; } = [];

    /// <summary>Counts each time a mode is entered, so a box knows its content must be loaded again.</summary>
    public int Generation { get; private set; }

    private void Choose(TdxEditMode preferred, string what)
    {
        var other = preferred == TdxEditMode.RichText ? TdxEditMode.Markdown : TdxEditMode.RichText;
        var blockers = Working.EditingBlockers(preferred);
        if (blockers.Count == 0)
        {
            Prepare(preferred);
            Notice = null;
        }
        else if (Working.EditingBlockers(other).Count == 0)
        {
            Prepare(other);
            Notice = $"{preferred.Title()} isn’t available for this {what}: {string.Join(", ", blockers)}.";
        }
        else
        {
            Mode = null;
            Notice = Unavailable(blockers.Concat(Working.EditingBlockers(other)).Distinct().ToList());
        }
    }

    private void Prepare(TdxEditMode mode)
    {
        if (mode == TdxEditMode.Markdown)
        {
            MarkdownText = Working.Markdown;
        }
        else
        {
            var lines = Working.Lines ?? [];
            Paragraphs = TdxEditorParagraph.From(lines);
            _payloads = lines.Where(l => l.Kind == TdxLineKind.Opaque && l.Payload is not null).Select(l => l.Payload!).ToList();
        }
        Generation++;
        Mode = mode;
    }

    /// <summary>Switch mode, keeping the body. False, with the reasons as the notice, when the other mode would lose something.</summary>
    public bool TrySwitch(TdxEditMode to)
    {
        if (Mode is not { } current || current == to) return false;
        var reasons = Working.EditingBlockers(to);
        if (reasons.Count > 0)
        {
            Notice = $"{to.Title()} isn’t available for this {(_kind == TdxBodyEditorKind.Description ? "body" : "text")}: {string.Join(", ", reasons)}.";
            return false;
        }
        Notice = null;
        Prepare(to);
        return true;
    }

    /// <summary>The Rich Text box changed: take the body its paragraphs hold. False when a table the box carries went missing, so nothing is taken.</summary>
    public bool SetParagraphs(IReadOnlyList<TdxEditorParagraph> paragraphs)
    {
        var lines = TdxEditorParagraph.ToLines(paragraphs).ToList();
        var opaque = lines.Count(l => l.Kind == TdxLineKind.Opaque);
        if (opaque != _payloads.Count)
        {
            Notice = "A table in this text went missing from the editor, so the change was not taken. Cancel and start again to keep it.";
            return false;
        }
        var next = 0;
        for (var index = 0; index < lines.Count; index++)
        {
            if (lines[index].Kind == TdxLineKind.Opaque) lines[index] = lines[index] with { Payload = _payloads[next++] };
        }
        Working = TdxRichBody.FromLines(lines);
        return true;
    }

    /// <summary>The Markdown box changed: take the body its text reads as. False when the text is too large to read.</summary>
    public bool SetMarkdown(string? text)
    {
        MarkdownText = text ?? "";
        if (TdxRichBody.ParseMarkdown(text) is not { } parsed) return false;
        Working = parsed;
        return true;
    }

    /// <summary>
    /// The description as HTML to save, or null while nothing has changed, so
    /// an untouched description is never saved again.
    /// </summary>
    public string? EditedHtml
    {
        get
        {
            var now = TdxComposerBody.TrimTrailingBlank(Working);
            return _original is { } original && now == TdxComposerBody.TrimTrailingBlank(original) ? null : now.Html;
        }
    }

    /// <summary>The draft string the body is held as; empty when there is nothing to say.</summary>
    public string Draft => TdxComposerBody.DraftFrom(Working);
}
