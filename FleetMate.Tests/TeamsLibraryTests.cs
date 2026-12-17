using FleetMate.Core.Services.Teams;
using FleetMate.Core.Services.Terminal;
using FleetMate.Core.Teams;
using Xunit;

namespace FleetMate.Tests;

/// <summary>The saved threads and follows on disk, and the text the Copy commands produce.</summary>
public class TeamsLibraryTests : IDisposable
{
    private static readonly string Key = new('a', 64);
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "fleetmate-teams-library-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_dir)) Directory.Delete(_dir, recursive: true);
    }

    private static readonly string[] Hosts = { "teams.microsoft.com" };

    private static TeamsSearchHit Hit(string id = "th1", string channel = "c-1") =>
        new(id, "t-1", "Studio Team", channel, "Help Desk", "Printer jam", "Snippet", "Avery", "2026-11-30T10:00:00Z",
            "2026-11-30T11:00:00Z", 1, new[] { "Avery" }, 1, "https://teams.microsoft.com/l/message/1");

    private static TeamsBookmark Bookmark(string id = "th1", string collection = "Studio") =>
        TeamsBookmark.From(Hit(id), "Printer fix", collection, new DateTimeOffset(2026, 12, 3, 9, 0, 0, TimeSpan.Zero));

    // MARK: - Store

    [Fact]
    public void AMissingFileIsAnEmptyLibrary()
    {
        var store = new TeamsLibraryStore(_dir, Key);
        Assert.Empty(store.Load());
        Assert.Empty(store.LoadFollowing());
        Assert.False(File.Exists(store.FilePath));
    }

    [Fact]
    public void SavedThreadsAndFollowsRoundTripAndEachWriteKeepsTheOther()
    {
        var store = new TeamsLibraryStore(_dir, Key);
        store.Save(new[] { Bookmark() });
        store.SaveFollowing(new[] { "c-b", "c-a", "c-a" });

        var again = new TeamsLibraryStore(_dir, Key);
        var saved = Assert.Single(again.Load());
        Assert.Equal(Bookmark(), saved);
        Assert.Equal(new[] { "c-a", "c-b" }, again.LoadFollowing());

        again.Save(Array.Empty<TeamsBookmark>());
        Assert.Equal(new[] { "c-a", "c-b" }, again.LoadFollowing());
    }

    [Fact]
    public void TheFileIsNamedForThePersonAndHoldsOnlyOrganisingFields()
    {
        var store = new TeamsLibraryStore(_dir, Key);
        store.Save(new[] { Bookmark() });
        Assert.Equal(Path.Combine(_dir, Key + ".json"), store.FilePath);
        var json = File.ReadAllText(store.FilePath);
        Assert.Contains("\"version\": 1", json);
        Assert.Contains("\"threadId\": \"th1\"", json);
        Assert.Contains("\"collection\": \"Studio\"", json);
        Assert.DoesNotContain("Snippet", json);
        Assert.DoesNotContain("\"key\"", json);
        Assert.DoesNotContain("reference", json, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void AnAccountKeyThatIsNotAHashIsRefused()
    {
        foreach (var bad in new[] { "", "../x", new string('A', 64), new string('a', 63), "g" + new string('a', 63) })
            Assert.Throws<TeamsLibraryException>(() => new TeamsLibraryStore(_dir, bad));
    }

    [Theory]
    [InlineData("not json")]
    [InlineData("""{"version":2,"bookmarks":[]}""")]
    [InlineData("null")]
    public void AFileThatCannotBeReadIsReportedAndLeftAlone(string content)
    {
        Directory.CreateDirectory(_dir);
        var store = new TeamsLibraryStore(_dir, Key);
        File.WriteAllText(store.FilePath, content);

        Assert.Throws<TeamsLibraryException>(() => store.Load());
        Assert.Throws<TeamsLibraryException>(() => store.LoadFollowing());
        Assert.Throws<TeamsLibraryException>(() => store.Save(new[] { Bookmark() }));
        Assert.Throws<TeamsLibraryException>(() => store.SaveFollowing(new[] { "c-1" }));
        Assert.Equal(content, File.ReadAllText(store.FilePath));
    }

    [Fact]
    public void AnOversizedFileIsNotReadAtAll()
    {
        Directory.CreateDirectory(_dir);
        var store = new TeamsLibraryStore(_dir, Key);
        File.WriteAllText(store.FilePath, new string(' ', 8 * 1024 * 1024 + 1));
        Assert.Throws<TeamsLibraryException>(() => store.Load());
    }

    [Fact]
    public void AtMostFiveHundredChannelsCanBeFollowed()
    {
        var store = new TeamsLibraryStore(_dir, Key);
        store.SaveFollowing(Enumerable.Range(0, 500).Select(i => "c" + i).ToList());
        Assert.Equal(500, store.LoadFollowing().Count);
        Assert.Throws<TeamsLibraryException>(() => store.SaveFollowing(Enumerable.Range(0, 501).Select(i => "c" + i).ToList()));
        Assert.Throws<TeamsLibraryException>(() => store.SaveFollowing(new[] { " " }));
        Assert.Equal(500, store.LoadFollowing().Count);
    }

    [Fact]
    public void OnWindowsOnlyTheOwnerCanReadTheFolderAndFile()
    {
        if (!OperatingSystem.IsWindows()) return;
        var store = new TeamsLibraryStore(_dir, Key);
        store.Save(new[] { Bookmark() });
        Assert.True(PrivateFile.IsOwnerOnly(_dir));
        Assert.True(PrivateFile.IsOwnerOnly(store.FilePath));
    }

    [Fact]
    public void ASaveLeavesNoTemporaryFileBehind()
    {
        var store = new TeamsLibraryStore(_dir, Key);
        store.Save(new[] { Bookmark() });
        store.SaveFollowing(new[] { "c-1" });
        Assert.Equal(new[] { store.FilePath }, Directory.GetFiles(_dir));
    }

    [Fact]
    public void TheInMemoryLibraryKeepsWhatItIsGiven()
    {
        var store = new InMemoryTeamsLibraryStore(new[] { Bookmark() }, new[] { "c-1" });
        Assert.Single(store.Load());
        store.SaveFollowing(new[] { "c-2", "c-1", "c-2" });
        Assert.Equal(new[] { "c-1", "c-2" }, store.LoadFollowing());
        store.Save(Array.Empty<TeamsBookmark>());
        Assert.Empty(store.Load());
    }

    // MARK: - Bookmarks and rules

    [Fact]
    public void ABookmarkCleansItsNameAndCollectionAndKeepsAReferenceToTheThread()
    {
        var bookmark = TeamsBookmark.From(Hit(), " Fix\u202E the\nprinter ", " Print\u0007 studio ", DateTimeOffset.UnixEpoch);
        Assert.Equal("Fix the printer", bookmark.Title);
        Assert.Equal("Print studio", bookmark.Collection);
        Assert.Equal("c-1/th1", bookmark.Key);
        var reference = bookmark.Reference;
        Assert.Equal(("th1", "c-1", "t-1"), (reference.ThreadId, reference.ChannelId, reference.TeamId));
        Assert.Equal("https://teams.microsoft.com/l/message/1", reference.WebUrl);
        Assert.Equal(bookmark.Key, reference.Key);
    }

    [Fact]
    public void TheSameThreadIdInTwoChannelsIsTwoBookmarks() =>
        Assert.NotEqual(Bookmark("th1").Key, TeamsBookmark.From(Hit("th1", "c-2"), "x", "", DateTimeOffset.UnixEpoch).Key);

    [Fact]
    public void CollectionsAreTheNamedOnesInNameOrder()
    {
        var list = new[] { Bookmark("a", "rooms"), Bookmark("b", ""), Bookmark("c", "Print"), Bookmark("d", "rooms") };
        Assert.Equal(new[] { "Print", "rooms" }, TeamsLibraryRules.Collections(list));
    }

    [Fact]
    public void VisibleThreadsFilterByCollectionAndEveryWordNewestFirst()
    {
        var older = Bookmark("a", "Print") with { SavedAt = new DateTimeOffset(2026, 12, 1, 0, 0, 0, TimeSpan.Zero) };
        var newer = Bookmark("b", "Rooms") with { SavedAt = new DateTimeOffset(2026, 12, 2, 0, 0, 0, TimeSpan.Zero), Title = "Booking conflict" };
        var all = new[] { older, newer };
        Assert.Equal(new[] { "b", "a" }, TeamsLibraryRules.Visible(all, null, null).Select(b => b.ThreadId));
        Assert.Equal(new[] { "a" }, TeamsLibraryRules.Visible(all, "Print", "").Select(b => b.ThreadId));
        Assert.Equal(new[] { "b" }, TeamsLibraryRules.Visible(all, null, "BOOKING rooms").Select(b => b.ThreadId));
        Assert.Empty(TeamsLibraryRules.Visible(all, null, "booking print"));
    }

    // MARK: - Copy

    private static TeamsMessage Message(string text = "Hello *team*", string? edited = null, string? url = "https://teams.microsoft.com/l/message/1",
        params TeamsAttachment[] attachments) =>
        new("m1", null, "Avery\u202E Quinn", "2026-11-30T10:00:00Z", edited, text, attachments, url);

    [Fact]
    public void ACopiedMessageHasAuthorTimeTextAndAnAllowedSource()
    {
        var text = TeamsThreadCopy.Message(Message(attachments: new[]
        {
            new TeamsAttachment("plan.docx", "https://contoso.sharepoint.com/plan.docx"),
            new TeamsAttachment("evil.exe", "https://evil.test/evil.exe"),
        }), new[] { "teams.microsoft.com", "*.sharepoint.com" });
        var expected = string.Join("\n", $"Avery Quinn · {TeamsText.LocalTime("2026-11-30T10:00:00Z")}", "", "Hello *team*",
            "plan.docx: https://contoso.sharepoint.com/plan.docx", "evil.exe", "", "Source: https://teams.microsoft.com/l/message/1");
        Assert.Equal(expected, text);
    }

    [Fact]
    public void MarkdownEscapesTheTextRatherThanTrustingIt()
    {
        var text = TeamsThreadCopy.Message(Message("# Heading <b>bold</b> [x](y) `code` a_b | c\\d"), Hosts, markdown: true);
        Assert.Contains("\\# Heading &lt;b&gt;bold&lt;/b&gt; \\[x\\](y) \\`code\\` a\\_b \\| c\\\\d", text);
        Assert.StartsWith("**Avery Quinn** · ", text);
        Assert.EndsWith("[Source](<https://teams.microsoft.com/l/message/1>)", text);
    }

    [Fact]
    public void AMessageLinkOutsideTheAllowedHostsIsLeftOut()
    {
        var text = TeamsThreadCopy.Message(Message(url: "https://evil.test/m"), Hosts);
        Assert.DoesNotContain("evil.test", text);
        Assert.DoesNotContain("Source", text);
        Assert.DoesNotContain("evil.test", TeamsThreadCopy.Message(Message(url: "javascript:alert(1)"), Hosts, markdown: true));
    }

    [Fact]
    public void ACopiedThreadHasATitleWhereItWasPostedAndEachMessage()
    {
        var thread = new TeamsThread("th1", "t-1", "Studio Team", "c-1", "Help Desk", "Printer jam", "https://teams.microsoft.com/l/message/9",
            new[] { Message("First"), Message("Second", url: null) });
        var plain = TeamsThreadCopy.Thread(thread, Hosts);
        Assert.StartsWith("Printer jam\n\nStudio Team › Help Desk\n\nSource: https://teams.microsoft.com/l/message/9\n\nAvery Quinn · ", plain);
        Assert.Contains("First", plain);
        Assert.EndsWith("Second", plain);

        var markdown = TeamsThreadCopy.Thread(thread, Hosts, markdown: true);
        Assert.StartsWith("# Printer jam\n\nStudio Team › Help Desk\n\n[Open in Teams](<https://teams.microsoft.com/l/message/9>)\n\n**Avery Quinn**", markdown);
        var untitled = TeamsThreadCopy.Thread(thread with { Subject = " \n" }, Hosts);
        Assert.StartsWith("Teams thread\n", untitled);
    }

    [Fact]
    public void ThePreviewFallsBackToTheFirstLineOfThePost()
    {
        var hit = Hit() with { Subject = null, Snippet = "First line\nSecond line", WebUrl = "https://evil.test/x" };
        Assert.Equal("First line\nFirst line\nSecond line", TeamsThreadCopy.Preview(hit, Hosts));
        Assert.Equal("(no text)\n", TeamsThreadCopy.Preview(hit with { Snippet = "" }, Hosts));
    }

    // MARK: - Presentation of a thread

    [Fact]
    public void AnEditedMessageIsMarkedAndAUnchangedOneIsNot()
    {
        var thread = new TeamsThread("th1", "t-1", "Studio Team", "c-1", "Help Desk", "S", null,
            new[] { Message("a", edited: "2026-11-30T10:05:00Z"), Message("b") });
        var view = TeamsPresentation.Thread(thread);
        Assert.True(view.Messages[0].Edited);
        Assert.False(view.Messages[1].Edited);
    }

    [Fact]
    public void BrowseAndSavedStatusesSayHowManyAreShown()
    {
        var page = new TeamsBrowseResponse("2026-11-04T12:00:00Z", "v", 61, new[] { Hit() }, 30);
        Assert.StartsWith("61 threads · showing 30 · index as of 2026-", TeamsPresentation.BrowseStatus(page, 30));
        Assert.Equal("1 thread", TeamsPresentation.BrowseStatus(page with { Total = 1, AsOf = null }, 1));
        Assert.Equal("5 threads · newest activity first · 1 followed channel",
            TeamsPresentation.BrowseStatus(page with { Total = 5, AsOf = null }, 5, followedChannels: 1));
        Assert.Equal("1 saved thread", TeamsPresentation.SavedStatus(1, false));
        Assert.Equal(TeamsPresentation.NoSavedThreads, TeamsPresentation.SavedStatus(0, false));
        Assert.Equal(TeamsPresentation.NoSavedMatches, TeamsPresentation.SavedStatus(0, true));
    }
}
