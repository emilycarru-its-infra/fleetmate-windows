using FleetMate.Core.Services.Agents;
using Xunit;

namespace FleetMate.Tests;

public class LaneScopeTests
{
    private const string Root = "C:/Users/someone/Work";

    private static LaneScope Scope() => new(new LaneScope.Entry[]
    {
        new($"{Root}/Projects", Host: "hub"),
        new(Root, IsFolder: true, Host: "hub"),
        new($"{Root}/Apps/One"),
        new("D:/Lanes", IsFolder: true, Host: "other"),
        new("D:/Repos/App", Host: "other"),
    }, thisHost: "hub");

    [Fact]
    public void ARepositoryCountsWithItsWorktrees()
    {
        var scope = Scope();
        Assert.True(scope.Contains($"{Root}/Projects"));
        Assert.True(scope.Contains($"{Root}/Projects/", "hub"));
        Assert.True(scope.Contains($"{Root}/Projects/.worktrees/fix"));
        Assert.True(scope.Contains($"{Root}/Apps/One/.claude/worktrees/tidy"));
        Assert.False(scope.Contains($"{Root}/Projects/docs"));
        Assert.False(scope.Contains($"{Root}/Projects/.worktrees"));
    }

    [Fact]
    public void AFolderEntryCountsOnlyAsItself()
    {
        var scope = Scope();
        Assert.True(scope.Contains(Root));
        Assert.False(scope.Contains($"{Root}/Other"));
        Assert.False(scope.Contains($"{Root}/Other/.worktrees/x"));
        Assert.False(scope.Contains(null));
        Assert.False(scope.Contains(""));
    }

    [Fact]
    public void AnotherHostsFoldersCountOnlyForSessionsThere()
    {
        var scope = Scope();
        Assert.True(scope.Contains("D:/Lanes", "other"));
        Assert.False(scope.Contains("D:/Lanes/sub", "other"));
        Assert.True(scope.Contains("D:/Repos/App/.worktrees/a", "other"));
        Assert.False(scope.Contains("D:/Lanes"));
        Assert.False(scope.Contains($"{Root}/Projects", "other"));
    }

    [Fact]
    public void SlashStyleCaseAndDotsDoNotMatter()
    {
        var scope = Scope();
        Assert.True(scope.Contains(@"c:\USERS\someone\work\projects\.worktrees\fix"));
        Assert.True(scope.Contains($"{Root}/Apps/./Two/../One"));
    }

    [Fact]
    public void TildeIsTheProfileFolder()
    {
        var scope = new LaneScope(new[] { new LaneScope.Entry("~/Work/Repo") }, null, home: "C:/Users/someone");
        Assert.True(scope.Contains("C:/Users/someone/Work/Repo"));
        Assert.True(scope.Contains("~/Work/Repo/.worktrees/a", home: "C:/Users/someone"));
    }

    [Fact]
    public void ScopeFromRegistryEntries()
    {
        var scope = LaneScope.From(new[]
        {
            new AgentRepoEntry("a", "a", "C:/w/a", "S", Kind: "repo"),
            new AgentRepoEntry("f", "f", "C:/w/f", "S", Kind: "folder"),
        }, thisHost: null);
        Assert.True(scope.Contains("C:/w/a/.worktrees/x"));
        Assert.True(scope.Contains("C:/w/f"));
        Assert.False(scope.Contains("C:/w/f/.worktrees/x"));
    }
}
