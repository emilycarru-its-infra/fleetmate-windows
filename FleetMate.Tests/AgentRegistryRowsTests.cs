using System.Text;
using FleetMate.Core.Config;
using FleetMate.Core.Models.Projects;
using FleetMate.Core.Services.Agents;
using FleetMate.Core.Services.Projects;
using FleetMate.Core.Services.Terminal;
using Xunit;

namespace FleetMate.Tests;

/// <summary>
/// The agent sidebar's registry rows: what a registry file gives the sidebar,
/// the folder gate every row passes before it starts, the Development and
/// Projects scope, and the rows in the shared session list (demo lists only,
/// so nothing starts).
/// </summary>
public sealed class AgentRegistryRowsTests : IDisposable
{
    private const string Key = "example";
    private readonly string _home = Path.Combine(Path.GetTempPath(), "agent-rows-" + Guid.NewGuid().ToString("N"));

    public AgentRegistryRowsTests() => Directory.CreateDirectory(_home);

    public void Dispose() { try { Directory.Delete(_home, true); } catch (IOException) { } }

    private string Clones => Path.Combine(_home, "clones");

    private string MakeRepo(string id)
    {
        var path = Path.Combine(Clones, id.Replace('/', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(path);
        return path;
    }

    private static byte[] File(string zone = "zone-a") => Encoding.UTF8.GetBytes($$$"""
        {"schema_version": 1, "app": {"key": "{{{Key}}}", "zone": "{{{zone}}}"},
         "settings": {"cloneRoot": "~/clones"},
         "sections": [
          {"name": "Infrastructure", "repos": [
            {"id": "example-org/alpha", "name": "Alpha", "path": "/other/computer/alpha", "provider": "github", "remote": "example-org/alpha",
             "surfaces": {"agents": true, "development": true, "projects": false}},
            {"id": "example-org/absent", "name": "Absent", "path": "/other/computer/absent", "provider": "github", "remote": "example-org/absent"},
            {"id": "example-org/hidden", "name": "Hidden", "provider": "github", "remote": "example-org/hidden",
             "surfaces": {"agents": false, "development": true, "projects": true}}
          ]},
          {"name": "Pipelines", "repos": [
            {"id": "example-project/beta", "name": "Beta", "provider": "azure-devops", "remote": "example-project/beta",
             "surfaces": {"development": false, "projects": true}}
          ]}
         ]}
        """);

    private AgentRegistrySnapshot Snapshot(byte[]? current, byte[]? lastGood = null) =>
        AgentRegistrySnapshot.From(AgentRepoRegistry.Resolve(current, lastGood, Key, _home));

    // ── What the sidebar shows ───────────────────────────────────────────

    [Fact]
    public void RowsKeepTheFilesSectionsNamesAndOrder_AndAMissingFolderIsUnavailable()
    {
        var alpha = MakeRepo("example-org/alpha");
        MakeRepo("example-project/beta");
        var snapshot = Snapshot(File());
        Assert.Null(snapshot.Problem);
        Assert.Equal(new[] { "Infrastructure", "Pipelines" }, snapshot.Sections);
        Assert.Equal(new[] { "Alpha", "Absent", "Beta" }, snapshot.Rows.Select(r => r.Name));
        var first = snapshot.Rows[0];
        Assert.Equal(alpha, first.Folder);
        Assert.Equal("GitHub · example-org", first.Account);
        Assert.True(first.IsAvailable);
        var absent = snapshot.Rows[1];
        Assert.False(absent.IsAvailable);
        Assert.Contains("not on this computer", absent.Unavailable);
        Assert.Equal(Path.Combine(Clones, "example-org", "absent"), absent.Folder);
        Assert.DoesNotContain(snapshot.Rows, r => r.Folder.StartsWith("/other", StringComparison.Ordinal));
        Assert.Equal("Azure DevOps · example-project", snapshot.Rows[2].Account);
    }

    [Fact]
    public void NoFileMeansNoRowsAndNoProblem()
    {
        var snapshot = Snapshot(null);
        Assert.Empty(snapshot.Rows);
        Assert.Null(snapshot.Banner);
        Assert.Null(snapshot.List);
    }

    [Fact]
    public void ABadFileShowsABannerAndKeepsTheLastGoodRows()
    {
        MakeRepo("example-org/alpha");
        var snapshot = Snapshot(Encoding.UTF8.GetBytes("{ not json"), File());
        Assert.NotNull(snapshot.Problem);
        Assert.Equal(3, snapshot.Rows.Count);
        Assert.Contains("last list", snapshot.Banner);

        var none = Snapshot(Encoding.UTF8.GetBytes("""{"schema_version": 9}"""));
        Assert.Empty(none.Rows);
        Assert.Contains("schema 9", none.Banner);
    }

    [Fact]
    public void TheReaderKeepsTheLastGoodListWhenTheFileGoesBad()
    {
        MakeRepo("example-org/alpha");
        var folder = Path.Combine(_home, ".config", "agent-apps", "repos");
        Directory.CreateDirectory(folder);
        var path = Path.Combine(folder, "example.json");
        System.IO.File.WriteAllBytes(path, File());
        var reader = new AgentRepoRegistryReader(Key, directory: folder, home: _home);
        Assert.Equal(3, AgentRegistrySnapshot.From(reader.Refresh()).Rows.Count);
        System.IO.File.WriteAllText(path, """{"schema_version": 1, "app": {"key": "example"}, "sections": [""");
        var bad = AgentRegistrySnapshot.From(reader.Refresh());
        Assert.Equal(3, bad.Rows.Count);
        Assert.NotNull(bad.Banner);
    }

    [Theory]
    [InlineData("owner/name", "owner", "name")]
    [InlineData("https://example.invalid/owner/name.git", "owner", "name")]
    [InlineData("git@example.invalid:owner/name.git", "owner", "name")]
    [InlineData("https://example.invalid/org/project/_git/repo", "project", "repo")]
    [InlineData("single", "single", null)]
    [InlineData("", null, null)]
    public void RemotesSplitIntoContainerAndRepository(string remote, string? container, string? repository) =>
        Assert.Equal((container, repository), RegistrySurfaceScope.Split(remote));

    // ── The folder gate ──────────────────────────────────────────────────

    [Fact]
    public void TheGateFailsClosedWithAPlainReason()
    {
        var alpha = MakeRepo("example-org/alpha");
        var list = Snapshot(File()).List;
        var options = new AgentFolderPolicyOptions("zone-a", Array.Empty<string>(), Array.Empty<string>());
        Assert.Null(AgentFolderGate.Refusal(list, alpha, _home, options));
        Assert.Contains("No repository list", AgentFolderGate.Refusal(null, alpha, _home, options));
        Assert.Contains("No work zone", AgentFolderGate.Refusal(list, alpha, _home, options with { WorkZone = "" }));
        Assert.Contains("not a work list", AgentFolderGate.Refusal(list, alpha, _home, options with { WorkZone = "zone-b" }));
        Assert.Contains("not on this computer", AgentFolderGate.Refusal(list, Path.Combine(Clones, "example-org", "absent"), _home, options));
        Assert.Contains("not a work folder", AgentFolderGate.Refusal(list, _home, _home, options));
        Assert.Contains("no folder", AgentFolderGate.Refusal(list, null, _home, options));
    }

    // ── Development and Projects ─────────────────────────────────────────

    [Fact]
    public void OnlyTheFocusedEditionsFollowTheRegistrysSurfaces()
    {
        var list = Snapshot(File()).List;
        Assert.Null(RegistrySurfaceScope.For(AppEdition.FleetMate, list));
        Assert.Null(RegistrySurfaceScope.For(AppEdition.InfraMate, null));
        Assert.NotNull(RegistrySurfaceScope.For(AppEdition.InfraMate, list));
        Assert.NotNull(RegistrySurfaceScope.For(AppEdition.ArchMate, list));
    }

    [Fact]
    public void DevelopmentAndProjectsListWhatTheRegistryMarksForThem()
    {
        var scope = new RegistrySurfaceScope(Snapshot(File()).List!.Surfaces);
        Assert.True(scope.ShowsInDevelopment(PullRequestSource.GitHub, "Example-Org", "alpha"));
        Assert.True(scope.ShowsInDevelopment(PullRequestSource.GitHub, "example-org", "hidden"), "hidden from agents only");
        Assert.False(scope.ShowsInDevelopment(PullRequestSource.AzureDevOps, "example-project", "beta"));
        Assert.False(scope.ShowsInDevelopment(PullRequestSource.GitHub, "elsewhere", "alpha"));
        Assert.True(scope.ShowsInDevelopment(PullRequestSource.GitHub, "example-org", null), "a run with no repository counts by its container");
        Assert.False(scope.ShowsInProjects(PullRequestSource.GitHub, "example-org", "alpha"));
        Assert.True(scope.ShowsInProjects(PullRequestSource.AzureDevOps, "example-project"));

        var queue = new PullRequestQueue
        {
            PullRequests =
            {
                new UnifiedPullRequest { Number = 1, Source = PullRequestSource.GitHub, Container = "example-org", Repository = "alpha" },
                new UnifiedPullRequest { Number = 2, Source = PullRequestSource.AzureDevOps, Container = "example-project", Repository = "beta" },
            },
        };
        queue.ViewerNames.Add("viewer");
        var scoped = scope.Filter(queue);
        Assert.Equal(new[] { 1 }, scoped.PullRequests.Select(p => p.Number));
        Assert.Contains("viewer", scoped.ViewerNames);

        var issues = scope.Filter(new List<GitHubIssueSummary>
        {
            new() { Number = 1, Repository = "example-org/hidden" },
            new() { Number = 2, Repository = "example-org/alpha" },
        });
        Assert.Equal(new[] { 1 }, issues.Select(i => i.Number));
        var items = scope.Filter(new List<WorkItem>
        {
            new() { Id = 1, Fields = new WorkItemFields { TeamProject = "Example-Project" } },
            new() { Id = 2, Fields = new WorkItemFields { TeamProject = "Other" } },
        });
        Assert.Equal(new[] { 1 }, items.Select(i => i.Id));
    }

    // ── Rows in the session list ─────────────────────────────────────────

    private static TerminalSessionList DemoList(TerminalSettings? settings = null) =>
        new(() => settings ?? new TerminalSettings(), agent: null, post: a => a(), defer: a => a(), isDark: () => true);

    [Fact]
    public void RegistryRowsJoinTheListAsWaitingRowsNamedByTheRegistry()
    {
        var list = DemoList();
        list.ApplyRegistry(AgentRegistryDemo.Snapshot());
        var rows = list.Sessions.Where(s => s.IsRegistryRow).ToList();
        Assert.Equal(new[] { "DEMO-infra", "DEMO-runbooks", "DEMO-pipelines", "DEMO-archive" }, rows.Select(r => r.DisplayName));
        Assert.Contains("Infrastructure", list.Sections);
        Assert.Contains("Pipelines", list.Sections);
        Assert.All(rows, r => Assert.False(r.IsStarted));
        Assert.All(rows, r => Assert.True(r.ChecksFolder));
        Assert.Equal("GitHub · example-org", rows[0].Account);

        list.Rename(rows[0], "Something else");
        Assert.Equal("DEMO-infra", rows[0].DisplayName);

        // Applying again changes nothing; no row is added twice.
        list.ApplyRegistry(AgentRegistryDemo.Snapshot());
        Assert.Equal(4, list.Sessions.Count(s => s.IsRegistryRow));
    }

    [Fact]
    public void AnUnavailableRowNeverStartsAndSaysWhy()
    {
        var list = DemoList();
        list.FolderRefusal = _ => null;
        list.ApplyRegistry(AgentRegistryDemo.Snapshot());
        var archive = list.Sessions.Single(s => s.DisplayName == "DEMO-archive");
        string? refused = null;
        list.StartRefused += (_, reason) => refused = reason;
        list.SetVisible(true);
        list.Activate(archive, takeFocus: false);
        Assert.False(archive.IsStarted);
        Assert.Contains("not on this computer", refused);
        var state = list.RowState(archive);
        Assert.Equal("Unavailable", state.Status);
        Assert.True(state.StatusVisible);
        Assert.True(state.Dimmed);
        Assert.Contains("not on this computer", state.ToolTip);
    }

    [Fact]
    public void ARowStartsOnlyWhenThePolicyAllowsItsFolder()
    {
        var list = DemoList();
        list.ApplyRegistry(AgentRegistryDemo.Snapshot());
        var infra = list.Sessions.Single(s => s.DisplayName == "DEMO-infra");
        list.SetVisible(true);

        // No policy at all: refused.
        list.Activate(infra, takeFocus: false);
        Assert.False(infra.IsStarted);
        Assert.Equal(TerminalSessionList.NoPolicy, infra.Refusal);

        list.FolderRefusal = _ => "Not a work folder.";
        list.Activate(infra, takeFocus: false);
        Assert.False(infra.IsStarted);
        Assert.Equal("Not started", list.RowState(infra).Status);

        list.FolderRefusal = _ => null;
        list.Activate(infra, takeFocus: false);
        Assert.True(infra.IsStarted);
        Assert.Null(infra.Refusal);
    }

    [Fact]
    public void ASessionInsideARegistryFolderOrAnExtraFolderIsChecked_OthersAreNot()
    {
        var settings = new TerminalSettings { ExtraFolders = { @"C:\Users\demo\Notes" } };
        var list = DemoList(settings);
        list.ApplyRegistry(AgentRegistryDemo.Snapshot());
        Assert.True(list.IsGuarded(AgentRegistryDemo.Root + @"\example-org\DEMO-infra\src"));
        Assert.False(list.IsGuarded(AgentRegistryDemo.Root + @"\example-org\DEMO-infra-copy"));
        Assert.False(list.IsGuarded(@"C:\Users\demo\Notes"), "demo mode offers its own extra folders");
        Assert.True(list.IsGuarded(AgentRegistryDemo.ExtraFolders[0]));

        // The person's own sessions start as they always have.
        list.FolderRefusal = _ => "refused";
        list.OpenDefaultSession(takeFocus: false);
        Assert.True(list.Sessions[^1].IsStarted);

        list.OpenInFolder(AgentRegistryDemo.ExtraFolders[0]);
        Assert.False(list.Sessions[^1].IsStarted);
        Assert.Equal("refused", list.Sessions[^1].Refusal);
    }

    [Fact]
    public void ARemovedRowComesBackOnRescan_AndARowLeavingTheRegistryGoes()
    {
        var list = DemoList();
        list.ApplyRegistry(AgentRegistryDemo.Snapshot());
        var infra = list.Sessions.Single(s => s.DisplayName == "DEMO-infra");
        Assert.Equal("Remove from List", infra.CloseTitle);
        list.Close(infra);
        list.ApplyRegistry(AgentRegistryDemo.Snapshot());
        Assert.DoesNotContain(list.Sessions, s => s.DisplayName == "DEMO-infra");
        list.ApplyRegistry(AgentRegistryDemo.Snapshot(), rescan: true);
        Assert.Contains(list.Sessions, s => s.DisplayName == "DEMO-infra");

        list.ApplyRegistry(AgentRegistrySnapshot.None);
        Assert.DoesNotContain(list.Sessions, s => s.IsRegistryRow);
    }

    [Fact]
    public void TheDemoProblemKeepsItsRowsAndExplains()
    {
        var snapshot = AgentRegistryDemo.Snapshot(problem: true);
        Assert.Equal(4, snapshot.Rows.Count);
        Assert.Contains("schema 2", snapshot.Banner);
        Assert.Null(AgentRegistryDemo.Snapshot().Banner);
        Assert.Single(AgentRegistryDemo.Snapshot().Rows, r => !r.IsAvailable);
    }
}
