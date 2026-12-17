using System.Text;
using FleetMate.Core.Config;
using FleetMate.Core.Services.Agents;
using Xunit;

namespace FleetMate.Tests;

public sealed class AgentRepoRegistryTests : IDisposable
{
    private const string Key = "example";
    private readonly string _home = Path.Combine(Path.GetTempPath(), "agent-registry-" + Guid.NewGuid().ToString("N"));

    public AgentRepoRegistryTests() => Directory.CreateDirectory(_home);

    public void Dispose() { try { Directory.Delete(_home, true); } catch (IOException) { } }

    private string Clones => Path.Combine(_home, "clones");

    private void MakeRepo(string id) => Directory.CreateDirectory(Path.Combine(Clones, id.Replace('/', Path.DirectorySeparatorChar)));

    private static byte[] Bytes(string json) => Encoding.UTF8.GetBytes(json);

    private byte[] File(int version = 1, string key = Key, bool agents = true, string cloneRoot = "~/clones", string zone = "zone-a") => Bytes($$$"""
        {"schema_version": {{{version}}}, "app": {"key": "{{{key}}}", "id": "example.app", "file_name": "Example", "display_name": "Example", "zone": "{{{zone}}}", "state": "on", "backend": "none"},
         "settings": {"scanRoots": ["/elsewhere/src"], "scanDepth": 3, "skipDirectories": ["node_modules"], "cloneRoot": "{{{cloneRoot}}}",
                      "gitHubOwners": ["owner-a"], "protectedBranches": ["main"], "concurrency": 2},
         "sections": [
          {"name": "One", "repos": [
            {"id": "work/alpha", "name": "alpha", "path": "/remote/computer/alpha", "remote": "https://example.invalid/alpha.git", "provider": "git", "kind": "repo", "icon": "a", "host": "hub",
             "surfaces": {"agents": true, "development": true, "projects": false}, "shared": true, "fork": true, "upstream": "https://example.invalid/up.git"},
            {"id": "work/hidden", "name": "hidden", "path": "/remote/computer/hidden", "surfaces": {"agents": {{{agents.ToString().ToLowerInvariant()}}}}},
            {"id": "work/absent", "name": "absent", "path": "/remote/computer/absent", "surfaces": {"agents": true}},
            {"id": "tools@hub", "name": "tools", "path": "/remote/computer/tools", "kind": "folder", "surfaces": {"agents": true}}
          ]},
          {"name": "Two", "repos": [
            {"id": "work/alpha", "name": "alpha again", "path": "/remote/computer/alpha", "surfaces": {"agents": true}}
          ]}
         ]}
        """);

    private AgentRepoList Decode(byte[] data) => AgentRepoRegistry.Decode(data, Key, _home);

    [Fact]
    public void Decode_ResolvesByIdUnderTheCloneRoot_KeepsExistingOnce_AndNeverUsesTheOtherComputersPath()
    {
        MakeRepo("work/alpha"); MakeRepo("work/hidden"); MakeRepo("tools");
        var list = Decode(File(agents: false));
        var alpha = Assert.Single(list.Repos, r => r.Id == "work/alpha");
        Assert.Equal(Path.Combine(Clones, "work", "alpha"), alpha.Path);
        Assert.Equal(new[] { "work/alpha", "tools@hub" }, list.Repos.Select(r => r.Id));
        Assert.Equal("One", alpha.Section);
        Assert.Equal("alpha", alpha.Name);
        Assert.True(alpha.Shared); Assert.True(alpha.Fork);
        Assert.Equal("hub", alpha.Host); Assert.Equal("git", alpha.Provider); Assert.Equal("a", alpha.Icon);
        Assert.Equal("https://example.invalid/up.git", alpha.Upstream);
        Assert.DoesNotContain(list.Repos, r => r.Path.StartsWith("/remote"));
        var tools = list.Repos.Single(r => r.IsFolder);
        Assert.Equal(Path.Combine(Clones, "tools"), tools.Path);
    }

    [Fact]
    public void Decode_ReadsSettingsAndZone()
    {
        var list = Decode(File());
        Assert.Equal("zone-a", list.Zone);
        Assert.Equal(3, list.Settings.ScanDepth);
        Assert.Equal(new[] { "node_modules" }, list.Settings.SkipDirectories);
        Assert.Equal(new[] { "owner-a" }, list.Settings.GitHubOwners);
        Assert.Equal(new[] { "main" }, list.Settings.ProtectedBranches);
        Assert.Equal(2, list.Settings.Concurrency);
        Assert.Equal(Clones, list.Settings.CloneRoot);
    }

    [Fact]
    public void Decode_HiddenRepositoriesGiveNoRowButTheirPathIsDenied()
    {
        MakeRepo("work/alpha");
        var list = Decode(File(agents: false));
        Assert.DoesNotContain(list.Repos, r => r.Id == "work/hidden");
        Assert.Equal(new[] { Path.Combine(Clones, "work", "hidden") }, list.HiddenPaths);
    }

    [Fact]
    public void Decode_ADuplicateIdKeepsTheFirst()
    {
        MakeRepo("work/alpha");
        Assert.Equal("alpha", Assert.Single(Decode(File()).Repos).Name);
    }

    [Theory]
    [InlineData("../outside")]
    [InlineData("work/../../outside")]
    [InlineData("/rooted")]
    [InlineData("\\rooted")]
    [InlineData("C:/drive")]
    [InlineData("C:\\drive")]
    [InlineData("c:evil")]
    [InlineData("a//b")]
    [InlineData("..")]
    [InlineData("name:stream")]
    public void ResolveUnder_RefusesAnIdThatEscapesTheRoot(string id) =>
        Assert.Null(AgentRepoRegistry.ResolveUnder(Clones, id, isFolder: false));

    [Fact]
    public void ResolveUnder_AcceptsPlainNames_AndStripsAtHostOnlyForFolders()
    {
        Assert.Equal(Path.Combine(Clones, "a", "b"), AgentRepoRegistry.ResolveUnder(Clones, "a/b", false));
        Assert.Equal(Path.Combine(Clones, "tools"), AgentRepoRegistry.ResolveUnder(Clones, "tools@hub", true));
        Assert.Null(AgentRepoRegistry.ResolveUnder(Clones, "@hub", true));
        Assert.NotNull(AgentRepoRegistry.ResolveUnder(Clones, "tools@hub", false));
    }

    [Fact]
    public void Decode_ReportsRefusedIdsAndKeepsTheRest()
    {
        MakeRepo("ok");
        var json = File().ToArray();
        var text = Encoding.UTF8.GetString(json).Replace("\"work/absent\"", "\"../escape\"").Replace("\"work/alpha\"", "\"ok\"");
        var list = Decode(Bytes(text));
        Assert.Contains("../escape", list.RefusedIds);
        Assert.Contains(list.Repos, r => r.Id == "ok");
    }

    [Fact]
    public void Decode_ExpandsTildeToTheProfileFolder()
    {
        MakeRepo("x");
        var text = Encoding.UTF8.GetString(File(cloneRoot: "~")).Replace("work/alpha", "clones/x");
        var list = Decode(Bytes(text));
        Assert.Equal(_home, list.Settings.CloneRoot);
        Assert.Contains(list.Repos, r => r.Path == Path.Combine(_home, "clones", "x"));
    }

    [Theory]
    [InlineData("")]
    [InlineData("relative/path")]
    public void Decode_RefusesAnUnusableCloneRoot(string root)
    {
        var ex = Assert.Throws<AgentRegistryException>(() => Decode(File(cloneRoot: root)));
        Assert.Equal(AgentRegistryErrorKind.UnusableCloneRoot, ex.Error.Kind);
    }

    [Fact]
    public void Decode_RefusesUnknownSchemaAnotherAppsFileAndGarbage()
    {
        Assert.Equal(AgentRegistryErrorKind.UnsupportedSchema, Assert.Throws<AgentRegistryException>(() => Decode(File(version: 2))).Error.Kind);
        var wrong = Assert.Throws<AgentRegistryException>(() => Decode(File(key: "other")));
        Assert.Equal(AgentRegistryErrorKind.WrongApp, wrong.Error.Kind);
        Assert.Equal(AgentRegistryErrorKind.Malformed, Assert.Throws<AgentRegistryException>(() => Decode(Bytes("not json"))).Error.Kind);
        Assert.Equal(AgentRegistryErrorKind.Malformed, Assert.Throws<AgentRegistryException>(() => Decode(Bytes("{}"))).Error.Kind);
    }

    [Fact]
    public void Decode_TheAppKeyMatchesWithoutRegardToCase() =>
        Assert.NotNull(AgentRepoRegistry.Decode(File(key: "Example"), Key, _home));

    [Fact]
    public void Resolve_MissingFileMeansNoRegistry()
    {
        var result = AgentRepoRegistry.Resolve(null, File(), Key, _home);
        Assert.Null(result.List); Assert.Null(result.Problem);
    }

    [Fact]
    public void Resolve_ABadFileKeepsTheLastGoodListWithAReason()
    {
        MakeRepo("work/alpha");
        var result = AgentRepoRegistry.Resolve(Bytes("not json"), File(), Key, _home);
        Assert.Equal("work/alpha", Assert.Single(result.List!.Repos).Id);
        Assert.Equal(AgentRegistryErrorKind.Malformed, result.Problem!.Kind);
        Assert.False(string.IsNullOrEmpty(result.Problem.Message));
        Assert.Null(result.GoodData);
    }

    [Fact]
    public void Resolve_ABadFileWithNoLastGoodFallsBack()
    {
        var result = AgentRepoRegistry.Resolve(File(version: 9), null, Key, _home);
        Assert.Null(result.List);
        Assert.Equal(AgentRegistryErrorKind.UnsupportedSchema, result.Problem!.Kind);
        Assert.Contains("9", result.Problem.Message);
    }

    [Fact]
    public void Resolve_AGoodFileBecomesTheLastGood()
    {
        var data = File();
        Assert.Same(data, AgentRepoRegistry.Resolve(data, null, Key, _home).GoodData);
    }

    [Fact]
    public void Locate_FindsTheFileByAppKey_AndLeavesOthersAlone()
    {
        var dir = Path.Combine(_home, ".config", "agent-apps", "repos");
        Directory.CreateDirectory(dir);
        System.IO.File.WriteAllBytes(Path.Combine(dir, "a.json"), File(key: "other"));
        System.IO.File.WriteAllBytes(Path.Combine(dir, "b.json"), Bytes("garbage"));
        System.IO.File.WriteAllBytes(Path.Combine(dir, "c.json"), File());
        Assert.Equal(Path.Combine(dir, "c.json"), AgentRepoRegistry.Locate(Key, home: _home));
        Assert.Null(AgentRepoRegistry.Locate("nobody", home: _home));
        Assert.Null(AgentRepoRegistry.Locate(Key, home: Path.Combine(_home, "nowhere")));
    }

    [Fact]
    public void Locate_AConfiguredPathWins()
    {
        var path = Path.Combine(_home, "chosen.json");
        System.IO.File.WriteAllBytes(path, File());
        Assert.Equal(path, AgentRepoRegistry.Locate(Key, path, home: _home));
        Assert.Null(AgentRepoRegistry.Locate(Key, Path.Combine(_home, "missing.json"), home: _home));
    }

    [Fact]
    public void KeyFor_IsTheEditionNameInLowerCase()
    {
        Assert.Equal("fleetmate", AgentRepoRegistry.KeyFor(AppEdition.FleetMate));
        Assert.Equal("ticketsmate", AgentRepoRegistry.KeyFor(AppEdition.TicketsMate));
    }

    [Fact]
    public void Reader_KeepsTheLastGoodListAndNeverWrites()
    {
        MakeRepo("work/alpha");
        var dir = Path.Combine(_home, "registry");
        Directory.CreateDirectory(dir);
        var file = Path.Combine(dir, "x.json");
        var reader = new AgentRepoRegistryReader(Key, directory: dir, home: _home);

        Assert.Null(reader.Refresh().List);

        System.IO.File.WriteAllBytes(file, File());
        Assert.Single(reader.Refresh().List!.Repos);

        System.IO.File.WriteAllBytes(file, File());
        System.IO.File.WriteAllText(file, "{ half written");
        // A half-written file has no readable app key, but it is the file read last: it is reported, and the last good rows stay.
        var after = reader.Refresh();
        Assert.Equal(AgentRegistryErrorKind.Malformed, after.Problem!.Kind);
        Assert.Single(after.List!.Repos);

        System.IO.File.WriteAllBytes(file, File(version: 2));
        var refused = reader.Refresh();
        Assert.Equal(AgentRegistryErrorKind.UnsupportedSchema, refused.Problem!.Kind);
        Assert.Single(refused.List!.Repos);
        Assert.Equal(new[] { "x.json" }, Directory.GetFiles(dir).Select(Path.GetFileName));
    }

    [Fact]
    public void IsShared_CountsASharedRepositoryAndItsWorktrees_AFolderOnlyAsItself()
    {
        var repos = new[]
        {
            new AgentRepoEntry("x", "x", "/w/x", "S", Shared: true, Kind: "repo"),
            new AgentRepoEntry("y", "y", "/w/y", "S", Kind: "repo"),
            new AgentRepoEntry("f", "f", "/w/f", "S", Shared: true, Kind: "folder"),
        };
        Assert.True(AgentRepoRegistry.IsShared("/w/x", repos));
        Assert.True(AgentRepoRegistry.IsShared("/w/x/", repos));
        Assert.True(AgentRepoRegistry.IsShared("/w/x/.worktrees/fix", repos));
        Assert.True(AgentRepoRegistry.IsShared("/w/x/.claude/worktrees/fix", repos));
        Assert.False(AgentRepoRegistry.IsShared("/w/x/docs", repos));
        Assert.False(AgentRepoRegistry.IsShared("/w/y", repos));
        Assert.True(AgentRepoRegistry.IsShared("/w/f", repos));
        Assert.False(AgentRepoRegistry.IsShared("/w/f/.worktrees/a", repos));
        Assert.False(AgentRepoRegistry.IsShared(null, repos));
    }

    [Fact]
    public void FolderScan_OneSectionPerConfiguredFolder()
    {
        var a = Path.Combine(_home, "src-a"); var b = Path.Combine(_home, "src-b");
        Directory.CreateDirectory(Path.Combine(a, "one", ".git"));
        Directory.CreateDirectory(Path.Combine(a, "plain", "deep", ".git"));
        Directory.CreateDirectory(Path.Combine(a, "node_modules", "dep", ".git"));
        Directory.CreateDirectory(Path.Combine(b, "two", ".git"));

        var shallow = AgentFolderScan.Scan(new[] { a, b, a, Path.Combine(_home, "missing"), "~/src-b" }, home: _home, skipDirectories: new[] { "node_modules" });
        Assert.Equal(new[] { "src-a", "src-b", "missing" }, shallow.Select(s => s.Name));
        Assert.Equal(new[] { "one" }, shallow[0].Repos.Select(r => r.Name));
        Assert.Equal(new[] { "two" }, shallow[1].Repos.Select(r => r.Name));
        Assert.Empty(shallow[2].Repos);

        var deep = AgentFolderScan.Scan(new[] { a }, depth: 2, skipDirectories: new[] { "node_modules" }, home: _home);
        Assert.Equal(new[] { "one", "plain/deep" }, deep[0].Repos.Select(r => r.Id));
    }
}
