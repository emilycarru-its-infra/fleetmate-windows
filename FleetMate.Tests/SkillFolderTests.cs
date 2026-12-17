using FleetMate.Core.Knowledge;
using Xunit;

namespace FleetMate.Tests;

/// <summary>Settings › Skills: the extra folders the Skills list reads, as on macOS.</summary>
public sealed class SkillFolderTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "fleetmate-skillfolders-" + Guid.NewGuid().ToString("N"));

    public SkillFolderTests() => Directory.CreateDirectory(_root);
    public void Dispose() { try { Directory.Delete(_root, true); } catch (IOException) { } }

    private string Folder(string name)
    {
        var path = Path.Combine(_root, name);
        Directory.CreateDirectory(path);
        return path;
    }

    [Fact]
    public void AFolderIsAddedOnceUnderItsOwnName()
    {
        var a = Folder("DEMO-shared");
        var list = SkillFolderEditing.Adding(new[] { a, a + Path.DirectorySeparatorChar, a.ToUpperInvariant() }, Array.Empty<SkillFolder>());

        var only = Assert.Single(list);
        Assert.Equal("DEMO-shared", only.Source);
        Assert.Equal("DEMO-shared", only.Heading);
    }

    [Fact]
    public void ANameThatIsNotAFolderIsLeftOut()
    {
        var file = Path.Combine(_root, "notes.txt");
        File.WriteAllText(file, "x");
        Assert.Empty(SkillFolderEditing.Adding(new[] { file, Path.Combine(_root, "missing"), "", "  " }, Array.Empty<SkillFolder>()));
    }

    [Fact]
    public void RemovingAndRenaming()
    {
        var a = Folder("DEMO-a");
        var b = Folder("DEMO-b");
        var list = SkillFolderEditing.Adding(new[] { a, b }, Array.Empty<SkillFolder>());

        var renamed = SkillFolderEditing.Renaming(a, " Team setup ", list);
        Assert.Equal("Team setup", renamed[0].Heading);
        Assert.Equal("DEMO-b", renamed[1].Heading);
        Assert.Equal(new[] { b }, SkillFolderEditing.Removing(new[] { a }, renamed).Select(f => f.Path));
        Assert.Equal("DEMO-a", (renamed[0] with { Source = "  " }).Heading);
    }

    [Fact]
    public void TheListSurvivesSavingAndBadTextGivesNothing()
    {
        var list = new[] { new SkillFolder("Team setup", @"C:\DEMO\shared"), new SkillFolder("", @"C:\DEMO\other") };
        var back = SkillFolderEditing.Parse(SkillFolderEditing.Format(list));

        Assert.Equal(list, back);
        Assert.Empty(SkillFolderEditing.Parse(null));
        Assert.Empty(SkillFolderEditing.Parse("not json"));
        Assert.Empty(SkillFolderEditing.Parse("[{\"Source\":\"x\"}]"));
    }

    [Fact]
    public void AFolderIsReadLikeTheMacOne()
    {
        var root = Folder("DEMO-hub");
        Directory.CreateDirectory(Path.Combine(root, "skills", "tidy"));
        File.WriteAllText(Path.Combine(root, "skills", "tidy", "SKILL.md"), "---\nname: tidy\ndescription: Tidy things.\n---\nBody");
        File.WriteAllText(Path.Combine(root, "skills", "tidy", "run.ps1"), "x");
        Directory.CreateDirectory(Path.Combine(root, "skills", "no-skill-file"));
        Directory.CreateDirectory(Path.Combine(root, "githooks"));
        File.WriteAllText(Path.Combine(root, "githooks", "pre-push"), "# Blocks pushes to main\nexit 0");
        File.WriteAllText(Path.Combine(root, "AGENTS.shared.md"), "Shared text");
        Directory.CreateDirectory(Path.Combine(root, "scopes"));
        File.WriteAllText(Path.Combine(root, "scopes", "public.md"), "Public rules");
        File.WriteAllText(Path.Combine(root, "scopes", "README.md"), "ignored");

        var entries = SkillCatalog.LoadFolder(new SkillFolder("Team setup", root));

        Assert.Equal(new[] { "tidy", "pre-push", "Estate-wide agent standards", "public" }, entries.Select(e => e.Name));
        Assert.All(entries, e => { Assert.Equal(SkillOrigin.Folder, e.Origin); Assert.Equal("Team setup", e.Source); });
        Assert.Equal("Skills · Team setup", entries[0].Group);
        Assert.Equal(new[] { "run.ps1" }, entries[0].Files);
        Assert.Equal("Tidy things.", entries[0].Summary);
        Assert.Equal("Blocks pushes to main", entries[1].Summary);
        Assert.Equal("Folder:Team setup:Skill:skills/tidy/SKILL.md", entries[0].Id);
    }

    [Fact]
    public void AMissingFolderGivesNothingAndEachFolderIsItsOwnHeading()
    {
        Assert.Empty(SkillCatalog.LoadFolder(new SkillFolder("x", Path.Combine(_root, "gone"))));

        var a = Folder("DEMO-a");
        var b = Folder("DEMO-b");
        foreach (var f in new[] { a, b })
        {
            Directory.CreateDirectory(Path.Combine(f, "skills", "one"));
            File.WriteAllText(Path.Combine(f, "skills", "one", "SKILL.md"), "Body");
        }
        var all = SkillCatalog.LoadFolder(new SkillFolder("Second", b))
            .Concat(SkillCatalog.LoadFolder(new SkillFolder("First", a))).ToList();

        var groups = SkillCatalog.Grouped(all, null);
        Assert.Equal(new[] { "Skills · Second", "Skills · First" }, groups.Select(g => g.Group));
        Assert.NotEqual(all[0].Id, all[1].Id);
    }

    [Fact]
    public void TheStoreListsTheChosenFoldersBesideTheOthers()
    {
        var root = Folder("DEMO-hub");
        Directory.CreateDirectory(Path.Combine(root, "skills", "tidy"));
        File.WriteAllText(Path.Combine(root, "skills", "tidy", "SKILL.md"), "Body");
        var store = new SkillsStore(new FleetMate.Core.Config.FleetMateConfig(), () => Task.FromResult<string?>(null))
        {
            ExtraFolders = () => new[] { new SkillFolder("Team setup", root) },
        };

        store.ReloadLocalAsync().GetAwaiter().GetResult();

        Assert.Contains(store.Entries, e => e.Source == "Team setup" && e.Name == "tidy");
    }
}
