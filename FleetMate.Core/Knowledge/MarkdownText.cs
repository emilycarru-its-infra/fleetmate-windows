using Markdig;
using Markdig.Syntax;
using Markdig.Syntax.Inlines;

namespace FleetMate.Core.Knowledge;

/// <summary>
/// What the markdown views share, whichever toolkit draws them: the HTML a
/// browser-hosted view loads, the policy that page runs under, and which links
/// in the text a reader may follow. Raw HTML in text other people write is
/// shown as text, nothing loads from the network, and only http(s) links open.
/// </summary>
public static class MarkdownText
{
    private static readonly MarkdownPipeline LinkPipeline = new MarkdownPipelineBuilder()
        .UsePipeTables()
        .UseTaskLists()
        .UseAutoLinks()
        .UseEmphasisExtras()
        .Build();

    /// <summary>The markdown as HTML. With <paramref name="untrusted"/>, raw HTML in it is shown as text: no script, iframe or on* handler can render.</summary>
    public static string ToHtml(string markdown, bool untrusted = false)
    {
        var builder = new MarkdownPipelineBuilder().UseAdvancedExtensions();
        if (untrusted) builder.DisableHtml();
        return Markdown.ToHtml(markdown, builder.Build());
    }

    /// <summary>Nothing loads but inline styles and images from <paramref name="imageOrigin"/> or inline data.</summary>
    public static string ContentSecurityPolicy(string? imageOrigin)
    {
        var images = "data:";
        if (Uri.TryCreate(imageOrigin, UriKind.Absolute, out var origin) && HandbookLinks.IsWeb(origin))
            images += " " + origin.GetLeftPart(UriPartial.Authority);
        return $"default-src 'none'; img-src {images}; style-src 'unsafe-inline'";
    }

    /// <summary>The web addresses a reader can follow in <paramref name="markdown"/>: links and autolinks, never images, files or script.</summary>
    public static List<Uri> WebLinks(string? markdown)
    {
        var found = new List<Uri>();
        if (string.IsNullOrWhiteSpace(markdown)) return found;
        foreach (var node in Markdown.Parse(markdown, LinkPipeline).Descendants())
        {
            var url = node switch
            {
                LinkInline { IsImage: false } link => link.Url,
                AutolinkInline auto => auto.Url,
                _ => null,
            };
            if (Uri.TryCreate(url, UriKind.Absolute, out var uri) && HandbookLinks.IsWeb(uri)) found.Add(uri);
        }
        return found;
    }
}
