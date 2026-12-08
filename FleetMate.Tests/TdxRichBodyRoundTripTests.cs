using System.Diagnostics;
using System.Text.RegularExpressions;
using FleetMate.Core.Models.Tickets;
using Xunit;

namespace FleetMate.Tests;

/// <summary>
/// Every construct survives HTML to model to Markdown (or HTML again) and
/// back, with invented content.
/// </summary>
public class TdxRichBodyRoundTripTests
{
    private const string StatusComment = """
        <h2>Rollout summary</h2>
        <p><strong>Status:</strong> the <code>sync-agent</code> change is <strong>ready for review</strong>.
        See the <a href="https://docs.example.org/guide">guide</a>.</p>
        <h3>Expected impact</h3>
        <table>
          <thead><tr><th>Area</th><th align="right">Expected impact</th></tr></thead>
          <tbody>
            <tr><td><strong>Sign-in</strong></td><td align="right">About <code>2s</code> faster on the <em>first</em> launch</td></tr>
            <tr><td><strong>Sync</strong></td><td align="right">Runs <strong>hourly</strong> instead of daily</td></tr>
          </tbody>
        </table>
        """;

    private const string DescriptionSample = """
        <p>Hello team,</p>
        <p>Thanks for the update. The steps are below.</p>
        <div>https://help.example.org/steps</div>
        <p>Please follow these in order:</p>
        <ol>
          <li><strong>Back up</strong> the laptop before starting.</li>
          <li>Open <strong>Settings</strong>, then choose Updates.</li>
          <li>Install the pending update.</li>
        </ol>
        <p>If anything looks wrong, <strong>stop and reply here</strong>.</p>
        <div>Kind regards,<br>Sample Person<br>Help Desk</div>
        """;

    private static readonly (string Name, string Html)[] CorpusItems =
    [
        ("status comment", StatusComment),
        ("description", DescriptionSample),
        ("styles", "<p><strong>bold</strong> <em>italic</em> <s>gone</s> <code>code</code> <strong><em>both</em></strong> plain</p>"),
        ("adjacent styles", "<p><strong>bold</strong><em>italic</em>tail <em>one</em><strong>two</strong></p>"),
        ("bold across code", "<p><strong>lead <code>code</code> end</strong> after</p>"),
        ("link styles", """<p>a <a href="https://example.org/x"><strong>bold link</strong></a> and <a href="mailto:someone@example.org">mail</a></p>"""),
        ("link with parentheses", """<p><a href="https://example.org/a_(b)">paren</a></p>"""),
        ("bare url", "<p>Visit https://example.org/help or write someone@example.org today</p>"),
        ("headings", "<h1>One</h1><h2>Two</h2><h3>Three</h3><h4>Four</h4><h5>Five</h5><h6>Six</h6>"),
        ("nested lists", "<ul><li>outer<ul><li>inner a</li><li>inner b<ol><li>deep</li></ol></li></ul></li><li>next</li></ul>"),
        ("ordered start", "<ol start=\"4\"><li>four</li><li>five</li></ol>"),
        ("two paragraphs in an item", "<ul><li>first<p>second</p></li></ul>"),
        ("quote", "<blockquote><p>quoted <strong>text</strong></p><p>second</p></blockquote>"),
        ("quote with list", "<blockquote><p>intro</p><ul><li>a</li><li>b</li></ul></blockquote>"),
        ("code block", "<pre><code>line 1\n  indented &lt;tag&gt;\n\nafter blank</code></pre>"),
        ("code with backticks", "<p><code>a`b</code></p><pre><code>```\nfence\n```</code></pre>"),
        ("rule", "<p>above</p><hr><p>below</p>"),
        ("blank lines", "<p>First</p><p><br></p><p>Second</p>"),
        ("line breaks", "<p>one<br>two<br>three</p>"),
        ("special characters", "<p>Use * and _ and # and [x](y) and &lt;b&gt; &amp; 1. not a list \\ back | pipe ~~ tilde `tick`</p>"),
        ("line start characters", "<p># not heading</p><p>- not item</p><p>1. not item</p><p>&gt; not quote</p><p>+ plus</p>"),
        ("table with alignment", "<table><thead><tr><th>Left</th><th align=\"center\">Mid</th><th align=\"right\">Right</th></tr></thead><tbody><tr><td>a | b</td><td><em>c</em></td><td>3</td></tr></tbody></table>"),
        ("plain paragraphs", "<p>One</p><p>Two &amp; three</p>"),
        ("unicode", "<p>Café ☕ — “quoted” 日本語</p>"),
    ];

    public static IEnumerable<object[]> Corpus() => CorpusItems.Select(c => new object[] { c.Name, c.Html });

    private static TdxRichBody Parse(string html)
    {
        var body = TdxRichBody.Parse(html, null);
        Assert.NotNull(body);
        return body!;
    }

    // HTML to model to HTML

    [Theory]
    [MemberData(nameof(Corpus))]
    public void HtmlRoundTripIsStableForEveryConstruct(string name, string html)
    {
        var first = Parse(html);
        var written = first.Html;
        var second = Parse(written);
        Assert.True(first == second, $"model changed through HTML for {name}");
        Assert.Equal(written, second.Html);
    }

    [Theory]
    [MemberData(nameof(Corpus))]
    public void WrittenHtmlUsesOnlySafeTags(string name, string html)
    {
        string[] allowed =
        [
            "p", "br", "strong", "em", "s", "u", "code", "pre", "a", "ul", "ol", "li", "blockquote",
            "h1", "h2", "h3", "h4", "h5", "h6", "hr", "table", "caption", "thead", "tbody", "tr", "th", "td",
        ];
        var written = Parse(html).Html;
        foreach (Match match in Regex.Matches(written, "</?([a-zA-Z0-9]+)", RegexOptions.None, TimeSpan.FromSeconds(2)))
        {
            Assert.Contains(match.Groups[1].Value, allowed);
        }
        Assert.True(true, name);
    }

    [Fact]
    public void HostileTextIsEscapedNotWrittenAsMarkup()
    {
        var body = new TdxRichBody(new TdxBlock[]
        {
            new TdxParagraph(new[] { new TdxRun("<script>alert(1)</script> & \"quotes\" <img src=x onerror=y>") }.ToEquatableRuns()),
            new TdxParagraph(new[] { new TdxRun("click", TdxStyle.None, new Uri("https://example.org/?a=1&b=2")) }.ToEquatableRuns()),
            new TdxCodeBlock("</pre><script>x</script>"),
        }.ToEquatableBlocks());
        var html = body.Html;
        Assert.DoesNotContain("<script", html);
        Assert.DoesNotContain("<img", html);
        Assert.Contains("&lt;script&gt;", html);
        Assert.Equal(body, Parse(html));
    }

    [Fact]
    public void UnsafeLinkSchemesAreNeverWritten()
    {
        var body = new TdxRichBody(new TdxBlock[]
        {
            new TdxParagraph(new[]
            {
                new TdxRun("x", TdxStyle.None, new Uri("javascript:alert(1)")),
                new TdxRun("y", TdxStyle.None, new Uri("ftp://example.org/y")),
            }.ToEquatableRuns()),
        }.ToEquatableBlocks());
        Assert.DoesNotContain("href", body.Html);
        Assert.DoesNotContain("javascript", body.Html);
        Assert.DoesNotContain("](", body.Markdown);
    }

    [Fact]
    public void WriterKeepsEveryTagTheSwiftWriterDoes()
    {
        var html = Parse("<p><s>a</s><u>b</u></p><table><caption>cap</caption><tr><th>h</th></tr><tr><td>c</td></tr></table>").Html;
        Assert.Equal("<p><s>a</s><u>b</u></p><table><caption>cap</caption><thead><tr><th>h</th></tr></thead><tbody><tr><td>c</td></tr></tbody></table>", html);
    }

    [Fact]
    public void ImagesAreNotWritten()
    {
        var body = Parse("""<p>a</p><img src="https://tdx.example.edu/a.png"><p>b</p>""");
        Assert.Equal("<p>a</p><p>b</p>", body.Html);
        Assert.Equal("a\n\nb", body.Markdown);
    }

    // Markdown

    [Theory]
    [MemberData(nameof(Corpus))]
    public void MarkdownRoundTripIsStableForEveryConstruct(string name, string html)
    {
        var first = Parse(html);
        var blockers = first.EditingBlockers(TdxEditMode.Markdown);
        Assert.True(blockers.Count == 0, $"{name} unexpectedly blocked: {string.Join(", ", blockers)}");
        var markdown = first.Markdown;
        var back = TdxRichBody.ParseMarkdown(markdown);
        Assert.NotNull(back);
        Assert.True(back == first, $"model changed through Markdown for {name}:\n{markdown}");
        Assert.Equal(first.Html, back.Html);
        Assert.Equal(markdown, back.Markdown);
    }

    [Fact]
    public void MarkdownWritesPlainAddressesWithoutBrackets()
    {
        var body = Parse("<p>Visit https://example.org/help_page or write someone@example.org today</p><p><a href=\"https://example.org/x\">https://example.org/x</a>.</p>");
        Assert.Equal(
            "Visit https://example.org/help\\_page or write someone@example.org today\n\n[https://example.org/x](https://example.org/x).",
            body.Markdown);
        Assert.Equal(body, TdxRichBody.ParseMarkdown(body.Markdown));
    }

    [Fact]
    public void MarkdownWritesTheDocumentedShapes()
    {
        Assert.Equal("## Title", Parse("<h2>Title</h2>").Markdown);
        Assert.Equal("**b** *i* ~~s~~ `c`", Parse("<p><strong>b</strong> <em>i</em> <s>s</s> <code>c</code></p>").Markdown);
        Assert.Equal("- a\n- b", Parse("<ul><li>a</li><li>b</li></ul>").Markdown);
        Assert.Equal("4. a\n5. b", Parse("<ol start=\"4\"><li>a</li><li>b</li></ol>").Markdown);
        Assert.Equal("- a\n  - b", Parse("<ul><li>a<ul><li>b</li></ul></li></ul>").Markdown);
        Assert.Equal("> q\n>\n> r", Parse("<blockquote><p>q</p><p>r</p></blockquote>").Markdown);
        Assert.Equal("---", Parse("<hr>").Markdown);
        Assert.Equal("```\nx\n```", Parse("<pre>x</pre>").Markdown);
        Assert.Equal("| A | B |\n| --- | ---: |\n| 1 | 2 |",
            Parse("<table><tr><th>A</th><th align=\"right\">B</th></tr><tr><td>1</td><td>2</td></tr></table>").Markdown);
    }

    [Fact]
    public void MarkdownReadsCommonHandWrittenSyntax()
    {
        const string source = """
            # Title

            Some *emphasis*, __strong__ text, `code`, ~~gone~~ and a [link](https://example.org/a "title").
            A second line in the same paragraph.

            * one
            * two
              * nested

            3) three
            4) four

            > quoted
            > still quoted

            ```swift
            let x = 1
            ```

            ***

            | Name | Count |
            |:-----|------:|
            | alpha | 1 |
            | beta | 2 |
            """;
        var body = TdxRichBody.ParseMarkdown(source)!;
        Assert.Equal(8, body.Blocks.Count);
        var title = Assert.IsType<TdxHeading>(body.Blocks[0]);
        Assert.Equal(1, title.Level);
        Assert.Equal(new[] { new TdxRun("Title") }, title.Runs);
        var runs = Assert.IsType<TdxParagraph>(body.Blocks[1]).Runs;
        Assert.Contains(new TdxRun("emphasis", TdxStyle.Italic), runs);
        Assert.Contains(new TdxRun("strong", TdxStyle.Bold), runs);
        Assert.Contains(new TdxRun("code", TdxStyle.Code), runs);
        Assert.Contains(new TdxRun("gone", TdxStyle.Strikethrough), runs);
        Assert.Contains(new TdxRun("link", TdxStyle.None, new Uri("https://example.org/a")), runs);
        Assert.Contains("link. A second line", string.Concat(runs.Select(r => r.Text)));
        var bullets = Assert.IsType<TdxList>(body.Blocks[2]);
        var numbers = Assert.IsType<TdxList>(body.Blocks[3]);
        Assert.Equal(2, bullets.Items.Count);
        Assert.Single(Assert.IsType<TdxList>(bullets.Items[1][1]).Items);
        Assert.True(numbers.Ordered);
        Assert.Equal(3, numbers.Start);
        Assert.IsType<TdxQuote>(body.Blocks[4]);
        Assert.Equal(new TdxCodeBlock("let x = 1"), body.Blocks[5]);
        Assert.Equal(new TdxRule(), body.Blocks[6]);
        var table = Assert.IsType<TdxTable>(body.Blocks[7]);
        Assert.Equal(3, table.Rows.Count);
        Assert.Equal(new[] { TdxAlignment.Leading, TdxAlignment.Trailing }, table.Rows[1].Cells.Select(c => c.Alignment));
    }

    [Fact]
    public void MarkdownNeverTreatsTypedTagsAsHtml()
    {
        var body = TdxRichBody.ParseMarkdown("<script>alert(1)</script> and <img src=x onerror=y> and <b>bold</b>")!;
        Assert.Equal("<script>alert(1)</script> and <img src=x onerror=y> and <b>bold</b>", body.PlainText);
        Assert.DoesNotContain("<script", body.Html);
        Assert.DoesNotContain("<img", body.Html);
    }

    [Fact]
    public void MarkdownLinksKeepOnlySafeSchemes()
    {
        var body = TdxRichBody.ParseMarkdown("[bad](javascript:alert(1)) [ok](https://example.org) [rel](/path)")!;
        var runs = Assert.IsType<TdxParagraph>(body.Blocks[0]).Runs;
        Assert.Equal(new[] { new Uri("https://example.org") }, runs.Where(r => r.Link is not null).Select(r => r.Link!));
        Assert.Equal("bad ok rel", body.PlainText);
    }

    [Fact]
    public void MarkdownAutolinksAreLinks()
    {
        var body = TdxRichBody.ParseMarkdown("<https://example.org/a> <javascript:alert(1)>")!;
        var runs = Assert.IsType<TdxParagraph>(body.Blocks[0]).Runs;
        Assert.Single(runs, r => r.Link is not null);
    }

    public static IEnumerable<object[]> HostileMarkdown()
    {
        string[] small =
        [
            "", "**", "***a", "[", "[a](", "[a](b", "```", "> > > > >", "|", "| a |\n|---|", "- \n- \n-",
        ];
        foreach (var s in small) yield return [s];
        yield return [string.Concat(Enumerable.Repeat("> ", 200)) + "deep"];
        yield return [string.Concat(Enumerable.Repeat("- ", 200)) + "deep"];
        yield return [string.Concat(Enumerable.Repeat("*a ", 5_000))];
        yield return [new string('[', 5_000)];
        yield return [new string('`', 5_000)];
        yield return [string.Concat(Enumerable.Repeat("_a", 5_000))];
        var limit = TdxRichBody.MaxMarkdownLength;
        yield return [new string('[', limit)];
        yield return [string.Concat(Enumerable.Repeat("[a](", limit / 4))];
        yield return [new string('`', limit)];
        yield return [string.Concat(Enumerable.Repeat("`a ``", limit / 5))];
        yield return [string.Concat(Enumerable.Repeat("*a ", limit / 3))];
        yield return [string.Concat(Enumerable.Repeat("~~a ", limit / 4))];
        yield return [string.Concat(Enumerable.Repeat("> ", limit / 2))];
        yield return [string.Concat(Enumerable.Repeat("- ", limit / 2))];
        yield return [string.Concat(Enumerable.Repeat("| a ", limit / 4))];
        yield return [string.Concat(Enumerable.Repeat("| a |\n|---|\n", limit / 12))];
        yield return [string.Concat(Enumerable.Repeat("1. a\n   ", limit / 8))];
        yield return [string.Concat(Enumerable.Repeat("<", limit))];
        yield return [string.Concat(Enumerable.Repeat("\\", limit))];
    }

    [Theory]
    [MemberData(nameof(HostileMarkdown))]
    public void MarkdownHandlesBrokenAndHostileInput(string input)
    {
        var started = Stopwatch.StartNew();
        var body = TdxRichBody.ParseMarkdown(input);
        Assert.NotNull(body);
        _ = body.Html;
        _ = body.Markdown;
        Assert.True(started.Elapsed < TimeSpan.FromSeconds(2), $"slow: {input[..Math.Min(12, input.Length)]}");
    }

    [Fact]
    public void MarkdownOverTheLimitIsRefused()
    {
        Assert.Null(TdxRichBody.ParseMarkdown(new string('x', TdxRichBody.MaxMarkdownLength + 1)));
        Assert.NotNull(TdxRichBody.ParseMarkdown(new string('x', TdxRichBody.MaxMarkdownLength)));
    }

    // Blockers

    private static IReadOnlyList<string> Blockers(string html, TdxEditMode mode) => Parse(html).EditingBlockers(mode);

    [Fact]
    public void BodiesThatEitherModeCannotHoldSayWhy()
    {
        const string image = """<p><img src="https://tdx.example.edu/a.png"></p>""";
        Assert.Equal(new[] { "an image" }, Blockers(image, TdxEditMode.Markdown));
        Assert.Equal(new[] { "an image" }, Blockers(image, TdxEditMode.RichText));
        Assert.Equal(new[] { "underlined text" }, Blockers("<p><u>under</u></p>", TdxEditMode.Markdown));
        Assert.Empty(Blockers("<p><u>under</u></p>", TdxEditMode.RichText));
        Assert.Empty(Blockers("<table><tr><td>a</td></tr></table>", TdxEditMode.RichText));
        Assert.Contains("a table inside a list item",
            Blockers("<ul><li>a<table><tr><td>b</td></tr></table></li></ul>", TdxEditMode.RichText));
        Assert.Contains("a table without exactly one header row",
            Blockers("<table><tr><td>a</td></tr><tr><td>b</td></tr></table>", TdxEditMode.Markdown));
        Assert.Contains("a table cell that spans columns",
            Blockers("<table><tr><th>a</th><td colspan=\"2\">b</td></tr></table>", TdxEditMode.Markdown));
        Assert.Contains("two lists in a row", Blockers("<ul><li>a</li></ul><ul><li>b</li></ul>", TdxEditMode.Markdown));
        Assert.Contains("a list item with more than one paragraph",
            Blockers("<ul><li><p>a</p><p>b</p></li></ul>", TdxEditMode.RichText));
        Assert.Contains("two code blocks in a row", Blockers("<pre>a</pre><pre>b</pre>", TdxEditMode.RichText));
        Assert.Contains("bold text inside a heading", Blockers("<h2><strong>x</strong></h2>", TdxEditMode.RichText));
        Assert.Empty(Blockers(DescriptionSample, TdxEditMode.RichText));
        Assert.Empty(Blockers(DescriptionSample, TdxEditMode.Markdown));
    }

    [Fact]
    public void MoreBlockersAreReported()
    {
        Assert.Contains("a table caption", Blockers("<table><caption>c</caption><tr><th>a</th></tr></table>", TdxEditMode.Markdown));
        Assert.Contains("a code block inside a quote", Blockers("<blockquote><pre>x</pre></blockquote>", TdxEditMode.RichText));
        Assert.Contains("a code block inside a list item", Blockers("<ul><li>a<pre>x</pre></li></ul>", TdxEditMode.RichText));
        Assert.Contains("a quote inside a list item", Blockers("<ul><li>a<blockquote>q</blockquote></li></ul>", TdxEditMode.RichText));
        Assert.Contains("two quotes in a row", Blockers("<blockquote>a</blockquote><blockquote>b</blockquote>", TdxEditMode.RichText));
        Assert.Contains("a table cell with a line break", Blockers("<table><tr><th>a<br>b</th></tr></table>", TdxEditMode.Markdown));
        Assert.Equal("Rich Text", TdxEditMode.RichText.Title());
        Assert.Equal("Markdown", TdxEditMode.Markdown.Title());
    }

    [Fact]
    public void WhatMarkdownCannotHoldIsNotLostSilentlyBecauseItIsReported()
    {
        var body = Parse("<p><u>under</u> text</p>");
        Assert.NotEmpty(body.EditingBlockers(TdxEditMode.Markdown));
        var back = TdxRichBody.ParseMarkdown(body.Markdown)!;
        Assert.NotEqual(body, back);
    }

    // Plain-text editing

    [Fact]
    public void PlainParagraphsAndLineBreaksAreEditable()
    {
        Assert.Equal("One\nTwo & three", TdxRichBody.PlainEditText("<p>One</p><p>Two &amp; three</p>"));
        Assert.Equal("Kind regards,\nSample Person", TdxRichBody.PlainEditText("<div>Kind regards,<br>Sample Person</div>"));
        Assert.Equal("", TdxRichBody.PlainEditText(""));
        Assert.Equal(
            "See https://help.example.org/x and mail someone@example.org",
            TdxRichBody.PlainEditText("<p>See https://help.example.org/x and mail someone@example.org</p>"));
    }

    [Fact]
    public void AnyFormattingBlocksPlainEditing()
    {
        string[] formatted =
        [
            "<p>a <strong>b</strong></p>", "<p><em>a</em></p>", "<p><code>a</code></p>", "<p><s>a</s></p>",
            "<h2>Title</h2>", "<ul><li>a</li></ul>", "<ol><li>a</li></ol>", "<blockquote>a</blockquote>",
            "<pre>a</pre>", "<hr>", "<table><tr><td>a</td></tr></table>",
            """<p><img src="https://tdx.example.edu/a.png"></p>""",
            """<p><a href="https://docs.example.org/guide">the guide</a></p>""",
            "<p>a</p><ul><li>b</li></ul>",
        ];
        foreach (var html in formatted) Assert.Null(TdxRichBody.PlainEditText(html));
        Assert.Null(TdxRichBody.PlainEditText(string.Concat(Enumerable.Repeat("<div>", 200))));
    }

    [Fact]
    public void PlainEditingRoundTripsWithoutDroppingBlankLines()
    {
        const string html = "<p>First</p><p><br></p><p><br></p><p>Second &lt;b&gt; &amp; more</p><p>Third</p>";
        var text = TdxRichBody.PlainEditText(html);
        Assert.Equal("First\n\n\nSecond <b> & more\nThird", text);
        Assert.Equal(html, TdxRichBody.HtmlFromPlainEdit(text));
        Assert.Equal("A\n\n\n\nB", TdxRichBody.PlainEditText("<p>A</p><p></p><p>&nbsp;</p><div><br></div><p>B</p>"));
    }

    [Fact]
    public void PlainEditingEscapesWhatWasTyped()
    {
        Assert.Equal("<p>a &lt; b &amp;&amp; c &gt; d</p>", TdxRichBody.HtmlFromPlainEdit("a < b && c > d"));
        Assert.Equal("", TdxRichBody.HtmlFromPlainEdit("  \n "));
        Assert.Equal("<p>&lt;script&gt;alert(1)&lt;/script&gt;</p>", TdxRichBody.HtmlFromPlainEdit("<script>alert(1)</script>"));
        Assert.Equal("<p>a</p><p><br></p><p>b</p>", TdxRichBody.HtmlFromPlainEdit("a\r\n\r\nb"));
    }
}

internal static class TdxRoundTripTestExtensions
{
    public static EquatableArray<TdxRun> ToEquatableRuns(this IEnumerable<TdxRun> runs) => EquatableArray<TdxRun>.From(runs);

    public static EquatableArray<TdxBlock> ToEquatableBlocks(this IEnumerable<TdxBlock> blocks) => EquatableArray<TdxBlock>.From(blocks);
}
