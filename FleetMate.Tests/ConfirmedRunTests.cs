using FleetMate.Core.Config;
using FleetMate.Core.Manage;
using FleetMate.Core.Models;
using FleetMate.Core.Models.Manage;
using FleetMate.Core.Services.Manage;
using Xunit;

namespace FleetMate.Tests;

/// <summary>
/// The confirmation before a command runs: what it shows is built from the
/// value that is sent, and the machines it lists are the machines that run.
/// </summary>
public class ConfirmedRunTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "fleetmate-confirm-" + Guid.NewGuid().ToString("N"));

    private const string Roster =
        "serial,catalog,area,location,asset,usage,status,allocation,username,platform,fleet,hostname\n" +
        "S1,Curriculum,Studio,R101,A1,Shared,Active,Studio 01,,Windows,Studio Lab,LAB-01\n" +
        "S2,Curriculum,Studio,R101,A2,Shared,Active,Studio 02,,Windows,Studio Lab,LAB-02\n";

    public ConfirmedRunTests()
    {
        Directory.CreateDirectory(_root);
        File.WriteAllText(Path.Combine(_root, "computers.csv"), Roster);
    }

    public void Dispose()
    {
        if (Directory.Exists(_root)) Directory.Delete(_root, recursive: true);
    }

    private sealed class FakeProbe : IReachabilityProbe
    {
        public Dictionary<string, string> Dns { get; } = new(StringComparer.OrdinalIgnoreCase);
        public HashSet<string> Open { get; } = new();
        public Task<string?> ResolveAsync(string hostname, CancellationToken ct) => Task.FromResult(Dns.TryGetValue(hostname, out var ip) ? ip : null);
        public Task<bool> IsTcpOpenAsync(string ip, int port, CancellationToken ct) => Task.FromResult(Open.Contains(ip));
    }

    private sealed class FakeRunner : IRemoteRunner
    {
        public List<(string Ip, string Script)> Sent { get; } = new();

        public Task<SecureShellResult> RunAsync(string ip, string command, Action<string>? onChunk, CancellationToken ct, string? username = null, string? deviceName = null)
        {
            var script = command.StartsWith(RemoteScriptEncoder.Prefix) ? RemoteScriptEncoder.Decode(command[RemoteScriptEncoder.Prefix.Length..]) : command;
            // The scan's own read-only probe is not a run. Compared without line endings: a Windows checkout has CRLF in the constant.
            if (script.ReplaceLineEndings("\n") != MachineProbe.ProbeScript.ReplaceLineEndings("\n")) lock (Sent) Sent.Add((ip, script));
            return Task.FromResult(new SecureShellResult { Host = ip, Connected = true, ExitCode = 0, Stdout = "ok", Outcome = SecureShellOutcome.Success });
        }
    }

    private async Task<(ManageViewModel vm, FakeRunner runner, FakeProbe probe)> BuildAsync()
    {
        var config = new ManageConfig { RosterPath = Path.Combine(_root, "computers.csv"), CommandsPath = Path.Combine(_root, "commands.yaml") };
        var probe = new FakeProbe();
        probe.Dns["LAB-01"] = "10.0.0.1"; probe.Dns["LAB-02"] = "10.0.0.2";
        probe.Open.Add("10.0.0.1"); probe.Open.Add("10.0.0.2");
        var runner = new FakeRunner();
        var vm = new ManageViewModel(config, new ManageStateStore(Path.Combine(_root, "state")), null, probe, runner);
        vm.LoadRoster();
        await vm.SelectRoomAsync(vm.Roster.Labs[0]);
        vm.SelectAll();
        return (vm, runner, probe);
    }

    [Fact]
    public async Task TheMachinesListedAreTheMachinesThatRun()
    {
        var (vm, runner, _) = await BuildAsync();
        var run = ConfirmedRun.Typed("Hostname", "hostname", CommandTrustLevel.Caution, ConfirmedRun.TargetsOf(vm.OnlineSelectedRows));

        Assert.Equal(new[] { "LAB-01  10.0.0.1", "LAB-02  10.0.0.2" }, run.TargetLines);
        Assert.Equal("2 machines, addresses from the last scan", run.TargetsHeading);
        Assert.Equal("Run on 2 machines", run.RunButton);

        Assert.Null(await vm.RunConfirmedAsync(run));

        Assert.Equal(new[] { "10.0.0.1", "10.0.0.2" }, runner.Sent.Select(s => s.Ip).OrderBy(i => i));
        Assert.All(runner.Sent, s => Assert.Equal(run.Script, s.Script));
    }

    [Fact]
    public async Task AMachineThatChangedAddressStopsTheWholeRun()
    {
        var (vm, runner, _) = await BuildAsync();
        var targets = ConfirmedRun.TargetsOf(vm.OnlineSelectedRows).ToList();
        targets[1] = targets[1] with { Address = "10.0.0.99" };
        var run = ConfirmedRun.Typed("Hostname", "hostname", CommandTrustLevel.Safe, targets);

        var refusal = await vm.RunConfirmedAsync(run);

        Assert.NotNull(refusal);
        Assert.Contains("Nothing was started", refusal);
        Assert.Empty(runner.Sent);
        Assert.Empty(vm.Results);
    }

    [Fact]
    public async Task AMachineThatWentOfflineStopsTheWholeRun()
    {
        var (vm, runner, probe) = await BuildAsync();
        var run = ConfirmedRun.Typed("Hostname", "hostname", CommandTrustLevel.Safe, ConfirmedRun.TargetsOf(vm.OnlineSelectedRows));
        probe.Open.Clear();
        await vm.SelectRoomAsync(vm.Roster.Labs[0]);

        Assert.NotNull(await vm.RunConfirmedAsync(run));
        Assert.Empty(runner.Sent);
    }

    [Fact]
    public async Task NoTargetsAndEmptyTextAreRefused()
    {
        var (vm, runner, _) = await BuildAsync();
        var targets = ConfirmedRun.TargetsOf(vm.OnlineSelectedRows);

        Assert.NotNull(await vm.RunConfirmedAsync(ConfirmedRun.Typed("x", "hostname", CommandTrustLevel.Safe, Array.Empty<ConfirmedTarget>())));
        Assert.NotNull(await vm.RunConfirmedAsync(ConfirmedRun.Typed("x", "  ", CommandTrustLevel.Safe, targets)));
        Assert.Empty(runner.Sent);
    }

    [Fact]
    public void WhatIsShownIsExactlyWhatIsSent()
    {
        const string text = "Get-Service sshd\nRestart-Service sshd";
        var run = ConfirmedRun.Typed("Restart", text, CommandTrustLevel.Caution, Array.Empty<ConfirmedTarget>());

        Assert.Equal(text, run.Script);
        Assert.Equal(text, run.DisplayScript);
        Assert.Equal(new[] { "Get-Service sshd", "Restart-Service sshd" }, run.ScriptLines);
        Assert.Equal("The command: 2 lines, 37 characters", run.ScriptHeading);
    }

    [Fact]
    public void AHiddenValueIsSentButShownAsTheMark()
    {
        var run = ConfirmedRun.Filled("Create user", new[] { new ScriptPart("net user a "), new ScriptPart("'hunter2'", Hidden: true), new ScriptPart(" /add") },
            "net user <U> <PASSWORD> /add", CommandTrustLevel.Caution, Array.Empty<ConfirmedTarget>());

        Assert.Equal("net user a 'hunter2' /add", run.Script);
        Assert.Equal("net user a " + ConfirmedRun.HiddenMark + " /add", run.DisplayScript);
        Assert.DoesNotContain("hunter2", string.Join("\n", run.ScriptLines));
        Assert.Equal("net user <U> <PASSWORD> /add", run.HistoryCommand);
        Assert.Contains("hidden value", run.ScriptHeading);
    }

    [Fact]
    public void OnlyASafeTypedCommandRunsWithoutAsking()
    {
        var none = Array.Empty<ConfirmedTarget>();
        Assert.False(ConfirmedRun.Typed("x", "hostname", CommandTrustLevel.Safe, none).NeedsConfirmation);
        Assert.True(ConfirmedRun.Typed("x", "hostname", CommandTrustLevel.Caution, none).NeedsConfirmation);
        Assert.True(ConfirmedRun.Typed("x", "hostname", CommandTrustLevel.Destructive, none).NeedsConfirmation);
        Assert.True(ConfirmedRun.Filled("x", new[] { new ScriptPart("hostname") }, "hostname", CommandTrustLevel.Safe, none).NeedsConfirmation);
    }

    [Fact]
    public void CharactersThatCouldHideTextAreWrittenOut()
    {
        Assert.Equal("a\\u{D}", ConfirmationDisplay.Line("a\r"));
        Assert.Equal("a\\u{200B}b", ConfirmationDisplay.Line("a\u200Bb"));
        Assert.Equal("a\\u{202E}b", ConfirmationDisplay.Line("a\u202Eb"));
        Assert.Equal("\u2423\u2423a b\u2423", ConfirmationDisplay.Line("  a b "));
        Assert.Equal("a\u2423\u2423b", ConfirmationDisplay.Line("a  b"));
        Assert.Equal("a\tb", ConfirmationDisplay.Line("a\tb"));
    }

    [Fact]
    public void ALongScriptKeepsEveryLine()
    {
        var script = string.Join("\n", Enumerable.Range(1, 120).Select(i => $"line {i}"));
        var run = ConfirmedRun.Typed("x", script, CommandTrustLevel.Caution, Array.Empty<ConfirmedTarget>());
        Assert.Equal(120, run.ScriptLines.Count);
        Assert.Equal("line 120", run.ScriptLines[^1]);
    }

    [Fact]
    public void ALongTargetListKeepsEveryMachine()
    {
        var targets = Enumerable.Range(1, 80).Select(i => new ConfirmedTarget($"S{i}", $"DEMO-{i:D2}", $"192.0.2.{i}")).ToList();
        var run = ConfirmedRun.Typed("x", "hostname", CommandTrustLevel.Caution, targets);
        Assert.Equal(80, run.TargetLines.Count);
        Assert.Equal("DEMO-80  192.0.2.80", run.TargetLines[^1]);
        Assert.Equal("80 machines, addresses from the last scan", run.TargetsHeading);
    }

    [Fact]
    public void TheNotificationIsTheLabelAndThreeCounts()
    {
        var (title, body) = RunNotification.Text("Restart the print spooler", 12, 1, 3);
        Assert.Equal("Restart the print spooler finished", title);
        Assert.Equal("12 succeeded, 1 failed, 3 offline", body);
    }

    [Fact]
    public void TheNotificationLabelIsOneShortLine()
    {
        Assert.Equal("Command finished", RunNotification.Text("  ", 0, 0, 0).Title);
        Assert.Equal("a b finished", RunNotification.Text("a\nb", 0, 0, 0).Title);
        var capped = RunNotification.Text(new string('x', 200), 1, 0, 0).Title;
        Assert.Equal(80 + " finished".Length, capped.Length);
    }
}
