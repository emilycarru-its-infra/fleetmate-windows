using FleetMate.Core.Knowledge;
using Xunit;

namespace FleetMate.Tests;

/// <summary>
/// Pull request descriptions and shared skills are drawn natively, never in a
/// browser: only web links can be followed.
/// </summary>
public class MarkdownDocumentTests
{
    [Fact]
    public void OnlyWebLinksCanBeFollowed()
    {
        var links = MarkdownText.WebLinks(
            "[web](https://example.com/a) [file](file:///C:/Windows/notepad.exe) [js](javascript:alert(1)) <https://example.com/b>");

        Assert.Equal(new[] { "https://example.com/a", "https://example.com/b" }, links.Select(u => u.AbsoluteUri));
    }
}
