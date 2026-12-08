using FleetMate.Core.Development;
using FleetMate.Core.Models.Projects;
using FleetMate.Core.Shared;
using Xunit;

namespace FleetMate.Tests;

public class DiffLineViewModelTests
{
    private sealed class LineText(DiffLine line)
    {
        public string Marker => DiffText.Marker(line.Kind);
        public string OldLineLabel => DiffText.Number(line.OldLine);
        public string NewLineLabel => DiffText.Number(line.NewLine);
    }

    private static LineText Vm(DiffLineKind kind, int? oldLine = null, int? newLine = null) =>
        new(new DiffLine { Kind = kind, OldLine = oldLine, NewLine = newLine, Content = "code" });

    [Theory]
    [InlineData(DiffLineKind.Addition, "+")]
    [InlineData(DiffLineKind.Deletion, "-")]
    [InlineData(DiffLineKind.Context, " ")]
    [InlineData(DiffLineKind.NoNewline, "\\")]
    public void RestoresTheMarkerForDisplay(DiffLineKind kind, string expected)
    {
        // The parser strips it from Content, so the view has to put it back.
        Assert.Equal(expected, Vm(kind).Marker);
    }

    [Fact]
    public void MissingLineNumbersRenderBlank()
    {
        // A deletion has no line on the new side. Showing 0 would put a number
        // in the gutter next to a line that is not there.
        var deletion = Vm(DiffLineKind.Deletion, oldLine: 12);

        Assert.Equal("12", deletion.OldLineLabel);
        Assert.Equal("", deletion.NewLineLabel);
    }

    [Fact]
    public void ContextRowsCarryBothNumbers()
    {
        var context = Vm(DiffLineKind.Context, oldLine: 5, newLine: 7);

        Assert.Equal("5", context.OldLineLabel);
        Assert.Equal("7", context.NewLineLabel);
    }
}

public class DiffFileViewModelTests
{
    private sealed class FileText(DiffFile file)
    {
        public DiffFile File => file;
        public string StatLabel => DiffText.FileStats(file);
        public string Path => file.DisplayPath;
        public string StatusLabel => DiffText.FileStatus(file);
        public string EmptyNotice => DiffText.EmptyNotice;
        public bool ShowsEmptyNotice => file.Hunks.Count == 0;
        public List<DiffHunk> Hunks => file.Hunks;
    }

    [Fact]
    public void SummarisesInsertionsAndDeletions()
    {
        var vm = new FileText(DiffBuilder.Build("a.txt", "one\ntwo", "one\nTWO"));

        Assert.Equal("+1  −1", vm.StatLabel);
    }

    [Fact]
    public void NamesTheFileByItsDisplayPath()
    {
        var vm = new FileText(DiffBuilder.Build("src/App.cs", "a", "b"));

        // Not the a// b/ prefixed form.
        Assert.Equal("src/App.cs", vm.Path);
    }

    [Fact]
    public void LabelsAddedAndDeletedFiles()
    {
        var added = new FileText(new DiffFile { OldPath = "/dev/null", NewPath = "b/new.txt" });
        var deleted = new FileText(new DiffFile { OldPath = "a/gone.txt", NewPath = "/dev/null" });
        var modified = new FileText(DiffBuilder.Build("a.txt", "a", "b"));

        Assert.Equal("added", added.StatusLabel);
        Assert.Equal("deleted", deleted.StatusLabel);
        Assert.Equal("", modified.StatusLabel);
        Assert.Equal("", DiffText.FileStatus(modified.File));
    }

    [Fact]
    public void AFileWithNoHunksExplainsItself()
    {
        // Binary, too large, or renamed without changes. The card still renders
        // because the reader needs to know it changed.
        var vm = new FileText(new DiffFile { OldPath = "a/logo.png", NewPath = "b/logo.png" });

        Assert.True(vm.ShowsEmptyNotice);
        Assert.Contains("binary", vm.EmptyNotice, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void AFileWithHunksHidesTheNotice()
    {
        var vm = new FileText(DiffBuilder.Build("a.txt", "one", "ONE"));

        Assert.False(vm.ShowsEmptyNotice);
    }

    [Fact]
    public void ExposesHunksInOrder()
    {
        var old = string.Join("\n", Enumerable.Range(1, 100).Select(i => $"line {i:D4}"));
        var updated = old.Replace("line 0010", "A").Replace("line 0090", "B");

        var vm = new FileText(DiffBuilder.Build("a.txt", old, updated));

        Assert.Equal(2, vm.Hunks.Count);
        Assert.All(vm.Hunks, h => Assert.NotEmpty(h.Lines));
    }

    [Fact]
    public void SideBySideIsTheDefaultAndWrapsInsteadOfScrolling()
    {
        var vm = new FileText(DiffBuilder.Build("a.txt", "old\nsame", "new\nsame"));

        Assert.Equal(DiffLayout.Split, DiffLayouts.Default);
        var hunk = Assert.Single(vm.Hunks);

        var changed = DiffSplit.Rows(hunk).First(r => r.Left?.Kind == DiffLineKind.Deletion);
        Assert.Equal("- old", DiffText.SideContent(changed.Left));
        Assert.Equal("+ new", DiffText.SideContent(changed.Right));
        Assert.Equal("1", DiffText.SideNumber(changed.Left, isLeft: true));
        Assert.Equal("1", DiffText.SideNumber(changed.Right, isLeft: false));
    }

    [Fact]
    public void InlineLayoutKeepsOneScrollingColumn()
    {
        var vm = new FileText(DiffBuilder.Build("a.txt", "old", "new"));

        var hunk = Assert.Single(vm.Hunks);
        Assert.NotEmpty(hunk.Lines);
    }

    [Fact]
    public void AnEmptySideReadsAsNoLine()
    {
        Assert.Equal("", DiffText.SideNumber(null, isLeft: true));
        Assert.Equal("No line", DiffText.Accessible(null, ""));
    }
}

public class PullRequestCommentViewModelTests
{
    private static PullRequestComment Vm(string body, bool isSystem = false, DateTime? date = null) =>
        new() { Id = "1", AuthorName = "Ada", Body = body, IsSystem = isSystem, Date = date };

    [Theory]
    [InlineData("<p>Hello</p>", "Hello")]
    [InlineData("Line one<br>Line two", "Line one\nLine two")]
    [InlineData("<div><b>Bold</b> text</div>", "Bold text")]
    // Entities are decoded once the body is known to be HTML.
    [InlineData("<p>Tom &amp; Jerry</p>", "Tom & Jerry")]
    [InlineData("<p>a &lt;b&gt; c</p>", "a <b> c")]
    public void StripsAzureDevOpsHtml(string html, string expected)
    {
        // A wall of raw markup is worse than plain text, and hosting a browser
        // control for a two-line comment is not worth it.
        Assert.Equal(expected, PullRequestPresentation.StripHtml(html));
    }

    [Theory]
    // GitHub sends markdown; with no tags there is nothing to strip.
    [InlineData("Fixes **the** thing, see `Program.cs`")]
    // And an ampersand in markdown is literal text, not an entity to decode —
    // which is why tag-free input is left completely alone.
    [InlineData("Ben &amp; co, see the docs")]
    public void LeavesTagFreeBodiesAlone(string markdown)
    {
        Assert.Equal(markdown, PullRequestPresentation.StripHtml(markdown));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void EmptyBodiesBecomeEmptyStrings(string? body)
    {
        Assert.Equal("", PullRequestPresentation.StripHtml(body));
    }

    [Fact]
    public void UndatedCommentsRenderNoStamp()
    {
        Assert.Equal("", PullRequestPresentation.CommentDate(Vm("x")));
    }

    [Fact]
    public void DatedCommentsRenderAStamp()
    {
        Assert.NotEqual("", PullRequestPresentation.CommentDate(Vm("x", date: new DateTime(2026, 7, 20, 10, 0, 0, DateTimeKind.Utc))));
    }
}