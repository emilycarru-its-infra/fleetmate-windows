using FleetMate.Core.Links;
using Xunit;

namespace FleetMate.Tests;

public class ExternalBrowserTests
{
    [Theory]
    [InlineData("https://example.com/page?x=1#top")]
    [InlineData("http://example.com")]
    [InlineData("  https://example.com/a  ")]
    [InlineData("HTTPS://EXAMPLE.COM/A")]
    public void WebAddressesAreOpened(string url) => Assert.True(ExternalBrowser.IsWeb(url));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("example.com/page")]
    [InlineData("/relative/page")]
    [InlineData(@"C:\Windows\System32\calc.exe")]
    [InlineData("calc.exe")]
    [InlineData("file:///C:/Windows/System32/calc.exe")]
    [InlineData(@"\\server\share\run.cmd")]
    [InlineData("file://server/share/run.cmd")]
    [InlineData("ms-settings:privacy")]
    [InlineData("search-ms:query=x")]
    [InlineData("mailto:someone@example.com")]
    [InlineData("javascript:alert(1)")]
    [InlineData("ftp://example.com/file")]
    [InlineData("https://user:secret@example.com/")]
    [InlineData("https:///nohost")]
    public void EverythingElseIsRefused(string? url)
    {
        Assert.False(ExternalBrowser.IsWeb(url));
        Assert.False(ExternalBrowser.Open(url));
    }
}
