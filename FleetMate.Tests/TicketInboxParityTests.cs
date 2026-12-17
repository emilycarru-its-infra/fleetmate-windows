using System.Globalization;
using FleetMate.Core.Models.Tickets;
using Xunit;

namespace FleetMate.Tests;

/// <summary>
/// The Inbox as the Mac shows it: Unread Only, Mail's dates, the notification
/// email's policy, where a comment opens in the Activity, and the number on the
/// taskbar icon. Every fixture is synthetic.
/// </summary>
public sealed class TicketInboxParityTests
{
    private static readonly CultureInfo En = CultureInfo.GetCultureInfo("en-US");
    private static readonly DateTime Now = new(2026, 10, 31, 15, 0, 0, DateTimeKind.Local);

    private static TicketInboxItem Item(int feedId, DateTime created, string? html = "<p>Hello</p>", bool isPrivate = false) => new()
    {
        FeedId = feedId, TicketId = 100 + feedId, TicketTitle = $"DEMO-{feedId} printer", Author = "Avery Example",
        Created = created, Body = "Hello", BodyHtml = html, IsPrivate = isPrivate,
    };

    [Fact]
    public void UnreadOnlyDropsReadCommentsButKeepsTheOneJustOpened()
    {
        var items = new[] { Item(1, Now.AddHours(-3)), Item(2, Now.AddHours(-2)), Item(3, Now.AddHours(-1)) };

        Assert.Equal([3, 2, 1], TicketInboxFilter.Visible(items, _ => true, unreadOnly: false).Select(i => i.FeedId));
        Assert.Equal([3], TicketInboxFilter.Visible(items, i => i.FeedId != 3, unreadOnly: true).Select(i => i.FeedId));
        Assert.Equal([3, 2], TicketInboxFilter.Visible(items, i => i.FeedId != 3, unreadOnly: true, keepFeedId: 2).Select(i => i.FeedId));
        Assert.Empty(TicketInboxFilter.Visible(items, _ => true, unreadOnly: true));
    }

    [Fact]
    public void UnreadOnlyListsNewestFirst()
    {
        var items = new[] { Item(1, Now.AddHours(-3)), Item(2, Now.AddHours(-1)), Item(3, Now.AddHours(-2)) };
        Assert.Equal([2, 3, 1], TicketInboxFilter.Visible(items, _ => false, unreadOnly: true).Select(i => i.FeedId));
    }

    [Fact]
    public void EmptyWordsNameTheFilter()
    {
        Assert.Equal("No unread comments.", TicketInboxFilter.EmptyText(true));
        Assert.Equal("No comments have notified you in the last 90 days.", TicketInboxFilter.EmptyText(false));
    }

    [Theory]
    [InlineData(2026, 10, 31, 13, "1:00 PM")]
    [InlineData(2026, 10, 30, 22, "Yesterday")]
    [InlineData(2026, 10, 29, 15, "Thursday")]
    [InlineData(2026, 10, 26, 15, "Monday")]
    [InlineData(2026, 10, 24, 16, "Saturday")]
    [InlineData(2026, 10, 24, 15, "10/24/2026")]
    [InlineData(2026, 9, 2, 9, "9/2/2026")]
    public void DatesAreWordedAsInMail(int year, int month, int day, int hour, string expected) =>
        Assert.Equal(expected, TicketInboxRowText.ShortDate(new DateTime(year, month, day, hour, 0, 0, DateTimeKind.Local), Now, En).Replace('\u202f', ' '));

    [Fact]
    public void RowWordsCarryTitleNumberAndPrivacy()
    {
        var item = Item(7, DateTime.Now.AddMinutes(-5), isPrivate: true);
        item.Body = "Hi,\n\n  rolled the   driver back.\r\n";
        Assert.Equal("#107", TicketInboxRowText.Number(item));
        Assert.Equal("DEMO-7 printer", TicketInboxRowText.Title(item));
        Assert.Equal("Hi, rolled the driver back.", TicketInboxRowText.OneRun(item));
        var spoken = TicketInboxRowText.Spoken(item, isRead: false);
        Assert.StartsWith("Unread. Avery Example, private, ", spoken);
        Assert.Contains("DEMO-7 printer, ticket 107.", spoken);
    }

    [Fact]
    public void TheScannerKeepsTheCommentHtmlUnlessItIsTooLarge()
    {
        var person = new TicketInboxPerson(Guid.NewGuid(), "Pat Example", null);
        var ticket = new TdxTicket { Id = 5, Title = "DEMO-5" };
        TdxFeedEntry Entry(int id, string body) => new()
        {
            Id = id, Body = body, CreatedUid = Guid.NewGuid(), CreatedFullName = "Avery", CreatedDate = DateTime.UtcNow.AddHours(-1),
            NotifiedList = "Pat Example",
        };
        var kept = TicketInboxMatch.Select(ticket, new[]
        {
            Entry(1, "<p>Hi <b>there</b></p>"),
            Entry(2, "<p>" + new string('x', TicketInboxMatch.MaxKeptHtml) + "</p>"),
        }, person, DateTime.UtcNow.AddDays(-1));
        Assert.Equal("<p>Hi <b>there</b></p>", kept.Single(i => i.FeedId == 1).BodyHtml);
        Assert.Null(kept.Single(i => i.FeedId == 2).BodyHtml);
        Assert.StartsWith("xxx", kept.Single(i => i.FeedId == 2).Body);
    }

    [Fact]
    public void TheEmailPageCarriesThePolicyBeforeTheComment()
    {
        var page = TicketEmailPage.Build(Item(1, Now, html: "<p>Body <a href=\"https://example.edu/x\">link</a></p>"), "Oct 31, 2026 3:00 PM");
        var policy = page.IndexOf("Content-Security-Policy", StringComparison.Ordinal);
        Assert.InRange(policy, 0, page.IndexOf("<p>Body", StringComparison.Ordinal));
        Assert.Contains("default-src 'none'", page);
        Assert.Contains("form-action 'none'", page);
        Assert.Contains("frame-src 'none'", page);
        Assert.Contains("base-uri 'none'", page);
        Assert.DoesNotContain("script-src", page);
        Assert.DoesNotContain("https:;", page);
        Assert.Contains("img-src data:;", page);
        Assert.Contains("#101", page);
        Assert.Contains("DEMO-1 printer", page);
    }

    [Fact]
    public void ACommentSavedWithoutHtmlShowsItsTextEscaped()
    {
        var item = Item(1, Now, html: null);
        item.Body = "1 < 2 & <script>alert(1)</script>";
        var page = TicketEmailPage.Build(item, null);
        Assert.Contains("1 &lt; 2 &amp; &lt;script&gt;", page);
        Assert.DoesNotContain("<script>", page);
    }

    [Fact]
    public void TheTitleAndAuthorAreEscapedInTheHeader()
    {
        var item = Item(1, Now);
        item.TicketTitle = "<img src=x onerror=alert(1)>";
        item.Author = "A & B";
        var page = TicketEmailPage.Build(item, "today");
        Assert.DoesNotContain("<img src=x", page);
        Assert.Contains("A &amp; B", page);
    }

    [Theory]
    [InlineData("data:text/html;base64,AAAA", true, false, TicketEmailNavigation.Allow)]
    [InlineData("data:text/html;base64,AAAA", false, false, TicketEmailNavigation.Cancel)]
    [InlineData("https://example.edu/page", false, true, TicketEmailNavigation.OpenInBrowser)]
    [InlineData("http://example.edu/page", false, true, TicketEmailNavigation.OpenInBrowser)]
    [InlineData("mailto:a@example.edu", false, true, TicketEmailNavigation.Cancel)]
    [InlineData("file:///C:/Windows/notepad.exe", false, true, TicketEmailNavigation.Cancel)]
    [InlineData("\\\\host\\share\\x", false, true, TicketEmailNavigation.Cancel)]
    [InlineData("https://user:pw@example.edu/", false, true, TicketEmailNavigation.Cancel)]
    [InlineData("javascript:alert(1)", false, true, TicketEmailNavigation.Cancel)]
    [InlineData("https://example.edu/refresh", false, false, TicketEmailNavigation.Cancel)]
    [InlineData("https://example.edu/refresh", true, false, TicketEmailNavigation.Allow)]
    public void OnlyTheFirstLoadIsAllowedAndOnlyWebLinksLeave(string uri, bool initialPending, bool userInitiated, TicketEmailNavigation expected) =>
        Assert.Equal(expected, TicketEmailPage.Decide(uri, initialPending, userInitiated));

    [Theory]
    [InlineData(10, 48)]
    [InlineData(200.2, 201)]
    [InlineData(5000, 420)]
    [InlineData(double.NaN, 120)]
    public void TheViewFitsItsContentWithinLimits(double content, double expected) =>
        Assert.Equal(expected, TicketEmailPage.FitHeight(content));

    [Fact]
    public void AMeasuredHeightReadsFromTheScriptResult()
    {
        Assert.Equal(312, TicketEmailPage.ParseMeasured("312"));
        Assert.Equal(312.5, TicketEmailPage.ParseMeasured("312.5"));
        Assert.True(double.IsNaN(TicketEmailPage.ParseMeasured("null")));
    }

    private static TdxFeedEntry Feed(int id, string? by = "Avery", string? body = "text", params TdxFeedEntry[] replies) => new()
    {
        Id = id, CreatedFullName = by, Body = body, Replies = replies.Length == 0 ? null : replies.ToList(),
    };

    [Fact]
    public void TheFilterSwitchesOnlyWhenTheCurrentOneHidesTheComment()
    {
        var feed = new List<TdxFeedEntry> { Feed(1), Feed(2, body: ""), Feed(3, by: "System") };
        Assert.Equal(TicketFeedFilter.Comments, TicketFeedFocus.FilterFor(feed, 1, TicketFeedFilter.Comments));
        Assert.Equal(TicketFeedFilter.All, TicketFeedFocus.FilterFor(feed, 1, TicketFeedFilter.All));
        Assert.Equal(TicketFeedFilter.Activity, TicketFeedFocus.FilterFor(feed, 2, TicketFeedFilter.Comments));
        Assert.Equal(TicketFeedFilter.All, TicketFeedFocus.FilterFor(feed, 3, TicketFeedFilter.Comments));
        Assert.Null(TicketFeedFocus.FilterFor(feed, 99, TicketFeedFilter.Comments));
    }

    [Fact]
    public void AReplyIsFoundInItsThread()
    {
        var feed = new List<TdxFeedEntry> { Feed(1, replies: Feed(11)) };
        Assert.True(TicketFeedFocus.Shows(feed, TicketFeedFilter.Comments, 11));
    }

    [Fact]
    public void AnEntryBeyondTheNewestShownIsNotFound()
    {
        var feed = Enumerable.Range(1, TicketFeedView.MaxShown + 1).Select(i => Feed(i)).ToList();
        Assert.Null(TicketFeedFocus.FilterFor(feed, TicketFeedView.MaxShown + 1, TicketFeedFilter.Comments));
    }

    [Theory]
    [InlineData(0, true, "", "")]
    [InlineData(3, false, "", "")]
    [InlineData(1, true, "1", "1 unread ticket comment")]
    [InlineData(12, true, "12", "12 unread ticket comments")]
    [InlineData(250, true, "99+", "250 unread ticket comments")]
    public void TheTaskbarIconShowsTheCountOnlyWhenOnAndAboveZero(int unread, bool enabled, string label, string description)
    {
        Assert.Equal(label, TicketInboxIndicator.TaskbarLabel(unread, enabled));
        Assert.Equal(description, TicketInboxIndicator.TaskbarDescription(unread, enabled));
    }

    private const string Origin = "https://tdx.example.edu";

    [Fact]
    public void ThePolicyNamesNoBareHttpsByDefault()
    {
        Assert.DoesNotMatch(@"https:[; ]", TicketEmailPage.Policy(null, false));
        Assert.DoesNotMatch(@"https:[; ]", TicketEmailPage.Policy(Origin, false));
        Assert.Contains("img-src data: https://tdx.example.edu;", TicketEmailPage.Policy(Origin + "/TDWebApi", false));
        Assert.Contains("img-src data: https://tdx.example.edu:8443;", TicketEmailPage.Policy("https://tdx.example.edu:8443/x", false));
    }

    [Theory]
    [InlineData("http://tdx.example.edu")]
    [InlineData("https://user:pw@tdx.example.edu")]
    [InlineData("https://tdx.example.edu; script-src *")]
    [InlineData("https://tdx.example.edu' https: '")]
    [InlineData("https://exa mple.edu")]
    [InlineData("https://*.example.edu")]
    [InlineData("data:image/png;base64,AAAA")]
    [InlineData("javascript:alert(1)")]
    [InlineData("not an address")]
    [InlineData("")]
    [InlineData(null)]
    public void AHostileOrMalformedAddressAddsNothing(string? configured)
    {
        Assert.Null(TicketEmailPage.TrustedOrigin(configured));
        Assert.Equal(TicketEmailPage.Policy(null, false), TicketEmailPage.Policy(configured, false));
        Assert.Contains("img-src data:;", TicketEmailPage.Policy(configured, false));
    }

    [Fact]
    public void RemoteImagesAreAskedForPerEmail()
    {
        var item = Item(1, Now, html: "<p><img src=\"https://tracker.example.net/p.gif\"></p>");
        var other = Item(2, Now, html: "<p><img src=\"https://tracker.example.net/p.gif\"></p>");
        Assert.True(TicketEmailPage.HasRemoteImages(item, Origin));
        var off = TicketEmailPage.Build(item, null, Origin);
        var on = TicketEmailPage.Build(item, null, Origin, remoteImages: true);
        var next = TicketEmailPage.Build(other, null, Origin);
        Assert.DoesNotContain("img-src data: https: ", off);
        Assert.Contains("img-src data: https:;", on);
        Assert.Contains("img-src data: https://tdx.example.edu;", next);
    }

    [Fact]
    public void ImagesFromTheTrustedOriginOrInlineAreNotRemote()
    {
        Assert.False(TicketEmailPage.HasRemoteImages(Item(1, Now, html: "<img src=\"https://tdx.example.edu/img/a.png\"><img src=\"data:image/png;base64,AAAA\">"), Origin));
        Assert.True(TicketEmailPage.HasRemoteImages(Item(1, Now, html: "<img alt=x src='http://tdx.example.edu/a.png'>"), Origin));
        Assert.True(TicketEmailPage.HasRemoteImages(Item(1, Now, html: "<img src=\"https://tdx.example.edu.evil.example.net/a.png\">"), Origin));
        Assert.True(TicketEmailPage.HasRemoteImages(Item(1, Now, html: "<img src=\"https://tdx.example.edu/a.png\">"), null));
        Assert.False(TicketEmailPage.HasRemoteImages(Item(1, Now, html: null), Origin));
    }

    [Theory]
    [InlineData("data:text/html;base64,AAAA", false, true)]
    [InlineData("https://tdx.example.edu/img/a.png", false, true)]
    [InlineData("https://tracker.example.net/p.gif", false, false)]
    [InlineData("https://tracker.example.net/p.gif", true, true)]
    [InlineData("http://tracker.example.net/p.gif", true, false)]
    [InlineData("http://tdx.example.edu/a.png", false, false)]
    [InlineData("https://tdx.example.edu.evil.example.net/a.png", false, false)]
    [InlineData("file:///C:/x.png", true, false)]
    public void TheBrowserHoldsTheSameRule(string uri, bool remote, bool allowed) =>
        Assert.Equal(allowed, TicketEmailPage.AllowsRequest(uri, Origin, remote));

    [Fact]
    public void ThePolicyComesBeforeAnyUntrustedMarkup()
    {
        var item = Item(1, Now, html: "<meta http-equiv=\"Content-Security-Policy\" content=\"img-src *\"><p>x</p>");
        item.TicketTitle = "T";
        var page = TicketEmailPage.Build(item, "d", Origin);
        Assert.True(page.IndexOf("Content-Security-Policy", StringComparison.Ordinal) < page.IndexOf("<p>x</p>", StringComparison.Ordinal));
        Assert.StartsWith("<!doctype html><html><head><meta http-equiv=\"Content-Security-Policy\"", page);
    }
}

public sealed class TicketInboxLaunchTests
{
    [Theory]
    [InlineData(false, true, true, true, true, true)]
    [InlineData(false, true, true, false, false, true)]
    [InlineData(false, true, true, true, false, false)]
    [InlineData(true, true, true, true, true, false)]
    [InlineData(false, false, true, true, true, false)]
    [InlineData(false, true, false, true, true, false)]
    public void TheInboxRunsOnlyForAConfirmedPersonInALiveTicketsModule(
        bool demo, bool configured, bool moduleOn, bool sso, bool signedIn, bool expected) =>
        Assert.Equal(expected, TicketInboxLaunch.ShouldRun(demo, configured, moduleOn, sso, signedIn));

    [Fact]
    public void TheTicketsTabIsAKnownTab() =>
        Assert.Contains(TicketInboxLaunch.TicketsTab, FleetMate.Core.Config.AppTabs.Order);
}
