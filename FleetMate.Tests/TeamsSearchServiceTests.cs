using System.Net;
using System.Text;
using FleetMate.Core.Config;
using FleetMate.Core.Services;
using FleetMate.Core.Services.Teams;
using Xunit;

namespace FleetMate.Tests;

/// <summary>
/// The Teams search client against a stubbed transport: what it puts on the
/// wire, how it decodes the API's JSON, and how each refusal surfaces.
/// </summary>
public class TeamsSearchServiceTests
{
    private const string Base = "https://search.example.org/api/";
    private const string Scope = "api://example-search/.default";

    private sealed class Stub(HttpStatusCode status, string body) : HttpMessageHandler
    {
        public List<HttpRequestMessage> Requests { get; } = new();
        public List<string?> Authorizations { get; } = new();
        public List<string?> Purposes { get; } = new();
        public List<string?> Memberships { get; } = new();
        public List<string?> Bodies { get; } = new();
        public bool MembershipFiltered { get; set; } = true;
        public Func<HttpRequestMessage, HttpResponseMessage?>? Respond { get; set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Requests.Add(request);
            Authorizations.Add(request.Headers.Authorization?.ToString());
            Purposes.Add(request.Headers.TryGetValues("X-Vantage-Purpose", out var p) ? string.Join(",", p) : null);
            Memberships.Add(request.Headers.TryGetValues(TeamsSearchService.MembershipHeader, out var m) ? string.Join(",", m) : null);
            Bodies.Add(request.Content?.ReadAsStringAsync().GetAwaiter().GetResult());
            if (Respond?.Invoke(request) is { } custom) return Task.FromResult(custom);
            var response = new HttpResponseMessage(status)
            {
                RequestMessage = request,
                Content = new StringContent(body, Encoding.UTF8, "application/json"),
            };
            if (MembershipFiltered) response.Headers.TryAddWithoutValidation(TeamsSearchService.AccessHeader, TeamsSearchService.AccessValue);
            return Task.FromResult(response);
        }
    }

    /// <summary>
    /// A token source whose broker hands out numbered tokens and records the scopes asked for. The Graph
    /// token sent for the membership check is "graph-token" (or none, when <paramref name="graphFails"/>) and is not counted.
    /// </summary>
    private static EntraTokenSource Tokens(List<string> scopes, bool graphFails = false, Func<string>? account = null)
    {
        var n = 0;
        string Account() => account?.Invoke() ?? "o-1";
        return new EntraTokenSource("00000000-0000-0000-0000-000000000000")
        {
            AcquireOverride = (scope, _) =>
            {
                if (scope == TeamsSearchService.MembershipScope)
                    return graphFails
                        ? Task.FromException<(string, DateTimeOffset)>(new EntraTokenException(scope, "no token"))
                        : Task.FromResult(("graph-token", DateTimeOffset.UtcNow.AddHours(1)));
                scopes.Add(scope);
                n++;
                return Task.FromResult((Tok(n, Account()), DateTimeOffset.UtcNow.AddHours(1)));
            },
        };
    }

    private static string Jwt(string claims) =>
        "e30." + Convert.ToBase64String(Encoding.UTF8.GetBytes(claims)).TrimEnd('=').Replace('+', '-').Replace('/', '_') + ".sig";

    /// <summary>The n-th token the stand-in broker hands out: a token for tenant t-1 and the given person.</summary>
    private static string Tok(int n, string person = "o-1") => Jwt($$"""{"tid":"t-1","oid":"{{person}}","n":{{n}}}""");

    private static TeamsSearchService Service(Stub stub, List<string>? scopes = null, bool graphFails = false, Func<string>? account = null)
    {
        var source = Tokens(scopes ?? new List<string>(), graphFails, account);
        return new TeamsSearchService(Base, Scope, stub, () => source);
    }

    private const string SearchBody = """
    {"query":"printer","as_of":"2026-11-04T12:00:00Z","total":42,"results":[
      {"thread_id":"1730000000000","team_id":"team-1","team_name":"Service Desk","channel_id":"19:abc@thread.tacv2",
       "channel_name":"General","subject":null,"snippet":"The printer on level 2 is jammed",
       "author_display_name":"Alex Example","created_at":"2026-11-01T17:30:00.123Z",
       "last_activity_at":"2026-11-02T09:00:00Z","reply_count":3,"participants":["Alex Example","Sam Example"],
       "score":12.5,"web_url":"https://teams.example.org/l/message/1"}
    ]}
    """;

    // ── Configuration ──

    [Theory]
    [InlineData(null, Scope)]
    [InlineData(Base, "  ")]
    public async Task UnconfiguredServiceRefusesWithoutARequest(string? baseUrl, string? scope)
    {
        using var service = new TeamsSearchService(baseUrl, scope);
        Assert.False(service.IsConfigured);
        var ex = await Assert.ThrowsAsync<TeamsSearchException>(() => service.GetChannelsAsync());
        Assert.Equal(TeamsSearchFailure.NotConfigured, ex.Failure);
    }

    [Fact]
    public void RegistryAndPolicyValuesSetTheTeamsKeys()
    {
        var values = new Dictionary<string, object?> { ["TeamsApiUrl"] = "https://search.example.org", ["TeamsApiScope"] = Scope, ["TeamsApiPurpose"] = "purpose.other" };
        var config = new FleetMateConfig();
        FleetMateConfig.ApplyRegistryValues(name => values.GetValueOrDefault(name), config, fromPolicy: true);
        Assert.Equal("https://search.example.org", config.TeamsApiUrl);
        Assert.Equal(Scope, config.TeamsApiScope);
        Assert.Equal("purpose.other", config.TeamsApiPurpose);
    }

    [Fact]
    public void SnakeCaseYamlKeysSetTheTeamsKeys()
    {
        var deserializer = new YamlDotNet.Serialization.DeserializerBuilder()
            .WithNamingConvention(YamlDotNet.Serialization.NamingConventions.CamelCaseNamingConvention.Instance)
            .IgnoreUnmatchedProperties()
            .Build();
        var config = deserializer.Deserialize<FleetMateConfig>("teams_api_url: https://search.example.org\nteams_api_scope: api://example-search\n");
        Assert.Equal("https://search.example.org", config.TeamsApiUrl);
        Assert.Equal("api://example-search", config.TeamsApiScope);
    }

    // ── URL building ──

    [Fact]
    public void SearchUriCarriesEveryFilterEncoded()
    {
        using var service = Service(new Stub(HttpStatusCode.OK, "{}"));
        var uri = service.BuildSearchUri(new TeamsSearchQuery(
            "  C++ & \"wifi\" #help ", "team-1", "19:abc@thread.tacv2", "Alex", "2026-10-01", "2026-11-01", 50));
        Assert.Equal("https://search.example.org/api/v1/teams/search?q=C%2B%2B%20%26%20%22wifi%22%20%23help"
                     + "&team=team-1&channel=19%3Aabc%40thread.tacv2&author=Alex&since=2026-10-01&until=2026-11-01&limit=50",
            uri.OriginalString);
    }

    [Fact]
    public void SearchUriOmitsUnsetFilters()
    {
        using var service = Service(new Stub(HttpStatusCode.OK, "{}"));
        Assert.Equal("https://search.example.org/api/v1/teams/search?q=vpn",
            service.BuildSearchUri(new TeamsSearchQuery("vpn", Team: "")).OriginalString);
    }

    [Theory]
    [InlineData("   ", null, null, null)]
    [InlineData("x", 0, null, null)]
    [InlineData("x", 101, null, null)]
    [InlineData("x", null, "2026-13-01", null)]
    [InlineData("x", null, null, "yesterday")]
    public void SearchRejectsBadArguments(string text, int? limit, string? since, string? until)
    {
        using var service = Service(new Stub(HttpStatusCode.OK, "{}"));
        var ex = Assert.Throws<TeamsSearchException>(() =>
            service.BuildSearchUri(new TeamsSearchQuery(text, Since: since, Until: until, Limit: limit)));
        Assert.Equal(TeamsSearchFailure.InvalidArgument, ex.Failure);
    }

    [Fact]
    public void ThreadUriEncodesIdAndRequiresChannel()
    {
        using var service = Service(new Stub(HttpStatusCode.OK, "{}"));
        Assert.Equal("https://search.example.org/api/v1/teams/threads/17%2F30?channel=19%3Aabc%40thread.tacv2",
            service.BuildThreadUri("17/30", "19:abc@thread.tacv2").OriginalString);
        Assert.Throws<TeamsSearchException>(() => service.BuildThreadUri("1", " "));
        Assert.Throws<TeamsSearchException>(() => service.BuildThreadUri("", "c"));
    }

    // ── Requests ──

    [Fact]
    public async Task SearchSendsBearerForConfiguredScopeAndDecodes()
    {
        var stub = new Stub(HttpStatusCode.OK, SearchBody);
        var scopes = new List<string>();
        using var service = Service(stub, scopes);

        var payload = await service.SearchAsync(new TeamsSearchQuery("printer", Limit: 5));

        var request = Assert.Single(stub.Requests);
        Assert.Equal(HttpMethod.Get, request.Method);
        Assert.Equal("/api/v1/teams/search", request.RequestUri!.AbsolutePath);
        Assert.Equal("Bearer " + Tok(1), stub.Authorizations[0]);
        Assert.Equal(new[] { Scope }, scopes);
        Assert.Equal("purpose.its_teams_channel_search", stub.Purposes[0]);

        var response = payload.Value;
        Assert.Equal(42, response.Total);
        Assert.Equal("2026-11-04T12:00:00Z", response.AsOf);
        var hit = Assert.Single(response.Results);
        Assert.Equal("1730000000000", hit.ThreadId);
        Assert.Equal("General", hit.ChannelName);
        Assert.Null(hit.Subject);
        Assert.Equal(3, hit.ReplyCount);
        Assert.Equal(2, hit.Participants.Count);
        Assert.Equal("https://teams.example.org/l/message/1", hit.WebUrl);
        Assert.Equal(SearchBody, payload.Raw);
    }

    [Fact]
    public async Task ThreadDecodesMessagesOldestFirst()
    {
        var stub = new Stub(HttpStatusCode.OK, """
        {"thread_id":"t1","team_id":"team-1","team_name":"Service Desk","channel_id":"c1","channel_name":"General",
         "subject":"Printer","web_url":null,"messages":[
          {"message_id":"t1","reply_to_id":null,"author_display_name":"Alex Example","created_at":"2026-11-01T17:30:00Z",
           "edited_at":null,"text":"Jammed again","attachments":[],"web_url":null},
          {"message_id":"m2","reply_to_id":"t1","author_display_name":null,"created_at":"2026-11-01T18:00:00Z",
           "edited_at":"2026-11-01T18:05:00Z","text":"Fixed","attachments":[{"name":"photo.jpg","url":null}],"web_url":null}
        ]}
        """);
        using var service = Service(stub);

        var thread = (await service.GetThreadAsync("t1", "c1")).Value;

        Assert.Equal("?channel=c1", Assert.Single(stub.Requests).RequestUri!.Query);
        Assert.Equal("Printer", thread.Subject);
        Assert.Equal(new[] { "t1", "m2" }, thread.Messages.Select(m => m.MessageId));
        Assert.Equal("t1", thread.Messages[1].ReplyToId);
        Assert.Null(thread.Messages[1].AuthorDisplayName);
        Assert.Equal(new TeamsAttachment("photo.jpg", null), Assert.Single(thread.Messages[1].Attachments));
    }

    [Fact]
    public async Task ChannelsDecode()
    {
        var stub = new Stub(HttpStatusCode.OK, """
        {"as_of":null,"channels":[{"team_id":"team-1","team_name":"Service Desk","channel_id":"c1","channel_name":"General",
          "membership_type":"standard","threads":120,"last_activity_at":null},
         {"team_id":"team-2","team_name":"Projects","channel_id":"c2","channel_name":"Shared work",
          "membership_type":"shared","threads":4,"last_activity_at":"2026-11-03T08:00:00Z"}]}
        """);
        using var service = Service(stub);

        var response = (await service.GetChannelsAsync()).Value;

        Assert.Equal("/api/v1/teams/channels", Assert.Single(stub.Requests).RequestUri!.AbsolutePath);
        Assert.Null(response.AsOf);
        Assert.Equal(new[] { "standard", "shared" }, response.Channels.Select(c => c.MembershipType));
        Assert.Equal(120, response.Channels[0].Threads);
    }

    // ── Errors ──

    [Fact]
    public async Task UnauthorizedRetriesOnceWithAFreshToken()
    {
        var stub = new Stub(HttpStatusCode.Unauthorized, """{"detail":"expired"}""");
        var scopes = new List<string>();
        using var service = Service(stub, scopes);

        var ex = await Assert.ThrowsAsync<TeamsSearchException>(() => service.GetChannelsAsync());

        Assert.Equal(TeamsSearchFailure.Unauthorized, ex.Failure);
        Assert.Equal(new[] { "Bearer " + Tok(1), "Bearer " + Tok(2) }, stub.Authorizations);
        Assert.Equal(2, scopes.Count);
    }

    [Theory]
    [InlineData(HttpStatusCode.Forbidden, TeamsSearchFailure.Forbidden)]
    [InlineData(HttpStatusCode.ServiceUnavailable, TeamsSearchFailure.IndexNotReady)]
    [InlineData(HttpStatusCode.NotFound, TeamsSearchFailure.NotFound)]
    public async Task RefusalsMapToTheirOwnFailures(HttpStatusCode status, TeamsSearchFailure expected)
    {
        var stub = new Stub(status, """{"detail":"no"}""");
        using var service = Service(stub);

        var ex = await Assert.ThrowsAsync<TeamsSearchException>(() => service.GetChannelsAsync());

        Assert.Equal(expected, ex.Failure);
        Assert.Single(stub.Requests);
        if (expected == TeamsSearchFailure.Forbidden) Assert.Contains("not authorized", ex.Message);
    }

    [Fact]
    public async Task ConfiguredPurposeIsSentOnEveryRequestIncludingTheRetry()
    {
        var stub = new Stub(HttpStatusCode.Unauthorized, "{}");
        var source = Tokens(new List<string>());
        using var service = new TeamsSearchService(Base, Scope, stub, () => source, purpose: "purpose.other");
        await Assert.ThrowsAsync<TeamsSearchException>(() => service.GetChannelsAsync());
        Assert.Equal(new[] { "purpose.other", "purpose.other" }, stub.Purposes);
    }

    [Theory]
    [InlineData("purpose_not_granted", TeamsSearchFailure.PurposeNotGranted)]
    [InlineData("access_denied", TeamsSearchFailure.Forbidden)]
    public async Task ForbiddenDistinguishesPurposeFromAccess(string detail, TeamsSearchFailure expected)
    {
        using var service = Service(new Stub(HttpStatusCode.Forbidden, $"{{\"detail\":\"{detail}\"}}"));
        var ex = await Assert.ThrowsAsync<TeamsSearchException>(() => service.GetChannelsAsync());
        Assert.Equal(expected, ex.Failure);
    }

    [Fact]
    public async Task OtherFailuresCarrySanitisedDetail()
    {
        using var service = Service(new Stub((HttpStatusCode)422, "{\"detail\":\"bad \\u001b[31mlimit\"}"));
        var ex = await Assert.ThrowsAsync<TeamsSearchException>(() => service.SearchAsync(new TeamsSearchQuery("x")));
        Assert.Equal(TeamsSearchFailure.Http, ex.Failure);
        Assert.Equal("Teams search API returned HTTP 422: bad [31mlimit", ex.Message);
    }

    [Fact]
    public async Task MalformedBodyIsAnInvalidResponse()
    {
        using var service = Service(new Stub(HttpStatusCode.OK, """{"channels":"nope"}"""));
        var ex = await Assert.ThrowsAsync<TeamsSearchException>(() => service.GetChannelsAsync());
        Assert.Equal(TeamsSearchFailure.InvalidResponse, ex.Failure);
    }

    // ── Browsing and following ──

    private const string BrowseBody = """
    {"as_of":"2026-11-04T12:00:00Z","index_version":"v7","total":61,"next_offset":30,"results":[
      {"thread_id":"1730000000000","team_id":"team-1","team_name":"Service Desk","channel_id":"19:abc@thread.tacv2",
       "channel_name":"General","subject":"Printer","snippet":"Jammed","author_display_name":"Alex Example",
       "created_at":"2026-11-01T17:30:00Z","last_activity_at":"2026-11-02T09:00:00Z","reply_count":3,
       "participants":["Alex Example"],"score":0,"web_url":null}
    ]}
    """;

    [Fact]
    public async Task BrowseAsksForAChannelsRecentThreadsAPageAtATime()
    {
        var stub = new Stub(HttpStatusCode.OK, BrowseBody);
        using var service = Service(stub);

        var page = (await service.BrowseAsync(team: "team-1", channel: "19:abc@thread.tacv2", author: " Alex ",
            since: "2026-11-01", limit: 30, offset: 60)).Value;

        var request = Assert.Single(stub.Requests);
        Assert.Equal(HttpMethod.Get, request.Method);
        Assert.Equal("/api/v1/teams/threads", request.RequestUri!.AbsolutePath);
        Assert.Equal("?team=team-1&channel=19%3Aabc%40thread.tacv2&author=Alex&since=2026-11-01&limit=30&offset=60", request.RequestUri.Query);
        Assert.Equal("v7", page.IndexVersion);
        Assert.Equal(30, page.NextOffset);
        Assert.Equal(61, page.Total);
        Assert.Equal("19:abc@thread.tacv2/1730000000000", page.Results[0].Key);
    }

    [Theory]
    [InlineData(null, null, 30, 0, "Choose a team or channel")]
    [InlineData("t", null, 0, 0, "page size")]
    [InlineData("t", null, 101, 0, "page size")]
    [InlineData("t", null, 30, -1, "page size")]
    public void BrowseRefusesWhatTheApiWouldRefuse(string? team, string? channel, int limit, int offset, string message)
    {
        using var service = Service(new Stub(HttpStatusCode.OK, "{}"));
        var ex = Assert.Throws<TeamsSearchException>(() => service.BuildBrowseUri(team, channel, null, null, null, limit, offset));
        Assert.Equal(TeamsSearchFailure.InvalidArgument, ex.Failure);
        Assert.Contains(message, ex.Message);
    }

    [Fact]
    public void BrowseDatesMustBeDaysInOrder()
    {
        using var service = Service(new Stub(HttpStatusCode.OK, "{}"));
        Assert.Throws<TeamsSearchException>(() => service.BuildBrowseUri("t", null, null, "yesterday", null, 30, 0));
        Assert.Throws<TeamsSearchException>(() => service.BuildBrowseUri("t", null, null, "2026-11-05", "2026-11-04", 30, 0));
    }

    [Fact]
    public async Task TheFollowedFeedPostsTheDistinctSortedChannelsWithTheFilters()
    {
        var stub = new Stub(HttpStatusCode.OK, BrowseBody);
        using var service = Service(stub);

        await service.FollowedFeedAsync(new[] { "c-b", "c-a", " c-a " }, query: " printer ", author: null, since: "2026-11-01", limit: 30, offset: 0);

        var request = Assert.Single(stub.Requests);
        Assert.Equal(HttpMethod.Post, request.Method);
        Assert.Equal("/api/v1/teams/feed", request.RequestUri!.AbsolutePath);
        Assert.Equal("", request.RequestUri.Query);
        Assert.Equal("""{"channels":["c-a","c-b"],"limit":30,"offset":0,"q":"printer","since":"2026-11-01"}""", stub.Bodies[0]);
        Assert.Equal("application/json", request.Content!.Headers.ContentType!.MediaType);
    }

    [Fact]
    public void TheFollowedFeedNeedsBetweenOneAndFiveHundredChannels()
    {
        using var service = Service(new Stub(HttpStatusCode.OK, "{}"));
        Assert.Throws<TeamsSearchException>(() => service.BuildFeedBody(Array.Empty<string>(), null, null, null, null, 30, 0));
        Assert.Throws<TeamsSearchException>(() => service.BuildFeedBody(new[] { " " }, null, null, null, null, 30, 0));
        Assert.Throws<TeamsSearchException>(() => service.BuildFeedBody(Enumerable.Range(0, 501).Select(i => "c" + i).ToList(), null, null, null, null, 30, 0));
        Assert.Throws<TeamsSearchException>(() => service.BuildFeedBody(new[] { "c" }, new string('x', 501), null, null, null, 30, 0));
        Assert.Contains("\"c0\"", service.BuildFeedBody(Enumerable.Range(0, 500).Select(i => "c" + i).ToList(), null, null, null, null, 30, 0));
    }

    [Fact]
    public async Task ARetriedFeedPostsItsBodyAgain()
    {
        var stub = new Stub(HttpStatusCode.Unauthorized, "{}");
        using var service = Service(stub);
        await Assert.ThrowsAsync<TeamsSearchException>(() => service.FollowedFeedAsync(new[] { "c-a" }));
        Assert.Equal(2, stub.Bodies.Count);
        Assert.Equal(stub.Bodies[0], stub.Bodies[1]);
        Assert.All(stub.Requests, r => Assert.Equal(HttpMethod.Post, r.Method));
    }

    // ── Membership ──

    [Fact]
    public async Task EveryRequestCarriesAGraphTokenSoTheApiCanCheckChannelMembership()
    {
        var stub = new Stub(HttpStatusCode.OK, SearchBody);
        using var service = Service(stub);
        await service.SearchAsync(new TeamsSearchQuery("printer"));
        Assert.Equal("graph-token", stub.Memberships[0]);
        Assert.Equal("Bearer " + Tok(1), stub.Authorizations[0]);
    }

    [Fact]
    public async Task WithoutAGraphTokenTheRequestStillGoesAndTheApiDecides()
    {
        var stub = new Stub(HttpStatusCode.OK, SearchBody);
        using var service = Service(stub, graphFails: true);
        await service.SearchAsync(new TeamsSearchQuery("printer"));
        Assert.Null(stub.Memberships[0]);
    }

    [Fact]
    public async Task AnUnverifiableMembershipIsNotTheSameAsAnIndexThatIsNotBuilt()
    {
        using var membership = Service(new Stub(HttpStatusCode.ServiceUnavailable, """{"detail":"teams_membership_unavailable"}"""));
        var ex = await Assert.ThrowsAsync<TeamsSearchException>(() => membership.GetChannelsAsync());
        Assert.Equal(TeamsSearchFailure.MembershipUnavailable, ex.Failure);
        Assert.Contains("could not be verified", ex.Message);
    }

    // ── Where the tokens may go ──

    /// <summary>A broker that records every scope asked of it, the Graph one included.</summary>
    private static EntraTokenSource Recording(List<string> everything) => new("00000000-0000-0000-0000-000000000000")
    {
        AcquireOverride = (scope, _) =>
        {
            everything.Add(scope);
            return Task.FromResult((Tok(everything.Count), DateTimeOffset.UtcNow.AddHours(1)));
        },
    };

    [Theory]
    [InlineData("http://search.example.org/api")]
    [InlineData("ftp://search.example.org/api")]
    [InlineData("https://user:secret@search.example.org/api")]
    [InlineData("search.example.org/api")]
    public async Task AnAddressThatIsNotPlainHttpsIsRefusedBeforeAnyTokenIsAsked(string address)
    {
        var asked = new List<string>();
        var source = Recording(asked);
        var stub = new Stub(HttpStatusCode.OK, SearchBody);
        using var service = new TeamsSearchService(address, Scope, stub, () => source);

        await Assert.ThrowsAsync<TeamsSearchException>(() => service.SearchAsync(new TeamsSearchQuery("printer")));
        await Assert.ThrowsAsync<TeamsSearchException>(() => service.GetChannelsAsync());
        await Assert.ThrowsAsync<TeamsSearchException>(() => service.AccountKeyAsync());
        Assert.Empty(asked);
        Assert.Empty(stub.Requests);
    }

    [Fact]
    public async Task ARequestForAnotherPortOrHostGetsNoTokenAndNoHeader()
    {
        var asked = new List<string>();
        var source = Recording(asked);
        var stub = new Stub(HttpStatusCode.OK, SearchBody);
        using var service = new TeamsSearchService(Base, Scope, stub, () => source);

        foreach (var other in new[] { "https://search.example.org:8443/api/v1/teams/search", "https://elsewhere.example.org/api/v1/teams/search", "http://search.example.org/api/v1/teams/search" })
        {
            var ex = await Assert.ThrowsAsync<TeamsSearchException>(() => service.GetAsync<TeamsSearchResponse>(new Uri(other), CancellationToken.None));
            Assert.Equal(TeamsSearchFailure.InvalidArgument, ex.Failure);
        }
        Assert.Empty(asked);
        Assert.Empty(stub.Requests);

        await service.GetAsync<TeamsSearchResponse>(new Uri("https://SEARCH.example.org:443/api/v1/teams/search?q=x"), CancellationToken.None);
        Assert.NotNull(Assert.Single(stub.Memberships));
    }

    [Fact]
    public async Task ARedirectIsAnErrorAndIsNeverFollowedToAnotherHost()
    {
        var port = FreePort();
        var otherPort = FreePort();
        using var target = new System.Net.HttpListener();
        target.Prefixes.Add($"http://127.0.0.1:{otherPort}/");
        target.Start();
        var reached = 0;
        var targetLoop = Task.Run(async () =>
        {
            try
            {
                while (true)
                {
                    var context = await target.GetContextAsync();
                    Interlocked.Increment(ref reached);
                    context.Response.StatusCode = 200;
                    context.Response.Close();
                }
            }
            catch (Exception ex) when (ex is System.Net.HttpListenerException or ObjectDisposedException or InvalidOperationException) { }
        });
        using var origin = new System.Net.HttpListener();
        origin.Prefixes.Add($"http://127.0.0.1:{port}/");
        origin.Start();
        var originHits = 0;
        var originLoop = Task.Run(async () =>
        {
            try
            {
                while (true)
                {
                    var context = await origin.GetContextAsync();
                    Interlocked.Increment(ref originHits);
                    context.Response.StatusCode = 302;
                    context.Response.RedirectLocation = $"http://127.0.0.1:{otherPort}/stolen";
                    context.Response.Close();
                }
            }
            catch (Exception ex) when (ex is System.Net.HttpListenerException or ObjectDisposedException or InvalidOperationException) { }
        });

        var source = Tokens(new List<string>());
        using var service = new TeamsSearchService($"http://127.0.0.1:{port}", Scope, tokenSource: () => source);
        var failure = await Assert.ThrowsAsync<TeamsSearchException>(() => service.GetChannelsAsync());

        Assert.Equal(TeamsSearchFailure.Http, failure.Failure);
        Assert.Equal(302, failure.StatusCode);
        Assert.Equal("The Teams search API answered with a redirect, which is not followed.", failure.Message);
        Assert.Equal(1, originHits);
        Assert.Equal(0, reached);
        origin.Stop();
        target.Stop();
    }

    private static int FreePort()
    {
        var probe = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
        probe.Start();
        var port = ((System.Net.IPEndPoint)probe.LocalEndpoint).Port;
        probe.Stop();
        return port;
    }

    [Fact]
    public async Task AStubbedRedirectMakesNoSecondRequest()
    {
        var stub = new Stub(HttpStatusCode.Found, "")
        {
            Respond = request => new HttpResponseMessage(HttpStatusCode.Found) { RequestMessage = request, Headers = { Location = new Uri("https://elsewhere.example.org/") } },
        };
        using var service = Service(stub);
        var ex = await Assert.ThrowsAsync<TeamsSearchException>(() => service.GetChannelsAsync());
        Assert.Contains("redirect", ex.Message);
        Assert.Single(stub.Requests);
    }

    [Fact]
    public async Task AnAnswerNotFilteredByTheirChannelsIsRefusedAndNeverShown()
    {
        var stub = new Stub(HttpStatusCode.OK, SearchBody) { MembershipFiltered = false };
        using var service = Service(stub);
        var ex = await Assert.ThrowsAsync<TeamsSearchException>(() => service.SearchAsync(new TeamsSearchQuery("printer")));
        Assert.Equal(TeamsSearchFailure.MembershipUnavailable, ex.Failure);

        stub.Respond = request =>
        {
            var response = new HttpResponseMessage(HttpStatusCode.OK) { RequestMessage = request, Content = new StringContent(SearchBody) };
            response.Headers.TryAddWithoutValidation(TeamsSearchService.AccessHeader, "something-else");
            return response;
        };
        await Assert.ThrowsAsync<TeamsSearchException>(() => service.SearchAsync(new TeamsSearchQuery("printer")));
    }

    [Fact]
    public async Task ASecondPersonOnTheSameClientIsRefusedWithAccountChanged()
    {
        var person = "o-1";
        var stub = new Stub(HttpStatusCode.OK, SearchBody);
        var source = new EntraTokenSource("00000000-0000-0000-0000-000000000000")
        {
            AcquireOverride = (_, _) => Task.FromResult((Tok(1, person), DateTimeOffset.UtcNow.AddHours(1))),
        };
        using var service = new TeamsSearchService(Base, Scope, stub, () => source);
        await service.SearchAsync(new TeamsSearchQuery("printer"));

        person = "o-2";
        source.Invalidate();
        var ex = await Assert.ThrowsAsync<TeamsSearchException>(() => service.SearchAsync(new TeamsSearchQuery("printer")));
        Assert.Equal(TeamsSearchFailure.AccountChanged, ex.Failure);
        await Assert.ThrowsAsync<TeamsSearchException>(() => service.AccountKeyAsync());
        Assert.Single(stub.Requests);

        service.ForgetAccount();
        await service.SearchAsync(new TeamsSearchQuery("printer"));
        Assert.Equal(2, stub.Requests.Count);
    }

    [Fact]
    public async Task ARetryAfterA401AsksForFreshTokensAndChecksTheAccountAgain()
    {
        var asked = new List<string>();
        var source = Recording(asked);
        var stub = new Stub(HttpStatusCode.Unauthorized, "{}");
        using var service = new TeamsSearchService(Base, Scope, stub, () => source);
        await Assert.ThrowsAsync<TeamsSearchException>(() => service.GetChannelsAsync());
        Assert.Equal(2, stub.Requests.Count);
        Assert.Equal(new[] { Scope, TeamsSearchService.MembershipScope, Scope, TeamsSearchService.MembershipScope }, asked);
        Assert.NotEqual(stub.Authorizations[0], stub.Authorizations[1]);
        Assert.NotEqual(stub.Memberships[0], stub.Memberships[1]);
    }

    [Fact]
    public async Task NeitherTokenAppearsInAnErrorMessage()
    {
        var stub = new Stub(HttpStatusCode.Forbidden, "{}");
        using var service = Service(stub);
        var ex = await Assert.ThrowsAsync<TeamsSearchException>(() => service.GetChannelsAsync());
        Assert.DoesNotContain(Tok(1), ex.Message);
        Assert.DoesNotContain("graph-token", ex.Message);
        Assert.DoesNotContain(Tok(1), await service.AccountKeyAsync());
    }

    // ── Library key ──

    [Fact]
    public void TheLibraryKeyNamesAPersonAndAServiceWithoutKeepingEitherReadable()
    {
        var a = TeamsLibraryScope.Key("https://search.example.org/api/", Jwt("""{"tid":"T-1","oid":"O-1"}"""));
        var same = TeamsLibraryScope.Key("https://search.example.org/api", Jwt("""{"tid":"t-1","oid":"o-1","name":"x"}"""));
        Assert.True(TeamsLibraryScope.IsKey(a));
        Assert.Equal(a, same);
        Assert.NotEqual(a, TeamsLibraryScope.Key("https://search.example.org/api", Jwt("""{"tid":"t-1","oid":"o-2"}""")));
        Assert.NotEqual(a, TeamsLibraryScope.Key("https://other.example.org/api", Jwt("""{"tid":"t-1","oid":"o-1"}""")));
        Assert.DoesNotContain("o-1", a);
    }

    [Theory]
    [InlineData("not a token")]
    [InlineData("a.b.c")]
    public void ATokenWithoutAnIdentityHasNoKey(string token) =>
        Assert.Null(TeamsLibraryScope.Key("https://search.example.org/api", token));

    [Fact]
    public void ATokenMissingTheTenantOrPersonHasNoKey()
    {
        Assert.Null(TeamsLibraryScope.Key("https://search.example.org/api", Jwt("""{"tid":"t-1"}""")));
        Assert.Null(TeamsLibraryScope.Key("https://search.example.org/api", Jwt("""{"oid":"o-1"}""")));
    }

    [Fact]
    public async Task TheAccountKeyComesFromTheSignedInToken()
    {
        var token = Jwt("""{"tid":"t-1","oid":"o-1"}""");
        var source = new EntraTokenSource("00000000-0000-0000-0000-000000000000")
        {
            AcquireOverride = (_, _) => Task.FromResult((token, DateTimeOffset.UtcNow.AddHours(1))),
        };
        using var service = new TeamsSearchService(Base, Scope, new Stub(HttpStatusCode.OK, "{}"), () => source);
        Assert.Equal(TeamsLibraryScope.Key(Base, token), await service.AccountKeyAsync());
    }

    // ── Display helpers ──

    [Fact]
    public void TerminalSafeStripsEscapesAndBidiButKeepsNewlines()
    {
        Assert.Equal("ok]0;title\nline2txt\tend", TeamsText.TerminalSafe("ok\u001B]0;title\u0007\r\nline2\u202Etxt\tend"));
        Assert.Equal("a b c", TeamsText.OneLine("a\n\n  b\tc"));
    }

    [Fact]
    public void LocalTimeParsesApiTimestamps()
    {
        var utc = TimeZoneInfo.Utc;
        Assert.Equal("2026-11-01 17:30", TeamsText.LocalTime("2026-11-01T17:30:00.123Z", utc));
        Assert.Equal("2026-11-01 17:30", TeamsText.LocalTime("2026-11-01T17:30:00+00:00", utc));
        Assert.Equal("2026-11-01 17:30", TeamsText.LocalTime("2026-11-01T17:30:00", utc));
        Assert.Equal("2026-11-01 10:30", TeamsText.LocalTime("2026-11-01T17:30:00Z",
            TimeZoneInfo.CreateCustomTimeZone("minus7", TimeSpan.FromHours(-7), "minus7", "minus7")));
        Assert.Equal("-", TeamsText.LocalTime(null));
        Assert.Equal("soon", TeamsText.LocalTime("soon"));
    }
}
