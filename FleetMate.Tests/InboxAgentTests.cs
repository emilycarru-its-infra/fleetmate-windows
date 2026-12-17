using System.Text.Json;
using FleetMate.Core.Config;
using FleetMate.Core.Models.Tickets;
using FleetMate.Core.Services.Tickets;
using Xunit;

namespace FleetMate.Tests;

/// <summary>
/// The inbox helper and its supervisor (FleetMate.Core), shared by the WPF and
/// WinUI apps: which process is which, when the worker is started again, and
/// the worker's start-up decisions that need no network.
/// </summary>
public class InboxAgentTests
{
    // ── Which process is the helper ──────────────────────────────────────

    [Fact]
    public void EveryEditionsHelperNameIsRecognisedWhateverTheFolderOrCase()
    {
        foreach (var edition in AppEdition.All.Where(e => e.InboxHelperExecutable != null))
        {
            var name = edition.InboxHelperExecutable!;
            Assert.True(InboxAgentSupervisor.IsHelperExecutable(name));
            Assert.True(InboxAgentSupervisor.IsHelperExecutable($@"C:\Program Files\Anywhere\{name}"));
            Assert.True(InboxAgentSupervisor.IsHelperExecutable(name.ToUpperInvariant()));
        }
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("fleetmate.exe")]
    [InlineData("fleetmate-gui.exe")]
    [InlineData("FleetMate.WinUI.exe")]
    [InlineData("TicketsMate.exe")]
    [InlineData("fleetmate-inbox.exe.bak")]
    public void OtherExecutablesAreNotTheHelper(string? path)
    {
        Assert.False(InboxAgentSupervisor.IsHelperExecutable(path));
    }

    [Fact]
    public void TheHelperNamesComeFromTheEditionsAndAreDistinct()
    {
        Assert.Equal(AppEdition.Current.InboxHelperExecutable, InboxAgentSupervisor.ExecutableName);
        var names = AppEdition.All.Select(e => e.InboxHelperExecutable).OfType<string>().ToList();
        Assert.All(names, n => Assert.EndsWith(".exe", n, StringComparison.OrdinalIgnoreCase));
        Assert.Equal(names.Count, names.Distinct(StringComparer.OrdinalIgnoreCase).Count());
    }

    [Fact]
    public void TheWorkerSwitchWinsOverTheHelperName()
    {
        var helper = AppEdition.Current.InboxHelperExecutable;
        Assert.True(InboxAgentSupervisor.IsRequested(Array.Empty<string>(), helper));
        Assert.True(InboxAgentSupervisor.IsRequested(new[] { InboxAgentSupervisor.Argument }, null));
        Assert.False(InboxAgentSupervisor.IsRequested(new[] { InboxAgent.Argument }, helper));
        Assert.True(InboxAgent.IsRequested(new[] { "--INBOX-AGENT-WORKER" }));
        Assert.False(InboxAgent.IsRequested(new[] { InboxAgentSupervisor.Argument }));
    }

    // ── The supervisor's restart decisions ───────────────────────────────

    [Theory]
    [InlineData(0, 0, 60)]
    [InlineData(59, 1, 1)]
    [InlineData(60, 1, 0)]
    [InlineData(61, 0, 0)]
    [InlineData(86400, -1, 0)]
    public void ARunShorterThanTheThrottleWaitsOutTheRest(int ranSeconds, int exitCode, int waitSeconds)
    {
        Assert.Equal(TimeSpan.FromSeconds(waitSeconds), InboxAgentSupervisor.RestartDelay(TimeSpan.FromSeconds(ranSeconds), exitCode));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(100000)]
    public void AnotherRunningHelperMeansAnHourWhateverTheRunLength(int ranSeconds)
    {
        Assert.Equal(TimeSpan.FromHours(1),
            InboxAgentSupervisor.RestartDelay(TimeSpan.FromSeconds(ranSeconds), InboxAgent.AnotherRunningExitCode));
    }

    [Fact]
    public async Task AnotherRunningExitMakesTheSupervisorWaitAnHourBeforeTheNextStart()
    {
        using var cts = new CancellationTokenSource();
        var starts = 0;
        var waits = new List<TimeSpan>();
        var clock = DateTime.UtcNow;
        var supervisor = new InboxAgentSupervisor(
            _ =>
            {
                if (++starts == 2) { cts.Cancel(); throw new OperationCanceledException(cts.Token); }
                return Task.FromResult(InboxAgent.AnotherRunningExitCode);
            },
            (wait, _) => { waits.Add(wait); clock += wait; return Task.CompletedTask; },
            () => clock);

        await supervisor.RunAsync(cts.Token);

        Assert.Equal(2, starts);
        Assert.Equal(InboxAgentSupervisor.AnotherRunningWait, Assert.Single(waits));
    }

    [Fact]
    public async Task ALongRunIsRestartedAtOnce()
    {
        using var cts = new CancellationTokenSource();
        var starts = 0;
        var waits = new List<TimeSpan>();
        var clock = DateTime.UtcNow;
        var supervisor = new InboxAgentSupervisor(
            _ =>
            {
                if (++starts == 3) { cts.Cancel(); throw new OperationCanceledException(cts.Token); }
                clock += TimeSpan.FromMinutes(10);
                return Task.FromResult(0);
            },
            (wait, _) => { waits.Add(wait); return Task.CompletedTask; },
            () => clock);

        await supervisor.RunAsync(cts.Token);

        Assert.Equal(3, starts);
        Assert.Empty(waits);
    }

    [Fact]
    public async Task CancellingDuringTheWaitEndsTheSupervisorWithoutAnotherStart()
    {
        using var cts = new CancellationTokenSource();
        var starts = 0;
        var supervisor = new InboxAgentSupervisor(
            _ => { starts++; return Task.FromResult(1); },
            (_, ct) => { cts.Cancel(); ct.ThrowIfCancellationRequested(); return Task.CompletedTask; });

        await supervisor.RunAsync(cts.Token);

        Assert.Equal(1, starts);
    }

    [Fact]
    public async Task ACancelledSupervisorNeverStartsTheHelper()
    {
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        var starts = 0;
        await new InboxAgentSupervisor(_ => { starts++; return Task.FromResult(0); }).RunAsync(cts.Token);
        Assert.Equal(0, starts);
    }

    // ── The worker's start-up, before any network ────────────────────────

    private sealed class FakeHost : IInboxAgentHost
    {
        public TdxService? Tdx { get; init; }
        public string? TdxBaseUrl { get; init; }
        public string? LegacyServiceKey => null;
        public int SignIns { get; private set; }
        public List<int> ShutdownCodes { get; } = new();
        public Task SignInSilentAsync() { SignIns++; return Task.CompletedTask; }
        public Task LoadBoardAsync() => Task.CompletedTask;
        public void Shutdown(int exitCode) => ShutdownCodes.Add(exitCode);
    }

    private static string UniqueMutexName() => $@"Local\FleetMateTests.InboxAgent.{Guid.NewGuid():N}";

    [Fact]
    public async Task WithoutTeamDynamixTheWorkerWaitsAnHourThenExitsCleanly()
    {
        var host = new FakeHost();
        var waits = new List<TimeSpan>();

        await new InboxAgent(host, wait => { waits.Add(wait); return Task.CompletedTask; }, UniqueMutexName()).RunAsync();

        Assert.Equal(TimeSpan.FromHours(1), Assert.Single(waits));
        Assert.Equal(new[] { 0 }, host.ShutdownCodes);
        Assert.Equal(0, host.SignIns);
    }

    [Fact]
    public async Task ABlankAddressCountsAsNotConfigured()
    {
        using var tdx = new TdxService(new TdxConfig { BaseUrl = "https://tdx.example.invalid/TDWebApi" });
        var host = new FakeHost { Tdx = tdx, TdxBaseUrl = " " };

        await new InboxAgent(host, _ => Task.CompletedTask, UniqueMutexName()).RunAsync();

        Assert.Equal(new[] { 0 }, host.ShutdownCodes);
        Assert.Equal(0, host.SignIns);
    }

    [Fact]
    public async Task ASecondWorkerExitsWithTheAnotherRunningCodeAndSignsInToNothing()
    {
        var name = UniqueMutexName();
        using var running = new Mutex(true, name, out var first);
        Assert.True(first);
        using var tdx = new TdxService(new TdxConfig { BaseUrl = "https://tdx.example.invalid/TDWebApi" });
        var host = new FakeHost { Tdx = tdx, TdxBaseUrl = "https://tdx.example.invalid/TDWebApi" };
        var waits = 0;

        await new InboxAgent(host, _ => { waits++; return Task.CompletedTask; }, name).RunAsync();

        Assert.Equal(new[] { InboxAgent.AnotherRunningExitCode }, host.ShutdownCodes);
        Assert.Equal(0, host.SignIns);
        Assert.Equal(0, waits);
    }

    // ── The headless sign-in check ───────────────────────────────────────

    private static JsonElement Parse(string json) => JsonDocument.Parse(json).RootElement;

    [Fact]
    public async Task TheHeadlessCheckFailsWithoutTeamDynamixAndNeverSignsIn()
    {
        var signedIn = false;
        var (code, json) = await TdxHeadlessSmoke.RunAsync(null, null, _ => { signedIn = true; return Task.FromResult(TdxSsoResult.Failed("x")); });

        Assert.Equal(1, code);
        Assert.False(signedIn);
        Assert.Equal("failed", Parse(json).GetProperty("status").GetString());
        Assert.Equal("TeamDynamix is not configured", Parse(json).GetProperty("detail").GetString());
    }

    [Fact]
    public async Task TheHeadlessCheckReportsTheFirstLineOfASignInFailure()
    {
        using var tdx = new TdxService(new TdxConfig { BaseUrl = "https://tdx.example.invalid/TDWebApi" });

        var (code, json) = await TdxHeadlessSmoke.RunAsync(tdx, "https://tdx.example.invalid/TDWebApi",
            _ => Task.FromResult(TdxSsoResult.Failed("No Windows account\r\nsecond line")));

        Assert.Equal(1, code);
        Assert.Equal("No Windows account", Parse(json).GetProperty("detail").GetString());
    }

    [Fact]
    public async Task TheHeadlessCheckPassesWhenSignedInAndTheTicketListReads()
    {
        using var tdx = new TdxService(new TdxConfig { BaseUrl = "https://tdx.example.invalid/TDWebApi" });
        var signIn = new TdxSsoResult { Success = true, Token = "token", Expiry = DateTime.UtcNow.AddHours(1), UserName = "Example User" };

        var (code, json) = await TdxHeadlessSmoke.RunAsync(tdx, "https://tdx.example.invalid/TDWebApi",
            _ => Task.FromResult(signIn), _ => Task.FromResult(7));

        Assert.Equal(0, code);
        var root = Parse(json);
        Assert.Equal("ok", root.GetProperty("status").GetString());
        Assert.Equal(7, root.GetProperty("records").GetInt32());
        Assert.Contains("Example User", root.GetProperty("detail").GetString());
    }

    [Theory]
    [InlineData("--headless-tdx-sso", true)]
    [InlineData("--HEADLESS-TDX-SSO", true)]
    [InlineData("--inbox-agent", false)]
    public void TheHeadlessSwitchIsRecognised(string arg, bool expected)
    {
        Assert.Equal(expected, TdxHeadlessSmoke.IsRequested(new[] { arg }));
    }
}
