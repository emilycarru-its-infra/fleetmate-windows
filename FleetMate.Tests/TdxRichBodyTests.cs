using System.Diagnostics;
using FleetMate.Core.Models.Tickets;
using Xunit;

namespace FleetMate.Tests;

/// <summary>
/// A comment's HTML as formatted blocks: headings, inline styles, tables,
/// lists, and what happens to hostile or broken input. All samples are invented.
/// </summary>
public class TdxRichBodyTests
{
    private static readonly Uri WebRoot = new("https://tdx.example.edu");

    private static TdxRichBody Parse(string html)
    {
        var body = TdxRichBody.Parse(html, WebRoot);
        Assert.NotNull(body);
        return body;
    }

    private static TdxRun R(string text, TdxStyle style = TdxStyle.None, string? link = null) =>
        new(text, style, link is null ? null : new Uri(link));

    private static string Text(IEnumerable<TdxRun> runs) => string.Concat(runs.Select(r => r.Text));

    private static TdxTable TableAt(TdxRichBody body, int index) => Assert.IsType<TdxTable>(body.Blocks[index]);

    private static TdxParagraph Paragraph(params TdxRun[] runs) => new(runs.ToImmutableArrayOfRuns());

    /// <summary>Invented sample in the shape of a formatted status comment.</summary>
    private const string Sample = """
        <h2>Rollout summary</h2>
        <p><strong>Status:</strong> the <code>sync-agent</code> change is <strong>ready for review</strong>.
        See the <a href="https://docs.example.org/guide">guide</a>.</p>
        <h3>Expected impact</h3>
        <table>
          <thead><tr><th>Area</th><th>Expected impact</th></tr></thead>
          <tbody>
            <tr><td><strong>Sign-in</strong></td><td>About <code>2s</code> faster on the <em>first</em> launch after an update, including machines that were asleep for a long time</td></tr>
            <tr><td><strong>Search</strong></td><td>No change</td></tr>
            <tr><td><strong>Sync</strong></td><td>Runs hourly instead of daily</td></tr>
            <tr><td><strong>Reports</strong></td><td>Adds a <strong>new</strong> column</td></tr>
            <tr><td><strong>Prompts</strong></td><td>Fewer</td></tr>
            <tr><td><strong>Logs</strong></td><td>Kept for 30 days</td></tr>
            <tr><td><strong>Updates</strong></td><td>Staged overnight</td></tr>
          </tbody>
        </table>
        """;

    // Headings, paragraphs, inline styles

    [Fact]
    public void SampleCommentKeepsItsStructure()
    {
        var body = Parse(Sample);
        Assert.Equal(4, body.Blocks.Count);

        var heading = Assert.IsType<TdxHeading>(body.Blocks[0]);
        Assert.Equal(2, heading.Level);
        Assert.Equal("Rollout summary", Text(heading.Runs));

        var paragraph = Assert.IsType<TdxParagraph>(body.Blocks[1]);
        Assert.Equal(
            new[]
            {
                R("Status:", TdxStyle.Bold),
                R(" the "),
                R("sync-agent", TdxStyle.Code),
                R(" change is "),
                R("ready for review", TdxStyle.Bold),
                R(". See the "),
                R("guide", link: "https://docs.example.org/guide"),
                R("."),
            },
            paragraph.Runs);

        Assert.Equal(3, Assert.IsType<TdxHeading>(body.Blocks[2]).Level);
        Assert.IsType<TdxTable>(body.Blocks[3]);
    }

    [Fact]
    public void SampleTableHasHeaderAndSevenRows()
    {
        var table = TableAt(Parse(Sample), 3);
        Assert.Equal(2, table.ColumnCount);
        Assert.Equal(1, table.HeaderRowCount);
        Assert.Equal(8, table.Rows.Count);
        Assert.Equal(new[] { "Area", "Expected impact" }, table.Rows[0].Cells.Select(c => c.Text));
        Assert.All(table.Rows[0].Cells, c => Assert.True(c.IsHeader));
        Assert.False(table.Rows[1].IsHeader);
        Assert.Equal(new[] { R("Sign-in", TdxStyle.Bold) }, table.Rows[1].Cells[0].Runs);
    }

    [Fact]
    public void InlineStylesNestInsideTableCells()
    {
        var table = TableAt(Parse(Sample), 3);
        Assert.Equal(
            new[]
            {
                R("About "),
                R("2s", TdxStyle.Code),
                R(" faster on the "),
                R("first", TdxStyle.Italic),
                R(" launch after an update, including machines that were asleep for a long time"),
            },
            table.Rows[1].Cells[1].Runs);
        Assert.Equal(
            new[] { R("Adds a "), R("new", TdxStyle.Bold), R(" column") },
            table.Rows[4].Cells[1].Runs);
    }

    [Fact]
    public void StylesCombineAndNest()
    {
        var body = Parse("<p><b>bold <i>and italic</i></b> <del><code>gone</code></del></p>");
        var paragraph = Assert.IsType<TdxParagraph>(Assert.Single(body.Blocks));
        Assert.Equal(
            new[]
            {
                R("bold", TdxStyle.Bold),
                R(" "),
                R("and italic", TdxStyle.Bold | TdxStyle.Italic),
                R(" "),
                R("gone", TdxStyle.Strikethrough | TdxStyle.Code),
            },
            paragraph.Runs);
    }

    [Fact]
    public void UnderlineIsAStyle()
    {
        var body = Parse("<p>a <u>under</u> <ins>added</ins></p>");
        var paragraph = Assert.IsType<TdxParagraph>(Assert.Single(body.Blocks));
        Assert.Equal(
            new[] { R("a "), R("under", TdxStyle.Underline), R(" "), R("added", TdxStyle.Underline) },
            paragraph.Runs);
    }

    [Fact]
    public void InlineCssStyleCountsAsFormatting()
    {
        var body = Parse("""<p><span style="font-weight: 700; text-decoration: underline">loud</span> <span style="font-style:italic">slanted</span></p>""");
        var paragraph = Assert.IsType<TdxParagraph>(Assert.Single(body.Blocks));
        Assert.Equal(
            new[] { R("loud", TdxStyle.Bold | TdxStyle.Underline), R(" "), R("slanted", TdxStyle.Italic) },
            paragraph.Runs);
    }

    [Fact]
    public void LineBreaksAndWhitespaceCollapse()
    {
        var body = Parse("<p>One<br>Two\n   spread   out<br/><br/>Three</p>");
        Assert.Equal("One\nTwo spread out\n\nThree", body.PlainText);
    }

    [Fact]
    public void EntitiesAreDecodedOnce()
    {
        var body = Parse("<p>Fish &amp; chips &lt;b&gt; &amp;lt; &#8217; &#x41;</p>");
        Assert.Equal("Fish & chips <b> &lt; \u2019 A", body.PlainText);
    }

    [Fact]
    public void BrokenNumericEntitiesStayAsTyped()
    {
        var body = Parse("<p>&#xD800; &#0; &#99999999999; &#; &bogus; &amp</p>");
        Assert.Equal("&#xD800; &#0; &#99999999999; &#; &bogus; &amp", body.PlainText);
    }

    [Fact]
    public void BareAddressesBecomeLinksButNotInsideCode()
    {
        var body = Parse("<p>Visit https://example.org/help or <code>https://example.org/raw</code></p>");
        var paragraph = Assert.IsType<TdxParagraph>(body.Blocks[0]);
        var linked = paragraph.Runs.Where(r => r.Link is not null).ToList();
        var only = Assert.Single(linked);
        Assert.Equal("https://example.org/help", only.Text);
    }

    [Fact]
    public void BareAddressesIgnoreSurroundingPunctuationAndFindEmailAndWww()
    {
        var body = Parse("<p>(see https://example.org/a.) Mail someone@example.org, or www.example.org/x!</p>");
        var paragraph = Assert.IsType<TdxParagraph>(body.Blocks[0]);
        var links = paragraph.Runs.Where(r => r.Link is not null).Select(r => (r.Text, r.Link!.AbsoluteUri)).ToList();
        Assert.Equal(
            new[]
            {
                ("https://example.org/a", "https://example.org/a"),
                ("someone@example.org", "mailto:someone@example.org"),
                ("www.example.org/x", "http://www.example.org/x"),
            },
            links);
        Assert.Equal("(see https://example.org/a.) Mail someone@example.org, or www.example.org/x!", body.PlainText);
    }

    [Fact]
    public void NotAnAddressStaysText()
    {
        var body = Parse("<p>1.5 and a@b and http:// and x@y@z.org and www. and ftp://example.org/x</p>");
        var paragraph = Assert.IsType<TdxParagraph>(body.Blocks[0]);
        Assert.DoesNotContain(paragraph.Runs, r => r.Link is not null);
    }

    [Fact]
    public void RelativeLinkResolvesAgainstWebRootAndOnlySafeSchemesLink()
    {
        var body = Parse("""<p><a href="/TDNext/Home">home</a> <a href="javascript:alert(1)">bad</a> <a href="file:///etc/hosts">file</a></p>""");
        var paragraph = Assert.IsType<TdxParagraph>(body.Blocks[0]);
        Assert.Equal(new Uri("https://tdx.example.edu/TDNext/Home"), paragraph.Runs[0].Link);
        Assert.Single(paragraph.Runs, r => r.Link is not null);
        Assert.Equal("home bad file", body.PlainText);
    }

    [Fact]
    public void OnlyHttpHttpsAndMailtoLinksSurvive()
    {
        var body = Parse("""
            <p><a href="https://example.org/a">one</a> <a href="HTTP://example.org/b">two</a>
            <a href="mailto:help@example.org">three</a> <a href="data:text/html,x">four</a>
            <a href="vbscript:x">five</a> <a href="#top">six</a> <a href="//cdn.example.org/x">seven</a>
            <a href="C:\temp\x">eight</a></p>
            """);
        var paragraph = Assert.IsType<TdxParagraph>(body.Blocks[0]);
        Assert.Equal(
            new[] { "one", "two", "three", "seven" },
            paragraph.Runs.Where(r => r.Link is not null).Select(r => r.Text));
    }

    [Fact]
    public void RelativeLinksWithoutAWebRootAreNotLinks()
    {
        var body = TdxRichBody.Parse("""<p><a href="/TDNext/Home">home</a></p>""", null);
        var paragraph = Assert.IsType<TdxParagraph>(Assert.Single(body!.Blocks));
        Assert.All(paragraph.Runs, r => Assert.Null(r.Link));
    }

    // Lists, quotes, code, rules

    [Fact]
    public void BulletedAndNumberedLists()
    {
        var body = Parse("<ul><li>one</li><li>two <b>bold</b></li></ul><ol start=\"3\"><li>three</li><li>four</li></ol>");
        Assert.Equal(2, body.Blocks.Count);
        var bullets = Assert.IsType<TdxList>(body.Blocks[0]);
        var numbers = Assert.IsType<TdxList>(body.Blocks[1]);
        Assert.False(bullets.Ordered);
        Assert.Equal(2, bullets.Items.Count);
        Assert.Equal(
            new TdxBlock[] { Paragraph(R("two "), R("bold", TdxStyle.Bold)) },
            bullets.Items[1].Items);
        Assert.True(numbers.Ordered);
        Assert.Equal(3, numbers.Start);
        Assert.Equal("• one\n• two bold\n\n3. three\n4. four", body.PlainText);
    }

    [Fact]
    public void NestedListsAndUnclosedItems()
    {
        var body = Parse("<ul><li>outer<ul><li>inner a<li>inner b</ul><li>next</ul>");
        var outer = Assert.IsType<TdxList>(body.Blocks[0]);
        Assert.Equal(2, outer.Items.Count);
        var inner = Assert.IsType<TdxList>(outer.Items[0][1]);
        Assert.Equal(2, inner.Items.Count);
        Assert.Equal("• outer\n  • inner a\n  • inner b\n• next", body.PlainText);
    }

    [Fact]
    public void BlockQuoteCodeBlockAndRule()
    {
        var body = Parse("<blockquote><p>quoted</p></blockquote><pre><code>line 1\n  line 2 &lt;tag&gt;\n</code></pre><hr>");
        Assert.Equal(
            new TdxBlock[]
            {
                new TdxQuote(new TdxBlock[] { Paragraph(R("quoted")) }.ToEquatable()),
                new TdxCodeBlock("line 1\n  line 2 <tag>"),
                new TdxRule(),
            },
            body.Blocks);
        Assert.Equal("> quoted\n\nline 1\n  line 2 <tag>\n\n---", body.PlainText);
    }

    // Tables

    [Fact]
    public void ColumnAlignmentSpansAndRaggedRows()
    {
        var table = TableAt(Parse("""
            <table>
              <tr><th align="left">Name</th><th style="text-align: right">Count</th></tr>
              <tr><td>alpha</td><td>1</td></tr>
              <tr><td colspan="2">wide</td></tr>
              <tr><td>beta</td></tr>
            </table>
            """), 0);
        Assert.Equal(2, table.ColumnCount);
        Assert.Equal(1, table.HeaderRowCount);
        Assert.Equal(new[] { TdxAlignment.Leading, TdxAlignment.Trailing }, table.Rows[1].Cells.Select(c => c.Alignment));
        Assert.Equal(2, table.Rows[2].Cells[0].ColumnSpan);
        Assert.Single(table.Rows[3].Cells);
    }

    [Fact]
    public void TableWithoutHeaderCellsHasNoHeaderRow()
    {
        var table = TableAt(Parse("<table><tr><td>a</td><td>b</td></tr></table>"), 0);
        Assert.Equal(0, table.HeaderRowCount);
    }

    [Fact]
    public void TableCopiesAsTabSeparatedText()
    {
        var table = TableAt(Parse("<table><tr><th>A</th><th>B</th></tr><tr><td>1</td><td>x<br>y</td></tr></table>"), 0);
        Assert.Equal("A\tB\n1\tx y", table.TabSeparated);
    }

    [Fact]
    public void TableCaptionIsKept()
    {
        var table = TableAt(Parse("<table><caption>Totals <b>so far</b></caption><tr><td>1</td></tr></table>"), 0);
        Assert.Equal(new[] { R("Totals "), R("so far", TdxStyle.Bold) }, table.Caption);
    }

    [Fact]
    public void UnclosedCellsAndRowsStillMakeATable()
    {
        var table = TableAt(Parse("<table><tr><td>a<td>b<tr><td>c<td>d</table>"), 0);
        Assert.Equal(
            new[] { new[] { "a", "b" }, new[] { "c", "d" } },
            table.Rows.Select(r => r.Cells.Select(c => c.Text).ToArray()));
    }

    [Fact]
    public void OversizedTableFallsBackToItsText()
    {
        var cells = string.Concat(Enumerable.Range(0, 60).Select(i => $"<td>c{i}</td>"));
        var body = Parse($"<table><tr>{cells}</tr></table>");
        Assert.DoesNotContain(body.Blocks, b => b is TdxTable);
        Assert.Contains("c0", body.PlainText);
        Assert.Contains("c59", body.PlainText);
    }

    [Fact]
    public void TableWithTooManyRowsFallsBackToItsText()
    {
        var rows = string.Concat(Enumerable.Range(0, 501).Select(i => $"<tr><td>r{i}</td></tr>"));
        var body = Parse($"<table>{rows}</table>");
        Assert.DoesNotContain(body.Blocks, b => b is TdxTable);
        Assert.Contains("r500", body.PlainText);
    }

    [Fact]
    public void FiveHundredRowsAndFiftyColumnsStillMakeATable()
    {
        var tall = string.Concat(Enumerable.Repeat("<tr><td>x</td></tr>", 500));
        Assert.Equal(500, TableAt(Parse("<table>" + tall + "</table>"), 0).Rows.Count);

        var wide = "<tr>" + string.Concat(Enumerable.Repeat("<td>x</td>", 50)) + "</tr>";
        Assert.Equal(50, TableAt(Parse("<table>" + wide + "</table>"), 0).ColumnCount);
    }

    [Fact]
    public void FirstRowOfBoldCellsIsAHeader()
    {
        var table = TableAt(Parse("<table><tr><td><strong>Name</strong></td><td><b>Value</b></td></tr><tr><td>a</td><td>1</td></tr></table>"), 0);
        Assert.Equal(1, table.HeaderRowCount);
        Assert.All(table.Rows[0].Cells, c => Assert.True(c.IsHeader));
        Assert.False(table.Rows[1].IsHeader);
    }

    [Fact]
    public void BoldFirstColumnAloneIsNotAHeader()
    {
        var table = TableAt(Parse("<table><tr><td><b>a</b></td><td>1</td></tr><tr><td><b>b</b></td><td>2</td></tr></table>"), 0);
        Assert.Equal(0, table.HeaderRowCount);
    }

    [Fact]
    public void StrayCloseTagCannotEscapeATableCell()
    {
        var table = TableAt(Parse("<table><tr><td><b>one</div></b></td><td>two</td></tr></table>"), 0);
        Assert.Equal(new[] { "one", "two" }, table.Rows[0].Cells.Select(c => c.Text));
    }

    // Hostile and broken input

    [Fact]
    public void ScriptAndStyleAreDroppedWithTheirContents()
    {
        var body = Parse("""<p>Hello</p><script>document.write("<img src='https://evil.example/x.png'>")</script><style>p{display:none}</style><p>World</p>""");
        Assert.Equal("Hello\n\nWorld", body.PlainText);
        Assert.Empty(body.Images);
    }

    [Fact]
    public void ScriptCloseTagMatchesAnyCase()
    {
        var body = Parse("<p>A</p><SCRIPT type=\"x\">var x = '</p>';</ScRiPt ><p>B</p>");
        Assert.Equal("A\n\nB", body.PlainText);
    }

    [Fact]
    public void UnterminatedScriptDropsTheRest()
    {
        var body = Parse("<p>Before</p><script>alert(1)<p>After</p>");
        Assert.Equal("Before", body.PlainText);
    }

    [Fact]
    public void CommentsAreDropped()
    {
        var body = Parse("<p>A<!-- <b>hidden</b> --> B</p><!DOCTYPE html><?xml version=\"1.0\"?><p>C</p>");
        Assert.Equal("A B\n\nC", body.PlainText);
    }

    [Fact]
    public void EventHandlersAndUnsafeImageSourcesAreIgnored()
    {
        var body = Parse("""<p onclick="alert(1)">Hi <img src="javascript:alert(1)" onerror="alert(2)"><img src="file:///etc/passwd"></p>""");
        Assert.Equal("Hi", body.PlainText);
        Assert.Empty(body.Images);
    }

    [Fact]
    public void ImagesKeepTheirSourceAndSplitTheParagraph()
    {
        var body = Parse("""<p>Before<img src="https://tdx.example.edu/a.png" alt="A chart">After</p>""");
        Assert.Equal(3, body.Blocks.Count);
        var image = Assert.Single(body.Images);
        Assert.Equal("A chart", image.Alt);
        Assert.Equal(new Uri("https://tdx.example.edu/a.png"), image.RemoteUri);
    }

    [Fact]
    public void ImagePrefersTheFullSizeAddressAndKeepsTheThumbnailAsFallback()
    {
        var body = Parse("""<img src="/thumbs/a.png" data-image-url="https://files.example.org/a.png">""");
        var image = Assert.Single(body.Images);
        Assert.Equal(new Uri("https://files.example.org/a.png"), image.RemoteUri);
        Assert.Equal(new Uri("https://tdx.example.edu/thumbs/a.png"), image.Fallback?.RemoteUri);
    }

    [Fact]
    public void InlineImagesMustBeImages()
    {
        var png = Parse("""<img src="data:image/png;base64,iVBORw0KGgo=">""");
        var image = Assert.Single(png.Images);
        Assert.Equal("image/png", image.Source.MimeType);
        Assert.Equal(new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A }, image.Source.InlineData.ToArray());

        Assert.Empty(Parse("""<img src="data:text/html;base64,PGI+eDwvYj4=">""").Images);
        Assert.Empty(Parse("""<img src="data:image/png;base64,@@@">""").Images);
        Assert.Empty(Parse("""<img src="cid:abc123">""").Images);
    }

    [Fact]
    public void ImagesInsideListsAndQuotesAreFound()
    {
        var body = Parse("""<ul><li>a<img src="https://tdx.example.edu/1.png"></li></ul><blockquote><img src="https://tdx.example.edu/2.png"></blockquote>""");
        Assert.Equal(2, body.Images.Count);
    }

    [Fact]
    public void UnknownTagsShowTheirText()
    {
        var body = Parse("<p>Keep <blink>this</blink> and <custom-widget>that</custom-widget> <frobnicate x=1>too</frobnicate></p>");
        Assert.Equal("Keep this and that too", body.PlainText);
    }

    [Fact]
    public void AttributesAreOnlyReadFromRealAttributes()
    {
        var body = Parse("""<p><a title="x href='https://evil.example/'" href="https://good.example/">go</a> <a data-href="https://evil.example/">no</a></p>""");
        var paragraph = Assert.IsType<TdxParagraph>(body.Blocks[0]);
        var link = Assert.Single(paragraph.Runs, r => r.Link is not null);
        Assert.Equal(new Uri("https://good.example/"), link.Link);
    }

    [Fact]
    public void MalformedMarkupNeverLosesTextOrCrashes()
    {
        var inputs = new[]
        {
            "<p>unclosed <b>bold",
            "</div></p></b>stray closers",
            "<b><i>crossed</b></i>",
            "a < b and c > d",
            "<a href=\"https://example.org/x>broken quote</a> tail",
            "<<<>>>",
            "<",
            "<p",
            "<!-- never closed",
            "<table><tr><td>cell",
            "<td>orphan</td><tr>row</tr>",
            "",
        };
        foreach (var html in inputs)
        {
            Assert.True(TdxRichBody.Parse(html, WebRoot) is not null, html);
        }
        Assert.Equal("unclosed bold", Parse("<p>unclosed <b>bold").PlainText);
        Assert.Equal("a < b and c > d", Parse("a < b and c > d").PlainText);
        Assert.Equal("stray closers", Parse("</div></p></b>stray closers").PlainText);
        Assert.True(Parse("").IsEmpty);
        Assert.True(TdxRichBody.Parse(null, WebRoot)!.IsEmpty);
    }

    [Fact]
    public void RunawayNestingAndHugeInputAreRefused()
    {
        var deep = string.Concat(Enumerable.Repeat("<div>", 200)) + "x" + string.Concat(Enumerable.Repeat("</div>", 200));
        Assert.Null(TdxRichBody.Parse(deep, WebRoot));

        var wide = string.Concat(Enumerable.Repeat("<b>x</b>", 12_000));
        Assert.Null(TdxRichBody.Parse(wide, WebRoot));

        var huge = new string('x', TdxRichBody.MaxInputLength + 1);
        Assert.Null(TdxRichBody.Parse(huge, WebRoot));

        Assert.NotNull(TdxRichBody.Parse(new string('x', TdxRichBody.MaxInputLength), WebRoot));
    }

    // Hardening

    [Theory]
    [InlineData("9223372036854775807")]
    [InlineData("-5")]
    [InlineData("99999999999999999999")]
    [InlineData("1000001")]
    [InlineData("abc")]
    public void HugeOrNegativeListStartFallsBackToOne(string start)
    {
        var body = Parse($"<ol start=\"{start}\"><li>a</li><li>b</li></ol>");
        var list = Assert.IsType<TdxList>(body.Blocks[0]);
        Assert.Equal(1, list.Start);
        Assert.Equal("1. a\n2. b", body.PlainText);
    }

    [Fact]
    public void ListStartInRangeIsKept()
    {
        Assert.Equal(0, Assert.IsType<TdxList>(Parse("<ol start=\"0\"><li>a</li></ol>").Blocks[0]).Start);
        Assert.Equal(1_000_000, Assert.IsType<TdxList>(Parse("<ol start=\"1000000\"><li>a</li></ol>").Blocks[0]).Start);
        Assert.Equal(1, Assert.IsType<TdxList>(Parse("<ul start=\"7\"><li>a</li></ul>").Blocks[0]).Start);
    }

    [Fact]
    public void HugeColumnSpanIsClamped()
    {
        var table = TableAt(Parse("<table><tr><td colspan=\"99999999999\">a</td></tr></table>"), 0);
        Assert.Equal(50, table.ColumnCount);
        Assert.Equal(50, table.Rows[0].Cells[0].ColumnSpan);
    }

    public static IEnumerable<object[]> AdversarialInputs()
    {
        var limit = TdxRichBody.MaxInputLength;
        yield return [new string('<', limit)];
        yield return [string.Concat(Enumerable.Repeat("<a", limit / 2))];
        yield return [string.Concat(Enumerable.Repeat("<a ", limit / 3)) + ">"];
        yield return [string.Concat(Enumerable.Repeat("<a '>", limit / 5))];
        yield return [string.Concat(Enumerable.Repeat("</", limit / 2))];
        yield return ["<a " + new string(' ', limit - 10) + ">"];
        yield return [string.Concat(Enumerable.Repeat("<a href=\"", limit / 9))];
        yield return [string.Concat(Enumerable.Repeat("<script>", limit / 8))];
        yield return [string.Concat(Enumerable.Repeat("<!--", limit / 4))];
        yield return [string.Concat(Enumerable.Repeat("<!", limit / 2))];
        yield return [string.Concat(Enumerable.Repeat("<?", limit / 2))];
        yield return [string.Concat(Enumerable.Repeat("&", limit))];
        yield return [string.Concat(Enumerable.Repeat("&#x", limit / 3))];
        yield return [string.Concat(Enumerable.Repeat("http://", limit / 7))];
        yield return [string.Concat(Enumerable.Repeat("a@", limit / 2))];
        yield return [string.Concat(Enumerable.Repeat("<br>", limit / 4))];
        yield return [string.Concat(Enumerable.Repeat("<td>", limit / 4))];
        yield return [string.Concat(Enumerable.Repeat("<li>", limit / 4))];
        yield return [string.Concat(Enumerable.Repeat("<b>", limit / 3))];
        yield return [string.Concat(Enumerable.Repeat("x ", limit / 2))];
    }

    [Theory]
    [MemberData(nameof(AdversarialInputs))]
    public void LongHostileInputsStayFast(string html)
    {
        var started = Stopwatch.StartNew();
        var body = TdxRichBody.Parse(html, WebRoot);
        if (body is not null) _ = body.PlainText;
        _ = TdxRichBody.PlainTextFromHtml(html, WebRoot);
        Assert.True(started.Elapsed < TimeSpan.FromSeconds(2), $"slow input starting {html[..Math.Min(8, html.Length)]}");
    }

    [Fact]
    public void FallbackStaysLinearOnInputBeyondTheCap()
    {
        var started = Stopwatch.StartNew();
        var big = new string('<', 3_000_000);
        _ = TdxRichBody.PlainTextFromHtml(big);
        _ = TdxRichBody.PlainTextFromHtml(string.Concat(Enumerable.Repeat("<p>a &amp; b</p>", 200_000)));
        Assert.True(started.Elapsed < TimeSpan.FromSeconds(5), "fallback was slow");
    }

    // Description shapes

    private const string DescriptionSample = """
        <p>Hello team,</p>
        <p>Thanks for the update. The steps are below.</p>
        <div>https://help.example.org/steps</div>
        <p>Please follow these in order:</p>
        <ol>
          <li><strong>Back up</strong> the laptop before starting.</li>
          <li>Open <strong>Settings</strong>, then choose Updates.</li>
          <li>Install the pending update.</li>
          <li>Restart when asked.</li>
          <li>Confirm that <strong>everything</strong> still opens.</li>
        </ol>
        <p>If anything looks wrong, <strong>stop and reply here</strong>.</p>
        <div>Kind regards,<br>Sample Person<br>Help Desk<br>555-0100</div>
        """;

    [Fact]
    public void DescriptionKeepsParagraphsListUrlAndSignature()
    {
        var body = Parse(DescriptionSample);
        Assert.Equal(7, body.Blocks.Count);
        var list = Assert.IsType<TdxList>(body.Blocks[4]);
        Assert.True(list.Ordered);
        Assert.Equal(5, list.Items.Count);
        Assert.Equal(
            new TdxBlock[] { Paragraph(R("Back up", TdxStyle.Bold), R(" the laptop before starting.")) },
            list.Items[0].Items);
        var url = Assert.IsType<TdxParagraph>(body.Blocks[2]);
        Assert.Equal(new[] { R("https://help.example.org/steps", link: "https://help.example.org/steps") }, url.Runs);
        var signature = Assert.IsType<TdxParagraph>(body.Blocks[6]);
        Assert.Equal("Kind regards,\nSample Person\nHelp Desk\n555-0100", Text(signature.Runs));
    }

    [Fact]
    public void DescriptionPlainTextNumbersItemsAndSeparatesBlocks()
    {
        var plain = Parse(DescriptionSample).PlainText;
        Assert.Contains("Please follow these in order:\n\n1. Back up the laptop before starting.\n2. Open Settings, then choose Updates.\n3. Install", plain);
        Assert.Contains("5. Confirm that everything still opens.\n\nIf anything looks wrong", plain);
        Assert.EndsWith("Kind regards,\nSample Person\nHelp Desk\n555-0100", plain);
        Assert.Contains("Hello team,\n\nThanks for the update.", plain);
        Assert.Equal(plain, TdxRichBody.PlainTextFromHtml(DescriptionSample));
    }

    [Fact]
    public void ParagraphsAsPAndAsDivBothSeparate()
    {
        Assert.Equal(
            new TdxBlock[] { Paragraph(R("One")), Paragraph(R("Two")) },
            Parse("<p>One</p><p>Two</p>").Blocks.Items);
        Assert.Equal(
            new TdxBlock[] { Paragraph(R("One")), Paragraph(R("Two")) },
            Parse("<div>One</div><div>Two</div>").Blocks.Items);
        Assert.Equal(3, Parse("<div>One</div>loose text<div>Two</div>").Blocks.Count);
    }

    [Fact]
    public void BlankParagraphsAreDeliberateBlankLines()
    {
        var body = Parse("<p>A</p><p><br></p><div><br></div><p>&nbsp;</p><p>B</p>");
        Assert.Equal(5, body.Blocks.Count);
        Assert.Equal(new TdxParagraph(default), body.Blocks[1]);
        Assert.Equal("A\n\nB", body.PlainText);
    }

    [Fact]
    public void ListItemsDirectlyAfterTextAreNotGluedTogether()
    {
        Assert.Equal(
            "Intro.\n\n1. Donation.\n2. A device that works.",
            Parse("<p>Intro.</p><ol><li>Donation.</li><li>A device that works.</li></ol>").PlainText);
        Assert.Equal(
            "Intro.\n\n1. One\n2. Two\n\nAfter",
            Parse("Intro.<ol><li>One</li><li>Two</li></ol>After").PlainText);
    }

    [Fact]
    public void FallbackPlainTextNeverGluesBlocksOrItems()
    {
        const string html = "<p>Intro.</p><ol><li>Donation.</li><li>A device.</li></ol><div>After</div>Tail<br>Line &amp; more";
        Assert.Equal("Intro.\n\n• Donation.\n• A device.\n\nAfter\nTail\nLine & more", TdxRichBody.FallbackPlainText(html));
    }

    [Fact]
    public void FallbackPlainTextHandlesTagShapesLikeTheFormattedPath()
    {
        Assert.Equal("a\nb\nc", TdxRichBody.FallbackPlainText("a<BR>b<br />c"));
        Assert.Equal("• one\n• two", TdxRichBody.FallbackPlainText("<ul class=\"x\"><LI class=y>one</li><li>two</LI></ul>"));
        Assert.Equal("a < b", TdxRichBody.FallbackPlainText("a < b"));
        Assert.Equal("link", TdxRichBody.FallbackPlainText("<link>link"));
    }

    [Fact]
    public void OversizedInputFallsBackToPlainText()
    {
        var html = "<p>" + new string('x', TdxRichBody.MaxInputLength) + "</p><p>tail &amp; more</p>";
        Assert.Null(TdxRichBody.Parse(html, WebRoot));
        var plain = TdxRichBody.PlainTextFromHtml(html);
        Assert.EndsWith("\ntail & more", plain);
    }

    [Fact]
    public void PlainTextFromHtmlHandlesEmptyInput()
    {
        Assert.Equal("", TdxRichBody.PlainTextFromHtml(null));
        Assert.Equal("", TdxRichBody.PlainTextFromHtml(""));
    }

    [Fact]
    public void DescriptionSavedAsPlainTextKeepsItsLines()
    {
        var html = TdxRichBody.HtmlForDescription("First line\nSecond & third");
        Assert.Equal("First line<br>Second &amp; third", html);
        Assert.Equal("First line\nSecond & third", Parse(html).PlainText);
        Assert.Equal("First line<br>Second", TdxRichBody.HtmlForDescription("First line\r\nSecond"));
        Assert.Equal("<p>Already html</p>", TdxRichBody.HtmlForDescription("<p>Already html</p>"));
    }

    [Fact]
    public void BodiesCompareByContent()
    {
        Assert.Equal(Parse(Sample), Parse(Sample));
        Assert.NotEqual(Parse("<p>a</p>"), Parse("<p>b</p>"));
    }
}

internal static class TdxRichBodyTestExtensions
{
    public static EquatableArray<TdxRun> ToImmutableArrayOfRuns(this IEnumerable<TdxRun> runs) =>
        EquatableArray<TdxRun>.From(runs);

    public static EquatableArray<TdxBlock> ToEquatable(this IEnumerable<TdxBlock> blocks) =>
        EquatableArray<TdxBlock>.From(blocks);

    public static byte[] ToArray(this EquatableArray<byte> bytes) => [.. bytes.Items];
}
