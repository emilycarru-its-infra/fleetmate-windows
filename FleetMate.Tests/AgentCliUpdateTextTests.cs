using FleetMate.Core.Config;
using FleetMate.Core.Services.Agent;
using FleetMate.Core.Services.Terminal;
using Xunit;

namespace FleetMate.Tests;

public class AgentCliUpdateTextTests
{
    private static readonly DateTimeOffset Now = new(2030, 1, 2, 12, 0, 0, TimeSpan.Zero);

    private sealed class Sink : ISettingsSink
    {
        public Dictionary<string, string> Values { get; } = new();
        public List<string> Deleted { get; } = new();
        public void Set(string name, string value) => Values[name] = value;
        public void SetList(string name, IReadOnlyList<string> values) => Values[name] = string.Join(",", values);
        public void Delete(string name) => Deleted.Add(name);
    }

    [Fact]
    public void AMissingCliSaysSoAndAnUncheckedOneShowsADash()
    {
        Assert.Equal("Not installed", AgentCliUpdateText.Version(new AgentCliStatus { Cli = AgentCli.Codex, Installed = false }));
        Assert.Equal("—", AgentCliUpdateText.Version(null));
        Assert.Equal("1.2.3", AgentCliUpdateText.Version(new AgentCliStatus { Cli = AgentCli.Claude, Installed = true, Version = "1.2.3" }));
    }

    [Fact]
    public void TheDetailJoinsTheMethodTheCheckAndTheLastNote()
    {
        var status = new AgentCliStatus
        {
            Cli = AgentCli.Claude, Installed = true, Version = "1.2.3",
            LastChecked = Now.AddMinutes(-5), Message = "Up to date",
        };

        var detail = AgentCliUpdateText.Detail(status, Now);

        Assert.Equal("checked 5 min ago · Up to date", detail);
        Assert.Equal("", AgentCliUpdateText.Detail(new AgentCliStatus { Cli = AgentCli.Codex, Installed = false }, Now));
        Assert.Equal("", AgentCliUpdateText.Detail(null, Now));
    }

    [Theory]
    [InlineData(20, "just now")]
    [InlineData(5 * 60, "5 min ago")]
    [InlineData(3 * 3600, "3 h ago")]
    public void RelativeTimesAreShort(int secondsAgo, string expected) =>
        Assert.Equal(expected, AgentCliUpdateText.Relative(Now.AddSeconds(-secondsAgo), Now));

    [Fact]
    public void TheStatusLineReadsCheckingWhileRunning()
    {
        Assert.Equal("Checking…", AgentCliUpdateText.Status(true, Now, Now));
        Assert.Equal("Last updated 5 min ago", AgentCliUpdateText.Status(false, Now.AddMinutes(-5), Now));
        Assert.Equal("", AgentCliUpdateText.Status(false, null, Now));
    }

    [Fact]
    public void OnlyAMissingCodexOffersInstallHelp()
    {
        var missing = new AgentCliStatus { Cli = AgentCli.Codex, Installed = false };

        Assert.True(AgentCliUpdateText.ShowsInstallHelp(AgentCli.Codex, missing));
        Assert.False(AgentCliUpdateText.ShowsInstallHelp(AgentCli.Claude, new AgentCliStatus { Cli = AgentCli.Claude, Installed = false }));
        Assert.False(AgentCliUpdateText.ShowsInstallHelp(AgentCli.Codex, null));
    }

    [Fact]
    public void TheSwitchIsWrittenOnlyWhenItDiffersFromWhatPolicyOrTheDefaultGives()
    {
        var terminal = new TerminalSettings();
        var sink = new Sink();

        AgentCliUpdateText.SaveKeepCurrent(terminal, on: false, sink);
        Assert.Equal("0", sink.Values["AgentKeepClisCurrent"]);
        Assert.False(terminal.KeepClisCurrent);

        AgentCliUpdateText.SaveKeepCurrent(terminal, on: true, sink);
        Assert.Contains("AgentKeepClisCurrent", sink.Deleted);
        Assert.True(terminal.KeepClisCurrent);
    }

    [Fact]
    public void AManagedOffDefaultIsKeptUntilTheOperatorTurnsItOn()
    {
        var terminal = new TerminalSettings { PolicyKeepClisCurrent = false };
        var sink = new Sink();

        AgentCliUpdateText.SaveKeepCurrent(terminal, on: false, sink);
        Assert.Contains("AgentKeepClisCurrent", sink.Deleted);
        Assert.False(terminal.KeepClisCurrent);

        AgentCliUpdateText.SaveKeepCurrent(terminal, on: true, sink);
        Assert.Equal("1", sink.Values["AgentKeepClisCurrent"]);
        Assert.True(terminal.KeepClisCurrent);
    }
}
