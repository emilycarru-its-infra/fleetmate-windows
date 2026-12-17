using System.CommandLine;
using System.Text.Json;
using FleetMate.Commands.Projects;
using FleetMate.Commands.Tickets;
using FleetMate.Core.Models.Projects;
using FleetMate.Core.Services.Projects;
using FleetMate.Core.Services.Tickets;
using Xunit;

namespace FleetMate.Tests;

/// <summary>
/// <c>devops queries</c>, <c>devops test</c>, <c>tdx verify</c> and <c>tdx login</c>: the command lines the
/// macOS client accepts, and the text and JSON they print. Nothing here reaches a service.
/// </summary>
public class DevOpsTdxCliTests
{
    private static RootCommand Root()
    {
        var root = new RootCommand("FleetMate") { Name = "fleetmate" };
        root.AddGlobalOption(new Option<bool>(new[] { "-v", "--verbose" }, "Enable verbose output"));
        root.AddGlobalOption(new Option<bool>(new[] { "--json" }, "Output in JSON format"));
        root.AddCommand(DevOpsCommand.Create(null, null));
        root.AddCommand(TdxCommand.Create(null, null));
        return root;
    }

    [Theory]
    [InlineData("devops queries")]
    [InlineData("devops queries Mine")]
    [InlineData("devops queries 3f2a1c9e-0000-4000-8000-000000000000 --json")]
    [InlineData("devops queries --run-all -j")]
    [InlineData("devops test")]
    [InlineData("devops test --verbose")]
    [InlineData("devops test -v")]
    [InlineData("tdx login")]
    [InlineData("tdx login --refresh")]
    [InlineData("tdx verify")]
    [InlineData("tdx verify --ticket 1234 --json")]
    [InlineData("tdx verify --write 1234 --yes -j")]
    public void MacCommandLines_Parse(string line) => Assert.Empty(Root().Parse(line).Errors);

    [Theory]
    [InlineData("tdx verify --ticket abc")]
    [InlineData("tdx verify --write")]
    [InlineData("tdx login --refresh=maybe")]
    public void BadValues_AreParseErrors(string line) => Assert.NotEmpty(Root().Parse(line).Errors);

    // ── Shared queries ──────────────────────────────────────────────────

    private static readonly List<AdoSharedQuery> Queries = new()
    {
        new() { Id = "11111111-aaaa-4000-8000-000000000001", Name = "My open work", FolderPath = "", QueryType = "flat" },
        new() { Id = "22222222-aaaa-4000-8000-000000000002", Name = "Open bugs", FolderPath = "Triage", QueryType = "tree" },
        new() { Id = "33333333-aaaa-4000-8000-000000000003", Name = "Bugs", FolderPath = "Triage/Old", QueryType = "oneHop" },
    };

    [Fact]
    public void AQueryIsFoundByIdThenExactNameThenSubstring()
    {
        Assert.Equal("Open bugs", DevOpsCliText.ResolveQuery("22222222-AAAA-4000-8000-000000000002", Queries)?.Name);
        Assert.Equal("Bugs", DevOpsCliText.ResolveQuery("bugs", Queries)?.Name);
        Assert.Equal("Open bugs", DevOpsCliText.ResolveQuery("n bug", Queries)?.Name);
        Assert.Equal("My open work", DevOpsCliText.ResolveQuery("open", Queries)?.Name);
        Assert.Null(DevOpsCliText.ResolveQuery("nothing like it", Queries));
    }

    [Fact]
    public void TheQueryListIsTypeFolderAndName()
    {
        Assert.Equal("Type     Folder                     Name", DevOpsCliText.QueryListHeader());
        Assert.Equal("flat     -                          My open work", DevOpsCliText.QueryListLine(Queries[0]));
        Assert.Equal("tree     Triage                     Open bugs", DevOpsCliText.QueryListLine(Queries[1]));
    }

    [Fact]
    public void TheQueryListJsonHasTheMacKeysInOrder()
    {
        using var doc = JsonDocument.Parse(DevOpsCliText.QueryListJson(Queries));
        var first = doc.RootElement[0];
        Assert.Equal(new[] { "folder", "id", "name", "type" }, first.EnumerateObject().Select(p => p.Name));
        Assert.Equal("", first.GetProperty("folder").GetString());
        Assert.Equal("flat", first.GetProperty("type").GetString());
        Assert.Equal(3, doc.RootElement.GetArrayLength());
    }

    private static StoredQueryRun Run() => new()
    {
        QueryId = "x",
        QueryType = "tree",
        Truncated = true,
        Rows =
        {
            new StoredQueryRow { Depth = 0, Item = new WorkItem { Id = 101, Fields = new WorkItemFields { Title = "Parent", State = "Active", WorkItemType = "Epic" } } },
            new StoredQueryRow
            {
                Depth = 1,
                Item = new WorkItem
                {
                    Id = 2002,
                    Fields = new WorkItemFields { Title = "Child", State = "Closed", WorkItemType = "Task", AssignedTo = new IdentityRef { DisplayName = "Avery Quinn" } },
                },
            },
            new StoredQueryRow { Depth = 0, Item = new WorkItem { Id = 303, Fields = new WorkItemFields() } },
        },
    };

    [Fact]
    public void ARowIsColumnsThenAnIndentedTitleThenTheAssignee()
    {
        var run = Run();
        Assert.Equal("  101    Epic         Active       Parent", DevOpsCliText.RowLine(run.Rows[0]));
        Assert.Equal("  2002   Task         Closed         Child  \u2192 Avery Quinn", DevOpsCliText.RowLine(run.Rows[1]));
        Assert.Equal("  303    ?            ?            -", DevOpsCliText.RowLine(run.Rows[2]));
        Assert.Equal("Mine (tree, 3 rows)", DevOpsCliText.RunHeading(new AdoSharedQuery { Name = "Mine" }, run));
        Assert.Equal("  (truncated at 3 rows)", DevOpsCliText.TruncatedNote(run));
    }

    [Fact]
    public void TheRowsJsonHasSortedKeysAndLeavesOutWhatIsMissing()
    {
        using var doc = JsonDocument.Parse(DevOpsCliText.RowsJson(Run()));
        Assert.Equal(new[] { "depth", "id", "state", "title", "type" }, doc.RootElement[0].EnumerateObject().Select(p => p.Name));
        Assert.Equal(new[] { "assignee", "depth", "id", "state", "title", "type" }, doc.RootElement[1].EnumerateObject().Select(p => p.Name));
        Assert.Equal(new[] { "depth", "id" }, doc.RootElement[2].EnumerateObject().Select(p => p.Name));
        Assert.Equal(1, doc.RootElement[1].GetProperty("depth").GetInt32());
    }

    [Fact]
    public void RunAllShowsCountFolderAndTruncation()
    {
        var run = Run();
        Assert.Equal("  3     Open bugs [Triage] (truncated)", DevOpsCliText.RunAllLine(Queries[1], run));
        Assert.Equal("  3     My open work (truncated)", DevOpsCliText.RunAllLine(Queries[0], run));
    }

    [Theory]
    [InlineData("Active", "cyan")]
    [InlineData("in progress", "cyan")]
    [InlineData("Closed", "green")]
    [InlineData("Done", "green")]
    [InlineData("Resolved", "yellow")]
    [InlineData("New", null)]
    public void AStateHasItsColour(string state, string? color) => Assert.Equal(color, DevOpsCliText.StateColor(state));

    [Fact]
    public void ATokenExpiryIsReadFromItsClaimAndNothingElseIsExposed()
    {
        static string B64(string s) => Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes(s)).TrimEnd('=').Replace('+', '-').Replace('/', '_');
        var token = B64("{\"alg\":\"none\"}") + "." + B64("{\"exp\":1893456000,\"name\":\"Avery Quinn\"}") + ".sig";
        Assert.Equal(new DateTime(2030, 1, 1, 0, 0, 0, DateTimeKind.Utc), DevOpsSsoService.ExtractExpiryFromJwt(token));
        Assert.Null(DevOpsSsoService.ExtractExpiryFromJwt("not a token"));
        Assert.Null(DevOpsSsoService.ExtractExpiryFromJwt(B64("{}") + "." + B64("{}") + ".sig"));
    }

    // ── tdx verify ──────────────────────────────────────────────────────

    private sealed class FakeApi : ITdxVerifyApi
    {
        public int AppId => 42;
        public HashSet<TdxVerifyList> Broken { get; } = new();
        public List<string> Calls { get; } = new();
        public bool NoTickets;
        public bool NoAttachments;
        public bool EmptyDownload;
        public bool ReplyFails;

        public Task<IReadOnlyList<int>> SearchTicketIdsAsync(int max, CancellationToken ct)
        {
            Calls.Add("search");
            return Task.FromResult<IReadOnlyList<int>>(NoTickets ? Array.Empty<int>() : new[] { 7, 8 });
        }

        public Task<TdxVerifyTicket> GetTicketAsync(int id, CancellationToken ct)
        {
            Calls.Add("ticket " + id);
            var files = NoAttachments ? new List<TdxVerifyAttachment>() : new() { new(Guid.Empty, "DEMO-notes.txt") };
            return Task.FromResult(new TdxVerifyTicket(id, id == 7 ? 3 : null, files));
        }

        public Task<(int Count, int Threaded, int? FirstEntryId)> GetFeedAsync(int ticketId, CancellationToken ct) =>
            Task.FromResult((4, 1, (int?)900));

        public Task<int?> DownloadAttachmentAsync(Guid id, CancellationToken ct) => Task.FromResult<int?>(EmptyDownload ? 0 : 120);
        public Task<int> GetFeedEntryAsync(int entryId, CancellationToken ct) => Task.FromResult(entryId);

        public Task<int> CountListAsync(TdxVerifyList list, CancellationToken ct) =>
            Broken.Contains(list) ? throw new InvalidOperationException("HTTP 404") : Task.FromResult(5);

        public Task ResaveTitleAsync(int ticketId, CancellationToken ct) { Calls.Add("resave " + ticketId); return Task.CompletedTask; }

        public Task<int> AddPrivateCommentAsync(int ticketId, string text, CancellationToken ct)
        {
            Calls.Add("comment " + ticketId + " " + text);
            return Task.FromResult(900);
        }

        public Task<int> ReplyAsync(int entryId, string text, CancellationToken ct)
        {
            Calls.Add("reply " + entryId);
            return Task.FromResult(ReplyFails ? 0 : 901);
        }

        public Task DeleteReplyAsync(int entryId, int replyId, CancellationToken ct) { Calls.Add($"delete {entryId}/{replyId}"); return Task.CompletedTask; }
    }

    [Fact]
    public async Task EveryReadCheckRunsWithItsCallAndDetail()
    {
        var checks = await TdxVerification.RunReadChecksAsync(new FakeApi(), ticket: null);

        Assert.Equal(new[] { "Search tickets", "Get ticket", "Get ticket feed", "Attachments", "Get feed entry", "Statuses", "Types", "Priorities", "Forms", "Sources", "Accounts", "Groups", "Services", "People lookup" },
            checks.Select(c => c.Name));
        Assert.All(checks, c => Assert.True(c.Passed, c.Name + ": " + c.Detail));
        Assert.Equal("POST /api/42/tickets/search", checks[0].Call);
        Assert.Equal("2 returned", checks[0].Detail);
        Assert.Equal("GET /api/42/tickets/7", checks[1].Call);
        Assert.Equal("#7 parent #3", checks[1].Detail);
        Assert.Equal("4 entries, 1 threaded", checks[2].Detail);
        Assert.Equal("1 listed, downloaded DEMO-notes.txt (120 bytes)", checks[3].Detail);
        Assert.Equal("entry 900", checks[4].Detail);
        Assert.Equal("5 statuses", checks[5].Detail);
        Assert.Equal("POST /api/accounts/search", checks[10].Call);
        Assert.Equal("5 matches", checks[13].Detail);
        Assert.Equal("14/14 checks passed", TdxVerification.Summary(checks));
    }

    [Fact]
    public async Task ABrokenListFailsItsCheckAndOnlyThat()
    {
        var api = new FakeApi();
        api.Broken.Add(TdxVerifyList.Sources);
        var checks = await TdxVerification.RunReadChecksAsync(api, ticket: 8);

        var failed = Assert.Single(checks, c => !c.Passed);
        Assert.Equal("Sources", failed.Name);
        Assert.Equal("HTTP 404", failed.Detail);
        Assert.Equal("#8 no parent", checks.Single(c => c.Name == "Get ticket").Detail);
        Assert.Equal(1, TdxVerification.Failures(checks));
        Assert.Equal("13/14 checks passed", TdxVerification.Summary(checks));
    }

    [Fact]
    public async Task NoTicketMeansTheTicketChecksCannotRun()
    {
        var checks = await TdxVerification.RunReadChecksAsync(new FakeApi { NoTickets = true }, ticket: null);
        var ticket = checks.Single(c => c.Name == "Get ticket");
        Assert.False(ticket.Passed);
        Assert.Equal("no ticket available - pass --ticket <id>", ticket.Detail);
        Assert.DoesNotContain(checks, c => c.Name == "Attachments");
    }

    [Fact]
    public async Task AnAttachmentThatDownloadsEmptyFails()
    {
        var checks = await TdxVerification.RunReadChecksAsync(new FakeApi { EmptyDownload = true }, ticket: 7);
        var attachments = checks.Single(c => c.Name == "Attachments");
        Assert.False(attachments.Passed);
        Assert.Contains("returned no content", attachments.Detail);
        Assert.Equal("ticket has no attachments - pass --ticket for one that does",
            (await TdxVerification.RunReadChecksAsync(new FakeApi { NoAttachments = true }, 7)).Single(c => c.Name == "Attachments").Detail);
    }

    [Fact]
    public async Task WriteChecksStayOnTheOneTicketAndCleanUpTheirReply()
    {
        var api = new FakeApi();
        var checks = new List<TdxVerifyCheck>();

        await TdxVerification.RunWriteChecksAsync(api, 7, checks);

        Assert.Equal(new[] { "Update ticket", "Add comment", "Reply in thread", "Delete reply" }, checks.Select(c => c.Name));
        Assert.All(checks, c => Assert.True(c.Passed, c.Detail));
        Assert.Equal(new[] { "resave 7", "comment 7 " + TdxVerification.Comment, "reply 900", "delete 900/901" }, api.Calls);
        Assert.Equal("DELETE /api/feed/900/replies/901", checks[3].Call);
    }

    [Fact]
    public async Task AReplyThatReturnsNoIdStopsBeforeDeleting()
    {
        var api = new FakeApi { ReplyFails = true };
        var checks = new List<TdxVerifyCheck>();

        await TdxVerification.RunWriteChecksAsync(api, 7, checks);

        Assert.Equal(3, checks.Count);
        Assert.False(checks[2].Passed);
        Assert.DoesNotContain(api.Calls, c => c.StartsWith("delete"));
    }

    [Fact]
    public void TheVerifyJsonHasTheMacKeys()
    {
        var json = TdxVerification.ToJson(new[] { new TdxVerifyCheck("Statuses", "GET /api/42/tickets/statuses", true, "5 statuses") });
        using var doc = JsonDocument.Parse(json);
        var item = doc.RootElement[0];
        Assert.Equal(new[] { "call", "detail", "name", "passed" }, item.EnumerateObject().Select(p => p.Name));
        Assert.True(item.GetProperty("passed").GetBoolean());
    }

    [Fact]
    public void TheWriteWarningNamesTheTicketAndWhatChanges()
    {
        var text = TdxVerification.WriteWarning(1234);
        Assert.Contains("ticket #1234", text);
        Assert.Contains("re-save its title", text);
        Assert.Contains("delete that reply", text);
    }
}
