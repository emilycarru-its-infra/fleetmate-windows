using FleetMate.Core.Models.Tickets;
using Xunit;

namespace FleetMate.Tests;

/// <summary>
/// What the WinUI ticket body editor relies on: a body to lines and back, the
/// editor's paragraphs to lines, the composer's draft string, and the state
/// that chooses and switches modes. Invented content throughout.
/// </summary>
public class TdxBodyEditingTests
{
    private static TdxRichBody Parse(string html) => TdxRichBody.Parse(html)!;

    private const string Mixed = """
        <h2>Plan</h2>
        <p>Start with <strong>one</strong> step, then <em>two</em>, then <a href="https://docs.example.org/steps">the steps</a>.</p>
        <ul><li>First<ul><li>Nested</li></ul></li><li>Second</li></ul>
        <ol start="3"><li>Third</li><li>Fourth</li></ol>
        <blockquote><p>Quoted line</p><p>Another quoted line</p></blockquote>
        <pre>line one
        line two</pre>
        <hr>
        <p>Done.</p>
        """;

    // Lines

    [Theory]
    [InlineData(Mixed)]
    [InlineData("<p>a</p><p><br></p><p>b</p>")]
    [InlineData("<blockquote><blockquote><p>deep</p></blockquote><p>shallow</p></blockquote>")]
    [InlineData("<blockquote><ul><li>in a quote</li></ul></blockquote>")]
    [InlineData("<ul><li>a</li></ul><p>between</p><ul><li>b</li></ul>")]
    [InlineData("<p>line<br>break and <u>under</u> and <s>gone</s> and <code>x</code></p>")]
    [InlineData("<table><thead><tr><th>A</th><th align=\"right\">B</th></tr></thead><tbody><tr><td>1</td><td>2</td></tr></tbody></table>")]
    public void LinesReadBackAsTheSameBody(string html)
    {
        var body = Parse(html);
        var lines = body.Lines;
        Assert.NotNull(lines);
        var back = TdxRichBody.FromLines(lines!);
        Assert.Equal(body, back);
        Assert.Equal(body.Html, back.Html);
    }

    [Fact]
    public void ATableIsOneOpaqueLineThatCarriesIt()
    {
        var body = Parse("<p>Before</p><table><tr><th>A</th></tr><tr><td>1</td></tr></table><p>After</p>");
        var lines = body.Lines!;
        Assert.Equal(3, lines.Count);
        Assert.Equal(TdxLineKind.Opaque, lines[1].Kind);
        Assert.IsType<TdxTable>(lines[1].Payload);
        Assert.Contains("Table, 2 rows by 1 column", lines[1].Summary);
        Assert.Empty(body.EditingBlockers(TdxEditMode.RichText));
    }

    [Fact]
    public void ATableInsideAListItemBlocksRichText()
    {
        var body = Parse("<ul><li>a<table><tr><td>b</td></tr></table></li></ul>");
        Assert.Contains("a table inside a list item", body.EditingBlockers(TdxEditMode.RichText));
        Assert.Null(body.Lines);
    }

    [Fact]
    public void ImagesAreDroppedFromLinesAndBlockEditing()
    {
        var body = Parse("""<p>Text</p><p><img src="https://img.example.org/a.png"></p>""");
        Assert.Contains("an image", body.EditingBlockers(TdxEditMode.RichText));
        Assert.Null(body.Lines);
    }

    [Fact]
    public void FlatteningTurnsTablesIntoParagraphsAndDropsImages()
    {
        var body = Parse("""<table><tr><th>A</th><th>B</th></tr><tr><td>1</td><td>2</td></tr></table><img src="https://img.example.org/a.png">""");
        var flat = body.FlattenedForRichText();
        Assert.Equal(2, flat.Blocks.Count);
        Assert.All(flat.Blocks, b => Assert.IsType<TdxParagraph>(b));
        Assert.Equal("A B", string.Concat(((TdxParagraph)flat.Blocks[0]).Runs.Select(r => r.Text)));
        Assert.Equal("1 2", string.Concat(((TdxParagraph)flat.Blocks[1]).Runs.Select(r => r.Text)));
        Assert.Empty(flat.EditingBlockers(TdxEditMode.RichText));
    }

    [Fact]
    public void TypedTextIsTidiedAndAddressesAreLinked()
    {
        var line = new TdxBodyLine(Runs: EquatableArray<TdxRun>.From([new TdxRun("see   https://example.org/a  now")]));
        var body = TdxRichBody.FromLines([line]);
        var runs = ((TdxParagraph)body.Blocks[0]).Runs;
        Assert.Equal("see https://example.org/a now", string.Concat(runs.Select(r => r.Text)));
        Assert.Contains(runs, r => r.Link?.Host == "example.org");
    }

    // Editor paragraphs

    [Fact]
    public void ParagraphsReadBackAsTheSameBody()
    {
        var body = Parse(Mixed);
        var paragraphs = TdxEditorParagraph.From(body.Lines!);
        var back = TdxRichBody.FromLines(TdxEditorParagraph.ToLines(paragraphs));
        Assert.Equal(body, back);
    }

    [Fact]
    public void AListItemAddedInTheEditorJoinsItsList()
    {
        // A numbered list started at 3, with an item added later whose own start reads as 1.
        var paragraphs = new[]
        {
            Para("Third", TdxListMarker.Numbered, 0, 3),
            Para("Fourth", TdxListMarker.Numbered, 0, 1),
        };
        var html = TdxRichBody.FromLines(TdxEditorParagraph.ToLines(paragraphs)).Html;
        Assert.Equal("<ol start=\"3\"><li>Third</li><li>Fourth</li></ol>", html);
    }

    [Fact]
    public void NestedListsTakeTheirAncestorsFromThePreviousParagraph()
    {
        var paragraphs = new[]
        {
            Para("a", TdxListMarker.Bullet, 0, 1),
            Para("b", TdxListMarker.Numbered, 1, 1),
            Para("c", TdxListMarker.Bullet, 0, 1),
        };
        var html = TdxRichBody.FromLines(TdxEditorParagraph.ToLines(paragraphs)).Html;
        Assert.Equal("<ul><li>a<ol><li>b</li></ol></li><li>c</li></ul>", html);
    }

    [Fact]
    public void ADeepItemWithNoParentGetsBulletedAncestors()
    {
        var line = Assert.Single(TdxEditorParagraph.ToLines([Para("x", TdxListMarker.Bullet, 2, 1)]));
        Assert.Equal(3, line.List.Count);
        Assert.All(line.List, level => Assert.False(level.Ordered));
    }

    [Fact]
    public void ListsEndAtAPlainParagraph()
    {
        var paragraphs = new[]
        {
            Para("a", TdxListMarker.Bullet, 0, 1),
            Para("plain", TdxListMarker.None, 0, 1),
            Para("b", TdxListMarker.Bullet, 0, 1),
        };
        Assert.Equal("<ul><li>a</li></ul><p>plain</p><ul><li>b</li></ul>", TdxRichBody.FromLines(TdxEditorParagraph.ToLines(paragraphs)).Html);
    }

    [Fact]
    public void CodeLinesJoinIntoOneBlockAndQuotesIntoOne()
    {
        var paragraphs = new[]
        {
            new TdxEditorParagraph(TdxLineKind.Code, 0, 0, TdxListMarker.None, 0, 1, [new TdxRun("a", TdxStyle.Code)]),
            new TdxEditorParagraph(TdxLineKind.Code, 0, 0, TdxListMarker.None, 0, 1, [new TdxRun("b", TdxStyle.Code)]),
            new TdxEditorParagraph(TdxLineKind.Paragraph, 0, 1, TdxListMarker.None, 0, 1, [new TdxRun("q1")]),
            new TdxEditorParagraph(TdxLineKind.Paragraph, 0, 1, TdxListMarker.None, 0, 1, [new TdxRun("q2")]),
        };
        Assert.Equal("<pre><code>a\nb</code></pre><blockquote><p>q1</p><p>q2</p></blockquote>",
            TdxRichBody.FromLines(TdxEditorParagraph.ToLines(paragraphs)).Html);
    }

    [Fact]
    public void ABoxHoldsAtMostTheDepthsItCanKeep()
    {
        var deep = Parse("<blockquote><blockquote><blockquote><blockquote><p>x</p></blockquote></blockquote></blockquote></blockquote>");
        var paragraph = Assert.Single(TdxEditorParagraph.From(deep.Lines!));
        Assert.Equal(TdxEditorParagraph.MaxQuoteDepth, paragraph.QuoteDepth);
    }

    [Fact]
    public void StructureIsKeptInFlagsAndSizesAndReadBackTolerantly()
    {
        for (var depth = 0; depth <= 3; depth++)
        {
            var (a, b) = TdxEditorCodes.QuoteFlags(depth);
            Assert.Equal(depth, TdxEditorCodes.QuoteDepth(a, b));
        }
        foreach (var kind in new[] { TdxLineKind.Paragraph, TdxLineKind.Code, TdxLineKind.Rule, TdxLineKind.Opaque })
        {
            var (a, b) = TdxEditorCodes.KindFlags(kind);
            Assert.Equal(kind, TdxEditorCodes.Kind(a, b));
        }
        for (var level = 1; level <= 6; level++)
        {
            Assert.Equal((TdxLineKind.Heading, level), TdxEditorCodes.Structure(false, false, TdxEditorCodes.HeadingSize(level)));
        }
        Assert.Equal((TdxLineKind.Paragraph, 0), TdxEditorCodes.Structure(false, false, TdxEditorCodes.BodySize));
        Assert.Equal((TdxLineKind.Paragraph, 0), TdxEditorCodes.Structure(false, false, 11));
        Assert.Equal((TdxLineKind.Paragraph, 0), TdxEditorCodes.Structure(false, false, 72));
        Assert.Equal((TdxLineKind.Code, 0), TdxEditorCodes.Structure(true, false, TdxEditorCodes.HeadingSize(1)));
    }

    private static TdxEditorParagraph Para(string text, TdxListMarker marker, int level, int start) =>
        new(TdxLineKind.Paragraph, 0, 0, marker, level, start, [new TdxRun(text)]);

    // Composer drafts

    [Fact]
    public void ADraftIsItsHtmlBehindAMarkerAndBlankIsEmpty()
    {
        var body = Parse("<p>Hello <strong>there</strong></p>");
        var draft = TdxComposerBody.DraftFrom(body);
        Assert.Equal("<!--tdx-rich--><p>Hello <strong>there</strong></p>", draft);
        Assert.Equal(body, TdxComposerBody.BodyFromDraft(draft));
        Assert.Equal("", TdxComposerBody.DraftFrom(Parse("<p><br></p><p> </p>")));
        Assert.True(TdxComposerBody.IsBlank(""));
        Assert.True(TdxComposerBody.IsBlank("  \n "));
        Assert.True(TdxComposerBody.IsBlank("<!--tdx-rich--><p><br></p>"));
        Assert.False(TdxComposerBody.IsBlank("hi"));
    }

    [Fact]
    public void ADraftWithoutAMarkerIsPlainTextOneParagraphPerLine()
    {
        var body = TdxComposerBody.BodyFromDraft("one\n\ntwo <b>not markup</b> & more");
        Assert.Equal("<p>one</p><p><br></p><p>two &lt;b&gt;not markup&lt;/b&gt; &amp; more</p>", body.Html);
    }

    [Fact]
    public void WhatIsPostedIsTheModelsHtmlWithoutTrailingBlankParagraphs()
    {
        Assert.Equal("<p>Hi</p>", TdxComposerBody.HtmlFromDraft("<!--tdx-rich--><p>Hi</p><p><br></p><p><br></p>"));
        Assert.Equal("", TdxComposerBody.HtmlFromDraft("<!--tdx-rich--><p><br></p>"));
        Assert.Equal("", TdxComposerBody.HtmlFromDraft(null));
    }

    [Fact]
    public void ADraftNeverCarriesMarkupItWasNotGiven()
    {
        var hostile = "<!--tdx-rich--><p onclick=\"x()\">hi<script>alert(1)</script></p><img src=x onerror=y>";
        var html = TdxComposerBody.HtmlFromDraft(hostile);
        Assert.DoesNotContain("script", html);
        Assert.DoesNotContain("onclick", html);
        Assert.DoesNotContain("<img", html);
    }

    [Fact]
    public void QuotingPutsTheEntryAfterWhoWroteItAndAnEmptyParagraphToTypeIn()
    {
        var draft = TdxComposerBody.DraftQuoting("<p>Line one</p><table><tr><th>A</th></tr></table>", "Ada Sample", "<!--tdx-rich--><p>My reply</p>");
        var body = TdxComposerBody.BodyFromDraft(draft);
        Assert.Empty(body.EditingBlockers(TdxEditMode.RichText));
        var quote = Assert.IsType<TdxQuote>(body.Blocks[0]);
        Assert.Equal("Ada Sample wrote:", string.Concat(((TdxParagraph)quote.Blocks[0]).Runs.Select(r => r.Text)));
        Assert.Equal(3, body.Blocks.Count);
        Assert.Empty(((TdxParagraph)body.Blocks[1]).Runs);
        Assert.Equal("My reply", string.Concat(((TdxParagraph)body.Blocks[2]).Runs.Select(r => r.Text)));
    }

    [Fact]
    public void QuotingNamesSomeoneWhenThereIsNoAuthor()
    {
        var draft = TdxComposerBody.DraftQuoting("<p>x</p>", " ", "");
        Assert.Contains("Someone wrote:", TdxComposerBody.BodyFromDraft(draft).Markdown);
    }

    // Editor state

    [Fact]
    public void ADescriptionOpensInThePreferredModeWhenItCanHoldIt()
    {
        var state = TdxBodyEditorState.ForDescription("<p>Hi <u>there</u></p>", TdxEditMode.RichText);
        Assert.Equal(TdxEditMode.RichText, state.Mode);
        Assert.Null(state.Notice);
        Assert.Single(state.Paragraphs);
    }

    [Fact]
    public void ADescriptionOpensInTheOtherModeWithTheReasonWhenThePreferredCannotHoldIt()
    {
        var state = TdxBodyEditorState.ForDescription("<p>Some <u>underlined</u> text</p>", TdxEditMode.Markdown);
        Assert.Equal(TdxEditMode.RichText, state.Mode);
        Assert.Equal("Markdown isn’t available for this body: underlined text.", state.Notice);
    }

    [Fact]
    public void ADescriptionNeitherModeCanHoldIsKeptAsItIs()
    {
        const string html = """<ul><li>a<table><tr><td>b</td></tr></table></li></ul><p><img src="https://img.example.org/a.png"></p>""";
        var state = TdxBodyEditorState.ForDescription(html, TdxEditMode.RichText);
        Assert.Null(state.Mode);
        Assert.StartsWith("This body has formatting that can’t be edited here without losing it:", state.Notice);
        Assert.Contains("an image", state.Notice);
        Assert.Equal(state.Notice, TdxBodyEditorState.UnavailableNotice(html));
        Assert.Null(TdxBodyEditorState.UnavailableNotice("<p>fine</p>"));
    }

    [Fact]
    public void ADescriptionTooLargeToReadIsNotEditable()
    {
        var html = "<p>" + new string('x', TdxRichBody.MaxInputLength) + "</p>";
        var state = TdxBodyEditorState.ForDescription(html, TdxEditMode.RichText);
        Assert.Null(state.Mode);
        Assert.Contains("the body is too large", state.Notice);
    }

    [Fact]
    public void ADescriptionSavedAsPlainTextKeepsItsLines()
    {
        var state = TdxBodyEditorState.ForDescription("one & two\nthree", TdxEditMode.RichText);
        var paragraph = Assert.Single(state.Paragraphs);
        Assert.Equal("one & two\nthree", paragraph.Text);
    }

    [Fact]
    public void AnUntouchedDescriptionIsNotSavedAgain()
    {
        var state = TdxBodyEditorState.ForDescription(Mixed, TdxEditMode.RichText);
        Assert.True(state.SetParagraphs(state.Paragraphs));
        Assert.Null(state.EditedHtml);
        Assert.True(state.SetParagraphs([.. state.Paragraphs, TdxEditorParagraph.Blank]));
        Assert.Null(state.EditedHtml);
    }

    [Fact]
    public void AnEditedDescriptionIsTheModelsHtml()
    {
        var state = TdxBodyEditorState.ForDescription("<p>Hello</p>", TdxEditMode.RichText);
        var edited = new TdxEditorParagraph(TdxLineKind.Paragraph, 0, 0, TdxListMarker.None, 0, 1,
            [new TdxRun("Hello "), new TdxRun("<b>world</b>", TdxStyle.Bold)]);
        Assert.True(state.SetParagraphs([edited]));
        Assert.Equal("<p>Hello <strong>&lt;b&gt;world&lt;/b&gt;</strong></p>", state.EditedHtml);
    }

    [Fact]
    public void SwitchingModesKeepsTheBodyAndRefusesWhenTheOtherWouldLoseSomething()
    {
        var state = TdxBodyEditorState.ForDescription("<h2>Title</h2><p>Some <strong>bold</strong></p>", TdxEditMode.RichText);
        var generation = state.Generation;
        Assert.True(state.TrySwitch(TdxEditMode.Markdown));
        Assert.Equal(TdxEditMode.Markdown, state.Mode);
        Assert.Equal("## Title\n\nSome **bold**", state.MarkdownText);
        Assert.True(state.Generation > generation);
        Assert.True(state.SetMarkdown("## Title\n\nSome *italic*"));
        Assert.True(state.TrySwitch(TdxEditMode.RichText));
        Assert.Contains(state.Paragraphs[1].Runs, r => r.Style == TdxStyle.Italic);

        var underlined = TdxBodyEditorState.ForDescription("<p><u>under</u></p>", TdxEditMode.RichText);
        Assert.False(underlined.TrySwitch(TdxEditMode.Markdown));
        Assert.Equal(TdxEditMode.RichText, underlined.Mode);
        Assert.Equal("Markdown isn’t available for this body: underlined text.", underlined.Notice);
    }

    [Fact]
    public void ATableIsCarriedThroughRichTextUntouchedAndMissingOnesAreRefused()
    {
        var state = TdxBodyEditorState.ForDescription("<p>Intro</p><table><tr><th>A</th></tr><tr><td>1</td></tr></table>", TdxEditMode.RichText);
        Assert.Equal(TdxLineKind.Opaque, state.Paragraphs[1].Kind);
        var typed = new[] { state.Paragraphs[0] with { Runs = [new TdxRun("Intro, extended")] }, state.Paragraphs[1] with { Payload = null } };
        Assert.True(state.SetParagraphs(typed));
        Assert.Contains("<table>", state.EditedHtml);
        Assert.Contains("Intro, extended", state.EditedHtml);

        var before = state.Working;
        Assert.False(state.SetParagraphs([typed[0]]));
        Assert.Equal(before, state.Working);
        Assert.Contains("went missing", state.Notice);
    }

    [Fact]
    public void ADraftStateSendsNothingUntilThereIsSomethingToSay()
    {
        var state = TdxBodyEditorState.ForDraft("", TdxEditMode.RichText);
        Assert.Equal(TdxEditMode.RichText, state.Mode);
        Assert.Equal("", state.Draft);
        Assert.True(state.SetParagraphs([TdxEditorParagraph.Blank, TdxEditorParagraph.Blank]));
        Assert.Equal("", state.Draft);
        Assert.True(state.SetParagraphs([Para("Typed", TdxListMarker.None, 0, 1)]));
        Assert.Equal("<!--tdx-rich--><p>Typed</p>", state.Draft);
    }

    [Fact]
    public void ADraftWithAnImageOrALoneTableInAListCannotBeEdited()
    {
        var draft = "<!--tdx-rich--><ul><li>a<table><tr><td>b</td></tr></table></li></ul>";
        var state = TdxBodyEditorState.ForDraft(draft, TdxEditMode.Markdown);
        Assert.Null(state.Mode);
        Assert.NotNull(state.Notice);
    }

    [Fact]
    public void TheModeIsStoredAsTheWordsTheMacKeeps()
    {
        Assert.Equal("richText", TdxEditMode.RichText.Key());
        Assert.Equal("markdown", TdxEditMode.Markdown.Key());
        Assert.Equal(TdxEditMode.Markdown, TdxEditModePreference.FromKey("markdown"));
        Assert.Equal(TdxEditMode.RichText, TdxEditModePreference.FromKey("richText"));
        Assert.Equal(TdxEditMode.RichText, TdxEditModePreference.FromKey(null));
        Assert.Equal(TdxEditMode.RichText, TdxEditModePreference.FromKey("nonsense"));
    }
}
