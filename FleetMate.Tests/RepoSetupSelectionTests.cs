using FleetMate.Core.Services.Repos;
using Xunit;

namespace FleetMate.Tests;

/// <summary>The setup wizard's Repositories step, shared by both wizards. Folder and owner names are made up.</summary>
public sealed class RepoSetupSelectionTests : TempFolder
{
    private RepoManager Manager => new(new RepoRegistryStore(Path.Combine(Root, "state", "repos.json")));

    private string Clone(string name, string? config = null)
    {
        var path = FakeCheckout("code", name);
        File.WriteAllText(Path.Combine(path, ".git", "config"),
            $"[remote \"origin\"]\n\turl = https://github.com/example-org/{name}.git\n" + config);
        return path;
    }

    private async Task<RepoSetupSelection> ScannedAsync(RepoManager manager)
    {
        // Without chosen folders the step offers this PC's usual code folders; a test starts empty.
        manager.UpdateSettings(settings =>
        {
            settings.ScanRoots = new List<string>();
            settings.RootsChosen = true;
        });
        var selection = new RepoSetupSelection(manager);
        selection.Load();
        selection.AddFolders(new[] { Path.Combine(Root, "code") });
        await selection.ScanAsync();
        return selection;
    }

    [Fact]
    public async Task EveryCloneFoundStartsSelected()
    {
        Clone("one");
        Clone("two");

        var selection = await ScannedAsync(Manager);

        Assert.Equal(2, selection.Usable.Count);
        Assert.All(selection.Usable, c => Assert.True(selection.IsChosen(c)));
        Assert.False(selection.IsScanning);
    }

    [Fact]
    public async Task AnUntickedCloneIsRecordedUntrackedAndATickedOneIsTracked()
    {
        var manager = Manager;
        var keep = Clone("keep");
        var skip = Clone("skip");
        var selection = await ScannedAsync(manager);

        selection.SetChosen(skip, false);
        Assert.Null(selection.Save());

        Assert.True(manager.Resolve("keep").IsTracked);
        Assert.False(manager.Resolve("skip").IsTracked);
        Assert.True(manager.Settings().RootsChosen);
        Assert.True(selection.IsChosen(keep));
    }

    [Fact]
    public async Task ACloneThatCanRunCommandsStartsUntickedUntilChosen()
    {
        var path = Clone("risky", "[core]\n\tfsmonitor = some-program\n");
        var selection = await ScannedAsync(Manager);

        var risky = Assert.Single(selection.Usable);
        Assert.True(risky.RunsCommands);
        Assert.False(selection.IsChosen(risky));
        Assert.Contains("can run commands", selection.Detail(risky));
        Assert.Equal(1, selection.CommandCount);

        selection.SetChosen(path, true);
        Assert.True(selection.IsChosen(risky));
        selection.SetChosen(path, false);
        Assert.False(selection.IsChosen(risky));
    }

    [Fact]
    public async Task AWorkspaceProposalStartsUntickedAndIsLeftAloneWhenSaved()
    {
        var manager = Manager;
        Clone("walked");
        var deep = FakeCheckout("code", "a", "b", "c", "d", "e", "deep");
        File.WriteAllText(Path.Combine(deep, ".git", "config"), "[remote \"origin\"]\n\turl = https://github.com/example-org/deep.git\n");
        File.WriteAllText(Path.Combine(Root, "code", "team.code-workspace"), """{ "folders": [ { "path": "a/b/c/d/e/deep" } ] }""");
        var selection = await ScannedAsync(manager);

        var proposal = Assert.Single(selection.Usable, c => c.FromWorkspace);
        Assert.False(selection.IsChosen(proposal));
        Assert.Contains("from a VS Code workspace", selection.Detail(proposal));
        Assert.Null(selection.Save());

        Assert.True(manager.Resolve("walked").IsTracked);
        Assert.Throws<RepoException>(() => manager.Resolve("deep"));
    }

    [Fact]
    public async Task AStepNeverOpenedSavesNothing()
    {
        var manager = Manager;
        Clone("one");
        var selection = new RepoSetupSelection(manager);

        Assert.Null(selection.Save());

        Assert.False(manager.Settings().RootsChosen);
        await Task.CompletedTask;
    }

    [Fact]
    public async Task RemovingTheFolderEmptiesTheList()
    {
        Clone("one");
        var selection = await ScannedAsync(Manager);
        Assert.Single(selection.Usable);

        selection.RemoveFolder(selection.Roots!.Single());
        await selection.ScanAsync();

        Assert.Empty(selection.Found);
        Assert.StartsWith("No folders watched", selection.Summary());
    }

    [Fact]
    public async Task TheSummaryNamesTheFoldersTheCountAndWhatWillBeCloned()
    {
        Clone("one");
        Clone("two");
        var selection = await ScannedAsync(Manager);
        selection.SetChosen(Path.Combine(Root, "code", "two"), false);
        selection.ToClone.Add("example-org/elsewhere");

        var summary = selection.Summary();

        Assert.StartsWith("Watching ", summary);
        Assert.Contains("1 clone tracked", summary);
        Assert.EndsWith("1 to clone", summary);
    }

    [Fact]
    public async Task AFolderAddedTwiceIsListedOnce()
    {
        Clone("one");
        var selection = await ScannedAsync(Manager);

        selection.AddFolders(new[] { Path.Combine(Root, "code"), Path.Combine(Root, "code") });

        Assert.Single(selection.Roots!);
    }

    [Fact]
    public async Task ClonesWithoutAReadableOriginAreCountedAndLeftOut()
    {
        Clone("one");
        FakeCheckout("code", "no-remote");

        var selection = await ScannedAsync(Manager);

        Assert.Single(selection.Usable);
        Assert.Equal(1, selection.WithoutRemote);
    }
}
