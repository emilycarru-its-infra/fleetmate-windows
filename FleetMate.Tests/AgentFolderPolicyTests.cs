using FleetMate.Core.Services.Agents;
using Xunit;

namespace FleetMate.Tests;

public sealed class AgentFolderPolicyTests : IDisposable
{
    private readonly string _home;

    public AgentFolderPolicyTests()
    {
        _home = Path.Combine(Path.GetTempPath(), "folder-policy-" + Guid.NewGuid().ToString("N"));
        foreach (var dir in new[] { "Work/Devices/Tool", "Work/Private/Keys", "Repos/org/listed", "Repos/org/hidden", "Repos/other/repo",
                                    "Personal/notes", "WorkShadow", "Repos/mixed/denied-child" })
            Directory.CreateDirectory(Path.Combine(_home, dir));
        _home = Path.GetFullPath(_home);
    }

    public void Dispose() { try { Directory.Delete(_home, true); } catch (IOException) { } }

    private string P(string relative) => Path.Combine(_home, relative.Replace('/', Path.DirectorySeparatorChar));

    private AgentFolderPolicyOptions Options(params string[] denied) =>
        new("zone-a", new[] { P("Work") }, new[] { P("Personal") }.Concat(denied).ToList());

    private AgentFolderPolicy.WorkRegistry Registry => new(
        new[] { P("Repos/org/listed"), P("Repos/mixed"), P("Personal/notes") }, new[] { P("Repos/org/hidden") });

    private bool Allows(string relative, AgentFolderPolicy.WorkRegistry? registry, AgentFolderPolicyOptions? options = null) =>
        AgentFolderPolicy.Allows(P(relative), _home, registry, options ?? Options(), foldsCase: false);

    [Fact]
    public void TheWorkRootAndListedAgentReposAreAllowed()
    {
        Assert.True(Allows("Work/Devices/Tool", Registry));
        Assert.True(Allows("Repos/org/listed", Registry));
        Assert.False(Allows("Repos/other/repo", Registry));
    }

    [Fact]
    public void ARepoHiddenFromAgentsIsDeniedAndSoIsItsParent()
    {
        Assert.False(Allows("Repos/org/hidden", Registry));
        var parent = new AgentFolderPolicy.WorkRegistry(new[] { P("Repos/org") }, new[] { P("Repos/org/hidden") });
        Assert.False(Allows("Repos/org", parent));
        Assert.True(Allows("Repos/org/listed", parent));
    }

    [Fact]
    public void WithoutAWorkZoneRegistryOnlyTheWorkRootCounts()
    {
        Assert.False(Allows("Repos/org/listed", null));
        Assert.True(Allows("Work/Devices/Tool", null));
    }

    [Fact]
    public void OnlyARegistryInTheWorkZoneCounts()
    {
        var list = new AgentRepoList(new[] { new AgentRepoEntry("a", "a", P("Repos/org/listed"), "S") }, new[] { P("Repos/org/hidden") },
            AgentRegistrySettings.Defaults, "zone-a", Array.Empty<string>());
        var work = AgentFolderPolicy.WorkRegistryFrom(list, "zone-a");
        Assert.Equal(new[] { P("Repos/org/listed") }, work!.AgentRepos);
        Assert.Equal(new[] { P("Repos/org/hidden") }, work.HiddenRepos);
        Assert.NotNull(AgentFolderPolicy.WorkRegistryFrom(list, "ZONE-A"));
        Assert.Null(AgentFolderPolicy.WorkRegistryFrom(list with { Zone = "zone-b" }, "zone-a"));
        Assert.Null(AgentFolderPolicy.WorkRegistryFrom(null, "zone-a"));
    }

    [Fact]
    public void DeniedFoldersBlockBothWays()
    {
        Assert.False(Allows("Personal/notes", Registry), "the registry cannot allow a denied folder");
        Assert.False(Allows("Repos/org/listed", Registry, Options(P("Repos/org"))));
        Assert.False(Allows("Work", Registry, Options(P("Work/Private"))), "a work root with a denied folder inside");
        Assert.True(Allows("Work/Devices/Tool", Registry, Options(P("Work/Private"))));
        Assert.False(Allows("Repos/mixed", Registry, Options(P("Repos/mixed/denied-child"))), "a registry entry above a denied folder");
        Assert.False(Allows("", Registry), "above the denied tree");
    }

    [Fact]
    public void WithoutAUsableWorkRegistryTheAppStartsNoOtherAgent()
    {
        var list = new AgentRepoList(new[] { new AgentRepoEntry("a", "a", P("Repos/org/listed"), "S") }, Array.Empty<string>(),
            AgentRegistrySettings.Defaults, "zone-a", Array.Empty<string>());
        Assert.True(AgentFolderPolicy.AllowsFrom(list, P("Work/Devices/Tool"), _home, Options()));
        Assert.True(AgentFolderPolicy.AllowsFrom(list, P("Repos/org/listed"), _home, Options()));
        Assert.False(AgentFolderPolicy.AllowsFrom(null, P("Work/Devices/Tool"), _home, Options()));
        Assert.False(AgentFolderPolicy.AllowsFrom(list with { Zone = "zone-b" }, P("Work/Devices/Tool"), _home, Options()));
    }

    [Fact]
    public void ADeniedFolderThatCannotBeResolvedDeniesEverything()
    {
        Assert.False(Allows("Work/Devices/Tool", Registry, Options("bad\0path")));
        Assert.True(Allows("Work/Devices/Tool", Registry, Options("", "  ")), "an empty setting is no folder");
    }

    [Fact]
    public void ATildeInARealFolderNameIsNotAShortName()
    {
        Directory.CreateDirectory(P("Work/notes~1"));
        Assert.True(Allows("Work/notes~1", Registry));
    }

    [Fact]
    public void WholeComponentsAndCanonicalPaths()
    {
        Assert.False(Allows("WorkShadow", Registry), "not a string prefix");
        Assert.False(Allows("Work/../Repos/other/repo", Registry));
        Assert.False(Allows("Work/Missing", Registry), "a folder that cannot be canonicalized is denied");
        Assert.False(Allows("work/devices/tool", Registry));
    }

    [Fact]
    public void FoldingCaseMatchesDifferentSpellings()
    {
        Assert.True(AgentFolderPolicy.IsWithin(new[] { "/", "Work", "Tool" }, new[] { "/", "work" }, foldsCase: true));
        Assert.False(AgentFolderPolicy.IsWithin(new[] { "/", "Work", "Tool" }, new[] { "/", "work" }, foldsCase: false));
        Assert.False(AgentFolderPolicy.IsWithin(new[] { "/", "Work" }, new[] { "/", "Work", "Tool" }, foldsCase: false));
    }

    [Fact]
    public void TildeIsTheGivenHome()
    {
        var options = new AgentFolderPolicyOptions("zone-a", new[] { "~/Work" }, new[] { "~/Personal" });
        Assert.True(AgentFolderPolicy.Allows("~/Work/Devices/Tool", _home, null, options, foldsCase: false));
        Assert.False(AgentFolderPolicy.Allows("~/Personal/notes", _home, null, options, foldsCase: false));
    }

    [Fact]
    public void LinksAreJudgedByWhereTheyLead()
    {
        try
        {
            Directory.CreateSymbolicLink(P("Repos/other/link-to-work"), P("Work/Devices/Tool"));
            Directory.CreateSymbolicLink(P("Work/link-to-personal"), P("Personal/notes"));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or PlatformNotSupportedException) { return; }
        Assert.True(Allows("Repos/other/link-to-work", Registry));
        Assert.False(Allows("Work/link-to-personal", Registry));
    }
}
