using System.Text;
using FleetMate.Core.Services.Repos;
using Xunit;

namespace FleetMate.Tests;

// Every repository here is a throwaway one each test creates in the temp
// folder; origin/main is a plain ref set by the test, with no remote behind it.

public sealed class RepoWorktreeTests : TempGitRepository
{
    public override async Task InitializeAsync()
    {
        await base.InitializeAsync();
        WriteIn(Copy, "tracked.txt", "one\n");
        WriteIn(Copy, ".gitignore", "*.env\nbin/\n");
        await CommitAll(Copy, "Initial");
        await Git(Copy, "update-ref", "refs/remotes/origin/main", "main");
    }

    private static async Task Git(GitWorkingCopy copy, params string[] args)
    {
        var result = await copy.GitAsync(args);
        Assert.True(result.Succeeded, result.StandardError);
    }

    private string Linked(string name) => Path.Combine(Parent, name);

    private async Task<GitWorkingCopy> AddAsync(string name, string branch, string start = "main")
    {
        await Copy.AddWorktreeAsync(Linked(name), branch, start);
        return new GitWorkingCopy(Linked(name));
    }

    // Plain file writes and git commands, so the tests run on any OS.
    private static void WriteIn(GitWorkingCopy copy, string name, string text)
    {
        var path = Path.Combine(copy.Path, name.Replace('/', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text, new UTF8Encoding(false));
    }

    private static async Task CommitAll(GitWorkingCopy copy, string message)
    {
        await Git(copy, "add", "-A");
        await Git(copy, "commit", "-q", "-m", message);
    }

    [Fact]
    public async Task Add_ListsTheWorktreeOnANewBranchWithNoUpstream()
    {
        var copy = await AddAsync("wt-a", "feature/a");
        var list = await Copy.ListWorktreesAsync();
        Assert.Equal(2, list.Count);
        Assert.Equal("feature/a", list[1].Branch);
        Assert.Null((await copy.StatusAsync()).Upstream);
    }

    [Theory]
    [InlineData("-x")]
    [InlineData("bad..name")]
    [InlineData("")]
    public async Task Add_RefusesABadBranchName(string branch) =>
        await Assert.ThrowsAsync<RepoException>(() => Copy.AddWorktreeAsync(Linked("wt-bad"), branch, "main"));

    [Fact]
    public async Task Add_RefusesARelativePathAndAnOptionAsStart()
    {
        await Assert.ThrowsAsync<RepoException>(() => Copy.AddWorktreeAsync("relative", "feature/r", "main"));
        await Assert.ThrowsAsync<RepoException>(() => Copy.AddWorktreeAsync(Linked("wt-o"), "feature/o", "--orphan"));
        Assert.False(Directory.Exists(Linked("wt-o")));
    }

    [Fact]
    public async Task Item_CountsChangesAndHowFarFromTheDefaultBranch()
    {
        var copy = await AddAsync("wt-b", "feature/b");
        WriteIn(copy, "new.txt", "x\n");
        await CommitAll(copy, "Ahead");
        WriteIn(copy, "tracked.txt", "changed\n");
        var worktree = (await Copy.ListWorktreesAsync())[1];

        var item = await WorktreesModel.ItemAsync(worktree, Copy);

        Assert.Equal(1, item.ChangedCount);
        Assert.Equal(1, item.Ahead);
        Assert.Equal(0, item.Behind);
        Assert.Equal("origin/main", item.Base);
        Assert.Equal("feature/b", item.Title);
        Assert.Equal("↑1   1 changed", item.StatusText);
    }

    [Fact]
    public async Task Removal_IsRefusedWithUncommittedWork_AndTheFolderStays()
    {
        var copy = await AddAsync("wt-c", "feature/c");
        WriteIn(copy, "tracked.txt", "edited\n");

        var check = await WorktreeRemovalCheck.InspectAsync(Linked("wt-c"), Copy, WorktreeRemovalCheck.Options.Chosen);

        Assert.False(check.IsRemovable);
        Assert.Contains(check.Keep, f => f.Reason == WorktreeRemovalCheck.Reason.Uncommitted);
        await Assert.ThrowsAsync<RepoException>(() => WorktreeRemovalCheck.RemoveAsync(check, Copy, WorktreeRemovalCheck.Options.Chosen));
        Assert.True(Directory.Exists(Linked("wt-c")));
    }

    [Fact]
    public async Task Removal_IsRefusedWithAnUnpushedCommit()
    {
        var copy = await AddAsync("wt-d", "feature/d");
        WriteIn(copy, "d.txt", "d\n");
        await CommitAll(copy, "Only here");

        var check = await WorktreeRemovalCheck.InspectAsync(Linked("wt-d"), Copy, WorktreeRemovalCheck.Options.Chosen);

        Assert.Equal(WorktreeRemovalCheck.Outcome.Review, check.Result);
        var finding = Assert.Single(check.Keep);
        Assert.Equal(WorktreeRemovalCheck.Reason.NotMerged, finding.Reason);
        Assert.Equal("1 commit not on any remote", finding.Detail);
    }

    [Fact]
    public async Task Removal_KeepsAnIgnoredFileABuildWouldNotRecreate()
    {
        var copy = await AddAsync("wt-e", "feature/e");
        WriteIn(copy, "bin/out.dll", "x");
        var clean = await WorktreeRemovalCheck.InspectAsync(Linked("wt-e"), Copy, WorktreeRemovalCheck.Options.Chosen);
        Assert.True(clean.IsRemovable, clean.Reasons);

        WriteIn(copy, "local.env", "SECRET=placeholder\n");
        var kept = await WorktreeRemovalCheck.InspectAsync(Linked("wt-e"), Copy, WorktreeRemovalCheck.Options.Chosen);
        Assert.Contains(kept.Keep, f => f.Reason == WorktreeRemovalCheck.Reason.IgnoredFiles);
    }

    [Fact]
    public async Task Removal_OfAMergedCleanWorktree_RemovesTheFolderAndKeepsTheBranch()
    {
        await AddAsync("wt-f", "feature/f");

        var check = await WorktreeRemovalCheck.InspectAsync(Linked("wt-f"), Copy, WorktreeRemovalCheck.Options.Chosen);
        Assert.True(check.IsRemovable, check.Reasons);
        await WorktreeRemovalCheck.RemoveAsync(check, Copy, WorktreeRemovalCheck.Options.Chosen);

        Assert.False(Directory.Exists(Linked("wt-f")));
        Assert.Single(await Copy.ListWorktreesAsync());
        Assert.Contains("feature/f", await Copy.LocalBranchesAsync());
    }

    [Fact]
    public async Task Removal_WithoutChoosingIt_KeepsOneUsedRecently()
    {
        await AddAsync("wt-g", "feature/g");
        var all = await WorktreeRemovalCheck.InspectAllAsync(Copy);
        var check = Assert.Single(all);
        Assert.Equal(WorktreeRemovalCheck.Outcome.Keep, check.Result);
        Assert.Equal(WorktreeRemovalCheck.Reason.RecentlyUsed, check.MainFinding?.Reason);
    }

    [Fact]
    public async Task Removal_StopsWhenTheWorktreeMovedOnSinceTheCheck()
    {
        var copy = await AddAsync("wt-h", "feature/h");
        var check = await WorktreeRemovalCheck.InspectAsync(Linked("wt-h"), Copy, WorktreeRemovalCheck.Options.Chosen);
        Assert.True(check.IsRemovable, check.Reasons);
        WriteIn(copy, "h.txt", "h\n");
        await CommitAll(copy, "Moved on");

        var refused = await Assert.ThrowsAsync<RepoException>(() => WorktreeRemovalCheck.RemoveAsync(check, Copy, WorktreeRemovalCheck.Options.Chosen));
        Assert.Contains("changed since it was checked", refused.Message);
        Assert.True(Directory.Exists(Linked("wt-h")));
    }

    [Fact]
    public async Task Removal_NeverOffersTheMainWorktree() =>
        await Assert.ThrowsAsync<RepoException>(() => WorktreeRemovalCheck.InspectAsync(Root, Copy, WorktreeRemovalCheck.Options.Chosen));

    [Fact]
    public async Task VerifiedFolder_IsOnlyAWorktreeOfThisClone()
    {
        await AddAsync("wt-i", "feature/i");
        Assert.NotNull(await Copy.VerifiedWorktreeFolderAsync(Linked("wt-i")));

        var stranger = Path.Combine(Parent, "stranger");
        Directory.CreateDirectory(stranger);
        await Git(new GitWorkingCopy(stranger), "init", "-q");
        Assert.Null(await Copy.VerifiedWorktreeFolderAsync(stranger));
        Assert.Null(await Copy.VerifiedWorktreeFolderAsync(Path.Combine(Parent, "missing")));
    }

    [Fact]
    public async Task Model_ListsWorktreesAndConfirmsOnlyARemovableOne()
    {
        var model = new WorktreesModel();
        var errors = new List<string>();
        model.OnError = (_, message) => errors.Add(message);
        model.Attach(Root);

        Assert.Null(await model.AddAsync(Linked("wt-j"), "feature/j", "main"));
        Assert.Single(model.Items);
        Assert.Equal("1", model.Summary);
        Assert.Equal("feature/j", model.Items[0].Title);

        var copy = new GitWorkingCopy(Linked("wt-j"));
        WriteIn(copy, "tracked.txt", "edited\n");
        var check = await model.RequestRemovalAsync(model.Items[0].Path);
        Assert.NotNull(check);
        Assert.False(check!.IsRemovable);

        Assert.NotNull(await model.AddAsync(Linked("wt-j"), "feature/k", "main"));
        Assert.Empty(errors);
        Assert.False(model.IsBusy);
    }
}

public class RepoSidebarOrderTests
{
    private static RepoRecord R(RepoProvider provider, string owner, string? project, string name) =>
        RepoRecordGroupTests.Record(provider, owner, project, name);

    private readonly List<RepoRecord> _records = new()
    {
        R(RepoProvider.GitHub, "acme", null, "zeta"),
        R(RepoProvider.GitHub, "acme", null, "alpha"),
        R(RepoProvider.GitHub, "other", null, "tool"),
        R(RepoProvider.AzureDevOps, "org", "Devices", "beta"),
    };

    private static readonly Dictionary<string, RepoStatus> NoStatus = new();

    [Fact]
    public void Custom_PutsSavedRepositoriesFirst_ThenTheRestByName()
    {
        var order = new RepoSidebarOrder(new[] { _records[0].Id }, Array.Empty<string>());
        Assert.Equal(new[] { "zeta", "alpha", "beta", "tool" },
            RepoSidebarOrganizer.Flat(_records, NoStatus, RepoSidebarSort.Custom, order: order).Select(r => r.Key.Name));
    }

    [Fact]
    public void Custom_OrdersProjectsAndOwnersWithinTheirHost()
    {
        var groups = RepoRecordGroup.Groups(_records);
        var other = groups.Single(g => g.Scope == "other").Id;
        var order = new RepoSidebarOrder(Array.Empty<string>(), new[] { other });
        var sections = RepoSidebarOrganizer.Sections(_records, NoStatus, RepoSidebarSort.Custom, order: order);
        Assert.Equal(new[] { "Azure DevOps", "GitHub" }, sections.Select(s => s.Title));
        Assert.Equal(new[] { "other", "acme" }, sections[1].Groups.Select(g => g.Scope));
        // Another sort leaves the saved order alone and goes by name.
        Assert.Equal(new[] { "acme", "other" },
            RepoSidebarOrganizer.Sections(_records, NoStatus, RepoSidebarSort.Name, order: order)[1].Groups.Select(g => g.Scope));
    }

    [Fact]
    public void MoveRepository_RearrangesOneRunAndKeepsEveryOtherPlace()
    {
        string[] all = { "a", "b", "c", "d", "e" };
        string[] shown = { "b", "c", "d" };
        var moved = RepoSidebarOrder.Empty.MoveRepository(all, shown, "d", RepoSidebarOrder.Target(shown, "d", -2));
        Assert.Equal(new[] { "a", "d", "b", "c", "e" }, moved.Repositories);
        Assert.Same(RepoSidebarOrder.Empty, RepoSidebarOrder.Empty.MoveRepository(all, shown, "b", 0));
    }

    [Fact]
    public void MoveGroup_ByDrop_TakesThePlaceOfTheRowDroppedOn()
    {
        string[] groups = { "gh:acme", "gh:other", "gh:third" };
        var moved = RepoSidebarOrder.Empty.MoveGroup(groups, groups, "gh:acme", 2);
        Assert.Equal(new[] { "gh:other", "gh:third", "gh:acme" }, moved.Groups);
        Assert.Empty(moved.Repositories);
    }

    [Fact]
    public void CanMove_StopsAtEitherEnd()
    {
        string[] shown = { "a", "b" };
        Assert.False(RepoSidebarOrder.CanMove(shown, "a", -1));
        Assert.True(RepoSidebarOrder.CanMove(shown, "a", 1));
        Assert.False(RepoSidebarOrder.CanMove(shown, "b", 1));
        Assert.False(RepoSidebarOrder.CanMove(shown, "x", 1));
    }
}

public sealed class RepoIconStoreTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "fleetmate-icons-" + Guid.NewGuid().ToString("N"));
    private string File => Path.Combine(_folder, "repo-icons.json");

    public void Dispose()
    {
        if (Directory.Exists(_folder)) Directory.Delete(_folder, true);
    }

    [Fact]
    public void Set_SavesPerRepository_AndNullRemoves()
    {
        var store = new RepoIconStore(File);
        store.Set("gh:example/one", new RepoIconChoice { Icon = "sf:globe", Tint = "#1C9A9A" });
        store.Set("gh:example/two", new RepoIconChoice { Icon = "sf:folder" });
        var loaded = new RepoIconStore(File).Load();
        Assert.Equal("sf:globe", loaded["gh:example/one"].Icon);
        Assert.Equal("#1C9A9A", loaded["gh:example/one"].Tint);
        Assert.Null(loaded["gh:example/two"].Tint);
        // The shape FleetMate for Mac writes.
        Assert.Contains("\"tint\": \"#1C9A9A\"", System.IO.File.ReadAllText(File));

        store.Set("gh:example/one", null);
        Assert.False(new RepoIconStore(File).Load().ContainsKey("gh:example/one"));
    }

    [Fact]
    public void Red_IsNeverKept()
    {
        var store = new RepoIconStore(File);
        var saved = store.Set("gh:example/one", new RepoIconChoice { Icon = "sf:flag", Tint = "#E02020" });
        Assert.Null(saved["gh:example/one"].Tint);
        Directory.CreateDirectory(_folder);
        System.IO.File.WriteAllText(File, "{\"x\":{\"icon\":\"sf:star\",\"tint\":\"#FF0000\"},\"y\":{\"icon\":\"sf:unknown\"}}");
        var loaded = store.Load();
        Assert.Null(loaded["x"].Tint);
        Assert.False(loaded.ContainsKey("y"));
    }

    [Fact]
    public void Palette_OffersNoRed()
    {
        Assert.All(RepoIconPalette.Colours, c => Assert.NotNull(RepoIconPalette.Colour(c.Hex)));
        Assert.True(RepoIconPalette.IsRed(0xFF, 0x00, 0x00));
        Assert.True(RepoIconPalette.IsRed(0xD0, 0x20, 0x30));
        Assert.False(RepoIconPalette.IsRed(0x80, 0x80, 0x80));
    }

    [Fact]
    public void UnknownIcon_IsRefused() =>
        Assert.Throws<RepoException>(() => new RepoIconStore(File).Set("x", new RepoIconChoice { Icon = "sf:nope" }));

    [Fact]
    public void MissingOrBrokenFile_IsNoChoices()
    {
        Assert.Empty(new RepoIconStore(File).Load());
        Directory.CreateDirectory(_folder);
        System.IO.File.WriteAllText(File, "not json");
        Assert.Empty(new RepoIconStore(File).Load());
    }
}
