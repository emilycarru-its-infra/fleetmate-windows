using FleetMate.Core.Models.Tickets;
using Xunit;

namespace FleetMate.Tests;

/// <summary>Nested list levels keep their depth through HTML, Markdown and the editor's paragraphs. Invented content.</summary>
public class TdxNestedListTests
{
    public static TheoryData<string, int[]> Lists => new()
    {
        { "<ul><li>One<ul><li>Two</li></ul></li><li>Back</li></ul>", new[] { 0, 1, 0 } },
        { "<ul><li>One<ul><li>Two<ul><li>Three</li></ul></li></ul></li></ul>", new[] { 0, 1, 2 } },
        { "<ol><li>One<ol><li>Two</li></ol></li><li>Back</li></ol>", new[] { 0, 1, 0 } },
        { "<ol><li>One<ol><li>Two<ol><li>Three</li></ol></li></ol></li></ol>", new[] { 0, 1, 2 } },
    };

    [Theory]
    [MemberData(nameof(Lists))]
    public void HtmlKeepsNestedLevels(string html, int[] levels)
    {
        var body = TdxRichBody.Parse(html)!;
        Assert.Equal(levels, LevelsOf(body));
        Assert.Equal(body, TdxRichBody.Parse(body.Html));
    }

    [Theory]
    [MemberData(nameof(Lists))]
    public void MarkdownKeepsNestedLevels(string html, int[] levels)
    {
        var body = TdxRichBody.Parse(html)!;
        var again = TdxRichBody.ParseMarkdown(body.Markdown)!;
        Assert.Equal(levels, LevelsOf(again));
        Assert.Equal(body.Html, again.Html);
    }

    [Theory]
    [MemberData(nameof(Lists))]
    public void TheEditorsParagraphsKeepNestedLevels(string html, int[] levels)
    {
        var body = TdxRichBody.Parse(html)!;
        var paragraphs = TdxEditorParagraph.From(body.Lines!);
        Assert.Equal(levels, paragraphs.Select(p => p.ListLevel).ToArray());
        var back = TdxRichBody.FromLines(TdxEditorParagraph.ToLines(paragraphs));
        Assert.Equal(body.Html, back.Html);
    }

    [Theory]
    [MemberData(nameof(Lists))]
    public void SwitchingModesKeepsNestedLevels(string html, int[] levels)
    {
        var state = TdxBodyEditorState.ForDescription(html, TdxEditMode.RichText);
        Assert.True(state.TrySwitch(TdxEditMode.Markdown));
        Assert.True(state.TrySwitch(TdxEditMode.RichText));
        Assert.Equal(levels, LevelsOf(TdxRichBody.Parse(state.EditedHtml ?? html)!));
    }

    private static int[] LevelsOf(TdxRichBody body)
    {
        var levels = new List<int>();
        void Walk(TdxList list, int depth)
        {
            foreach (var item in list.Items)
            {
                levels.Add(depth);
                foreach (var nested in item.OfType<TdxList>()) Walk(nested, depth + 1);
            }
        }
        foreach (var list in body.Blocks.OfType<TdxList>()) Walk(list, 0);
        return levels.ToArray();
    }
}
