using FleetMate.Core.Knowledge;
using Xunit;

namespace FleetMate.Tests;

/// <summary>Where a Handbook page's images may come from: its own folder in the local copy, and nowhere else. Synthetic files only.</summary>
public sealed class HandbookImagesTests : IDisposable
{
    private readonly string _base = Path.Combine(Path.GetTempPath(), "fm-hbimg-" + Guid.NewGuid().ToString("N"));
    private string Root => Path.Combine(_base, "content");

    public HandbookImagesTests()
    {
        Directory.CreateDirectory(Path.Combine(Root, "guides", "setup", "img"));
        Directory.CreateDirectory(Path.Combine(_base, "content-other"));
        File.WriteAllBytes(Path.Combine(Root, "guides", "setup", "photo.png"), new byte[] { 1, 2, 3 });
        File.WriteAllBytes(Path.Combine(Root, "guides", "setup", "img", "shot.JPG"), new byte[] { 1 });
        File.WriteAllBytes(Path.Combine(Root, "guides", "top.png"), new byte[] { 1 });
        File.WriteAllBytes(Path.Combine(Root, "guides", "setup", "notes.txt"), new byte[] { 1 });
        File.WriteAllBytes(Path.Combine(_base, "secret.png"), new byte[] { 1 });
        File.WriteAllBytes(Path.Combine(_base, "content-other", "sibling.png"), new byte[] { 1 });
    }

    public void Dispose() => Directory.Delete(_base, recursive: true);

    private string? Resolve(string? source) => HandbookImages.Resolve(Root, "guides/setup/index.md", source);

    [Theory]
    [InlineData("photo.png")]
    [InlineData("./photo.png")]
    [InlineData("img/shot.JPG")]
    [InlineData("img/../photo.png", false)]
    [InlineData("photo%2Epng")]
    public void APlainRelativePathInTheCopyIsFound(string source, bool found = true) =>
        Assert.Equal(found, Resolve(source) != null);

    [Fact]
    public void TheFoundPathIsInsideTheCopy()
    {
        var path = Resolve("img/shot.JPG")!;
        Assert.StartsWith(Path.GetFullPath(Root) + Path.DirectorySeparatorChar, path);
    }

    [Theory]
    [InlineData("../top.png")]
    [InlineData("../../../secret.png")]
    [InlineData("img/../../top.png")]
    [InlineData("%2e%2e/top.png")]
    [InlineData("..%2ftop.png")]
    [InlineData("%2E%2E%2F%2E%2E%2F%2E%2E%2Fsecret.png")]
    [InlineData("..\\top.png")]
    [InlineData("img\\shot.JPG")]
    [InlineData("/guides/top.png")]
    [InlineData("//host/share/x.png")]
    [InlineData("C:/x.png")]
    [InlineData("C:\\x.png")]
    [InlineData("\\\\host\\share\\x.png")]
    [InlineData("file:///etc/x.png")]
    [InlineData("https://example.com/x.png")]
    [InlineData("http://example.com/x.png")]
    [InlineData("//example.com/x.png")]
    [InlineData("data:image/png;base64,AAAA")]
    [InlineData("photo.png?x=1")]
    [InlineData("photo.png#frag")]
    [InlineData("~/photo.png")]
    [InlineData(".../top.png")]
    [InlineData("notes.txt")]
    [InlineData("missing.png")]
    [InlineData("")]
    [InlineData(null)]
    public void AnythingElseIsRefused(string? source) => Assert.Null(Resolve(source));

    [Fact]
    public void ASiblingFolderWithTheSamePrefixIsNotTheCopy() =>
        Assert.Null(HandbookImages.Resolve(Root, "x.md", "../content-other/sibling.png"));

    [Fact]
    public void AFileReachedThroughALinkIsRefused()
    {
        var link = Path.Combine(Root, "guides", "setup", "linked.png");
        try { File.CreateSymbolicLink(link, Path.Combine(_base, "secret.png")); }
        catch (Exception) { return; } // a platform or account that may not make links has nothing to test
        Assert.Null(Resolve("linked.png"));

        var folderLink = Path.Combine(Root, "guides", "setup", "out");
        try { Directory.CreateSymbolicLink(folderLink, _base); }
        catch (Exception) { return; }
        Assert.Null(Resolve("out/secret.png"));
    }

    [Fact]
    public void AnOversizedImageIsRefused()
    {
        using (var stream = File.Create(Path.Combine(Root, "guides", "setup", "big.png"))) stream.SetLength(HandbookImages.MaxBytes + 1);
        Assert.Null(Resolve("big.png"));
    }

    [Fact]
    public void CollapsedCardsAreRememberedAndOpenByDefault()
    {
        var saved = new Dictionary<string, int>();
        var state = new HandbookCardState(k => saved.TryGetValue(k, out var v) ? v : null, (k, v) => saved[k] = v);
        Assert.True(state.IsExpanded(HandbookCardState.RelatedCard));

        state.SetExpanded(HandbookCardState.RelatedCard, false);
        Assert.False(new HandbookCardState(k => saved.TryGetValue(k, out var v) ? v : null, (_, _) => { }).IsExpanded(HandbookCardState.RelatedCard));

        state.SetExpanded(HandbookCardState.RelatedCard, true);
        Assert.True(state.IsExpanded(HandbookCardState.RelatedCard));
    }
}
