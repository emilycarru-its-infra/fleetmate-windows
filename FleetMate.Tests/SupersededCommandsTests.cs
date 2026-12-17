using FleetMate.Core.Manage;
using FleetMate.Core.Models.Manage;
using FleetMate.Core.Services.Manage;
using Xunit;

namespace FleetMate.Tests;

/// <summary>Saved libraries that still hold a text the bundled commands used to have are brought up to date; edits are never touched.</summary>
public sealed class SupersededCommandsTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "fleetmate-superseded-" + Guid.NewGuid().ToString("N"));

    public SupersededCommandsTests() => Directory.CreateDirectory(_root);
    public void Dispose() { try { Directory.Delete(_root, true); } catch (IOException) { } }

    [Fact]
    public void EverySupersededEntryMapsToABundledCommandThatTakesValues()
    {
        var bundled = CommandLibrary.LoadBundled();
        var superseded = CommandLibrary.LoadSuperseded();
        Assert.NotEmpty(superseded);

        foreach (var category in superseded)
            foreach (var old in category.Commands)
            {
                var now = bundled.Where(c => c.Name == category.Name).SelectMany(c => c.Commands).SingleOrDefault(c => c.Label == old.Label);
                Assert.True(now != null, $"{category.Name} / {old.Label} has no bundled command");
                Assert.NotEqual(now!.Command.TrimEnd(), old.Command.TrimEnd());
                Assert.True(PlaceholderPlan.TryParse(now.Command, out _, out var refusal), $"{old.Label}: {refusal}");
            }
    }

    [Fact]
    public void TheStrayLineOfTheOldClientIdentifierCommandIsKnown()
    {
        var old = CommandLibrary.LoadSuperseded().SelectMany(c => c.Commands).Single(c => c.Label == "Set client identifier (template)");
        Assert.StartsWith("|-", old.Command);
    }

    private static List<CommandCategory> Saved(string text, CommandTrustLevel trust = CommandTrustLevel.Caution)
    {
        var old = CommandLibrary.LoadSuperseded().First();
        return new List<CommandCategory>
        {
            new("Before", new[] { new ManagedCommand("Hostname", "hostname") }),
            new(old.Name, new[] { new ManagedCommand("Mine first", "echo 1"), new ManagedCommand(old.Commands[0].Label, text, trust) }),
        };
    }

    [Fact]
    public void AnUnchangedOldTextIsReplacedAndNothingElseMoves()
    {
        var old = CommandLibrary.LoadSuperseded().First();
        var oldCommand = old.Commands[0];
        var saved = Saved(oldCommand.Command.Replace("\n", "\r\n") + "\r\n", CommandTrustLevel.Safe);
        var id = saved[1].Commands[1].Id;

        Assert.True(CommandLibrary.UpgradeSuperseded(saved, CommandLibrary.LoadBundled(), CommandLibrary.LoadSuperseded()));

        var upgraded = saved[1].Commands[1];
        var bundled = CommandLibrary.LoadBundled().Where(c => c.Name == old.Name).SelectMany(c => c.Commands).Single(c => c.Label == oldCommand.Label);
        Assert.Equal(bundled.Command, upgraded.Command);
        Assert.Equal(CommandTrustLevel.Safe, upgraded.TrustLevel);
        Assert.Equal(id, upgraded.Id);
        Assert.Equal(new[] { "Mine first", oldCommand.Label }, saved[1].Commands.Select(c => c.Label));
        Assert.Equal("hostname", saved[0].Commands[0].Command);
    }

    [Fact]
    public void ACommandChangedEvenByACharacterIsLeftAlone()
    {
        var edited = CommandLibrary.LoadSuperseded().First().Commands[0].Command + " ";
        edited = edited.Replace("Get-", "get-");
        var saved = Saved(edited);

        Assert.False(CommandLibrary.UpgradeSuperseded(saved, CommandLibrary.LoadBundled(), CommandLibrary.LoadSuperseded()));
        Assert.Equal(edited, saved[1].Commands[1].Command);
    }

    [Fact]
    public void TheSavedFileIsUpgradedOnceAndASecondLoadChangesNothing()
    {
        var path = Path.Combine(_root, "commands.yaml");
        var bundled = CommandLibrary.LoadBundled();
        var saved = CommandLibrary.LoadBundled();
        var superseded = CommandLibrary.LoadSuperseded();
        // The library as an earlier build saved it: every superseded text in place, plus one the person edited.
        foreach (var old in superseded)
            foreach (var oldCommand in old.Commands)
                saved.Single(c => c.Name == old.Name).Commands.Single(c => c.Label == oldCommand.Label).Command = oldCommand.Command;
        var edited = superseded[0].Commands[0];
        saved.Single(c => c.Name == superseded[0].Name).Commands.Single(c => c.Label == edited.Label).Command = edited.Command + "\n# mine";
        CommandLibrary.Save(saved, path);

        var config = new FleetMate.Core.Config.ManageConfig { CommandsPath = path, RosterPath = Path.Combine(_root, "computers.csv") };
        var vm = new ManageViewModel(config, new ManageStateStore(Path.Combine(_root, "state")), null, null, null);
        vm.LoadCommandLibrary();
        var first = File.ReadAllText(path);
        vm.LoadCommandLibrary();
        var second = File.ReadAllText(path);

        Assert.Equal(first, second);
        var after = CommandLibrary.Load(path);
        foreach (var old in superseded)
            foreach (var oldCommand in old.Commands)
            {
                var text = after.Single(c => c.Name == old.Name).Commands.Single(c => c.Label == oldCommand.Label).Command;
                if (oldCommand == edited) Assert.EndsWith("# mine", text);
                else Assert.Equal(bundled.Single(c => c.Name == old.Name).Commands.Single(c => c.Label == oldCommand.Label).Command, text);
            }
    }
}

/// <summary>The relaunch Windows does when a toast is clicked is not a link.</summary>
public class NotificationActivationArgumentTests
{
    [Theory]
    [InlineData("----AppNotificationActivated:")]
    [InlineData("----AppNotificationActivated:eyJhY3Rpb24iOiJvcGVuIn0=")]
    public void TheActivationArgumentIsNotALink(string argument) =>
        Assert.Null(FleetMate.Core.Links.LinkHost.LinkFromArgs(new[] { argument }));
}
