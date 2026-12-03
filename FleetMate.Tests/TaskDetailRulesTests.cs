using FleetMate.Core.Models.Projects;
using FleetMate.Core.Services.Projects;
using Xunit;

namespace FleetMate.Tests;

/// <summary>The task detail's rules in Core, shared by FleetMate.GUI and the WinUI app.</summary>
public class TaskDetailRulesTests
{
    private static readonly DateTime Now = new(2026, 3, 4, 12, 0, 0, DateTimeKind.Utc);

    [Theory]
    [InlineData("<p>One</p><p>Two &amp; three</p>", "One\nTwo & three")]
    [InlineData("Line<br>next<br/>last", "Line\nnext\nlast")]
    [InlineData("plain text", "plain text")]
    [InlineData("<div>a</div><div></div><div></div><div>b</div>", "a\n\nb")]
    [InlineData("<script>alert(1)</script>text", "alert(1)text")]
    public void HtmlBecomesText(string html, string expected) => Assert.Equal(expected, TaskDetailText.HtmlToText(html));

    [Fact]
    public void MissingHtmlIsEmptyText() => Assert.Equal("", TaskDetailText.HtmlToText(null));

    [Fact]
    public void TextIsEncodedBeforeItIsStoredAsHtml() =>
        Assert.Equal("a &lt;b&gt;<br>c &amp; d", TaskDetailText.TextToHtml("  a <b>\r\nc & d  "));

    [Fact]
    public void ARelativeTimeUsesTheCommentUnits()
    {
        Assert.Equal("just now", TaskDetailText.Relative(Now.AddSeconds(-5), Now));
        Assert.Equal("7m ago", TaskDetailText.Relative(Now.AddMinutes(-7), Now));
        Assert.Equal("3h ago", TaskDetailText.Relative(Now.AddHours(-3), Now));
        Assert.Equal("2d ago", TaskDetailText.Relative(Now.AddDays(-2), Now));
    }

    [Theory]
    [InlineData(1, "1 – Critical")]
    [InlineData(4, "4 – Low")]
    [InlineData(0, "–")]
    [InlineData(9, "–")]
    [InlineData(null, "–")]
    public void PrioritiesHaveLabels(int? priority, string expected) => Assert.Equal(expected, WorkItemDetailRules.PriorityLabel(priority));

    [Fact]
    public void AnOpenItemFinishesAsClosedAndAFinishedOneReactivatesAsActive()
    {
        var states = new[] { "New", "Active", "Resolved", "Closed" };
        Assert.Equal(new QuickStates("Closed", "Active", false), WorkItemDetailRules.QuickStatesFor(states, "Active"));
        Assert.True(WorkItemDetailRules.QuickStatesFor(states, "closed").IsTerminal);
    }

    [Fact]
    public void ADoneProcessUsesItsOwnStates()
    {
        var quick = WorkItemDetailRules.QuickStatesFor(new[] { "To Do", "Doing", "Done" }, "Doing");
        Assert.Equal("Done", quick.Done);
        Assert.Equal("To Do", quick.Reopen);
    }

    [Fact]
    public void StatesFallBackToTheCommonSetBeforeTheyLoad()
    {
        var quick = WorkItemDetailRules.QuickStatesFor(Array.Empty<string>(), "New");
        Assert.Equal(("Closed", "Active"), (quick.Done, quick.Reopen));
    }

    [Fact]
    public void AttachmentsAreWebAddressesFromRelationsAndLongText()
    {
        var detail = TaskDetailDemoData.WorkItem(101, Now);
        var found = WorkItemDetailRules.Attachments(detail, uri => uri.Host.EndsWith(".example.com", StringComparison.OrdinalIgnoreCase));
        var attachment = Assert.Single(found);
        Assert.Equal("certificate-report.txt", attachment.Name);
        Assert.StartsWith("https://", attachment.Url);
    }

    [Fact]
    public void AttachmentsOnOtherHostsAreIgnored()
    {
        var item = new WorkItemDetail
        {
            Description = "<img src=\"https://evil.example.invalid/_apis/wit/attachments/00000000-0000-0000-0000-000000000001\">",
        };
        Assert.Empty(WorkItemDetailRules.Attachments(item, _ => false));
    }

    [Fact]
    public void OwnNamesIgnoreBlanksAndCase()
    {
        var names = WorkItemDetailRules.OwnNames("Ada", null, " ", "ada@example.org");
        Assert.Equal(2, names.Count);
        Assert.Contains("ADA", names);
    }

    [Theory]
    [InlineData("d73a4a", 0xd7, 0x3a, 0x4a)]
    [InlineData("#00ff7f", 0x00, 0xff, 0x7f)]
    [InlineData("zz", 128, 128, 128)]
    [InlineData(null, 128, 128, 128)]
    public void LabelColoursReadHex(string? hex, int r, int g, int b) =>
        Assert.Equal(((byte)r, (byte)g, (byte)b), IssueDetailRules.LabelRgb(hex));

    [Fact]
    public void ACommitIsLinkedByItsFullSha()
    {
        var repo = new DevOpsRepository("repo-id", "tools", "project-id", "Campus");
        var (uri, name) = CodeLinkRules.Artifact(repo, new CodeLinkCandidate("commit", "abcdef1234", "Fix", null));
        Assert.Equal("Fixed in Commit", name);
        Assert.StartsWith("vstfs:///Git/Commit/", uri);
        Assert.EndsWith("abcdef1234", uri);
        Assert.Equal("Pull Request", CodeLinkRules.Artifact(repo, new CodeLinkCandidate("pr", "12", "PR", null)).Name);
        Assert.Equal("Branch", CodeLinkRules.Artifact(repo, new CodeLinkCandidate("branch", "main", "main", null)).Name);
    }

    [Fact]
    public void LinkToCodeSearchMatchesTitleKeyAndDetail()
    {
        var items = TaskDetailDemoData.Branches();
        Assert.Equal(3, CodeLinkRules.Matches(items, " ").Count);
        Assert.Single(CodeLinkRules.Matches(items, "CERTIFICATES"));
        Assert.Single(CodeLinkRules.Matches(items, "default branch"));
        Assert.Empty(CodeLinkRules.Matches(items, "nothing like this"));
    }

    [Fact]
    public void ThePreviewMayLoadOnlyTheStagedFile()
    {
        var path = Path.Combine(Path.GetTempPath(), "FleetMateAttachments", "preview.pdf");
        Assert.True(RecordAttachments.AllowsLocalResource(new Uri(path).AbsoluteUri, path));
        Assert.False(RecordAttachments.AllowsLocalResource(new Uri(path).AbsoluteUri + "?x=1", path));
        Assert.False(RecordAttachments.AllowsLocalResource("https://example.invalid/file.pdf", path));
    }

    [Fact]
    public void DemoWorkItemsAreFictionalAndComplete()
    {
        var detail = TaskDetailDemoData.WorkItem(103, Now);
        Assert.Equal(103, detail.Id);
        Assert.StartsWith(ProjectsDemoData.Organization, detail.WebUrl);
        Assert.All(detail.Relations.Where(r => r.Kind == WorkItemRelationKind.Attachment), r => Assert.Contains("example.com", r.Url));
        Assert.Equal(105, detail.ParentId);
        Assert.NotEmpty(TaskDetailDemoData.Discussion(Now));
        Assert.All(TaskDetailDemoData.Members, m => Assert.EndsWith("@example.edu", m.UniqueName));
    }

    [Fact]
    public void DemoCommentsIncludeOneOfTheViewersOwn()
    {
        var own = WorkItemDetailRules.OwnNames(TaskDetailDemoData.OwnNames);
        var comments = TaskDetailDemoData.Discussion(Now);
        Assert.Contains(comments, c => WorkItemDetailRules.IsOwnComment(c, own));
        Assert.Contains(comments, c => !WorkItemDetailRules.IsOwnComment(c, own));
    }

    [Fact]
    public void DemoIssuesUseExampleAddresses()
    {
        var issue = TaskDetailDemoData.Issue("example-org", "sync-tool", 17, Now);
        Assert.Equal(17, issue.Number);
        Assert.Contains("example.com", issue.HtmlUrl);
        Assert.NotEmpty(TaskDetailDemoData.IssueComments(Now));
    }
}
