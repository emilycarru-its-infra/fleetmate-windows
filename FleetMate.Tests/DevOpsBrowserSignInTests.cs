using FleetMate.Core.Services.Projects;
using FleetMate.Core.Services.SignIn;
using Xunit;

namespace FleetMate.Tests;

/// <summary>
/// The Azure DevOps hidden-browser sign-in both apps share, driven through a
/// scripted browser. Synthetic values only; no network.
/// </summary>
public sealed class DevOpsBrowserSignInTests
{
    private static DevOpsSsoService Sso() => new("00000000-0000-0000-0000-000000000001", "00000000-0000-0000-0000-000000000002");

    private sealed class ScriptedHost(Func<string, string> landing) : ISignInHost
    {
        public List<string> Visited { get; } = new();
        public bool Disposed { get; private set; }
        public string Source { get; private set; } = "";

        public Task<string> ExecuteScriptAsync(string script) => Task.FromResult("null");

        public void Navigate(string uri)
        {
            var starting = new SignInNavigationStarting(uri);
            NavigationStarting?.Invoke(starting);
            if (starting.Cancel) return;
            Visited.Add(uri);
            Source = landing(uri);
            NavigationCompleted?.Invoke(true, "Success");
        }

        public event Action<SignInNavigationStarting>? NavigationStarting;
        public event Action<bool, string>? NavigationCompleted;
        public event Action<string>? WebMessageReceived;

        public void Dispose() => Disposed = true;
    }

    [Fact]
    public async Task OpensTheAuthorizeAddressWithTheLoginHint()
    {
        var host = new ScriptedHost(uri => uri);
        var result = await DevOpsBrowserSignIn.SignInAsync(Sso(), "pat@example.invalid", () => Task.FromResult<ISignInHost>(host),
            timeout: TimeSpan.FromMilliseconds(200));

        Assert.False(result.Success);
        var visited = Assert.Single(host.Visited);
        Assert.Contains("login.microsoftonline.com", visited);
        Assert.Contains("login_hint=pat%40example.invalid", visited);
        Assert.Contains("code_challenge_method=S256", visited);
        Assert.True(host.Disposed);
    }

    [Fact]
    public async Task ARedirectWithAnErrorFailsWithEntrasReasonAndLoadsNothing()
    {
        var sso = Sso();
        // Entra answering the authorize request with a refusal.
        var redirect = DevOpsSsoService.RedirectUri + "?error=interaction_required&error_description=Sign-in%20needs%20you";
        var result = await DevOpsBrowserSignIn.HeadlessAsync(new RedirectingBrowser(redirect), sso, null, CancellationToken.None, TimeSpan.FromSeconds(5));

        Assert.False(result.Success);
        Assert.Contains("Sign-in needs you", result.Error);
    }

    [Fact]
    public async Task ARedirectWithNeitherCodeNorErrorSaysSo()
    {
        var redirect = DevOpsSsoService.RedirectUri + "?state=x";
        var result = await DevOpsBrowserSignIn.HeadlessAsync(new RedirectingBrowser(redirect), Sso(), null, CancellationToken.None, TimeSpan.FromSeconds(5));

        Assert.False(result.Success);
        Assert.Equal("No authorization code returned", result.Error);
    }

    [Fact]
    public async Task AStalledFlowFailsNamingWhereItStopped()
    {
        var host = new ScriptedHost(_ => "https://login.microsoftonline.com/common/reprocess");
        var result = await DevOpsBrowserSignIn.HeadlessAsync(host, Sso(), null, CancellationToken.None, TimeSpan.FromMilliseconds(150));

        Assert.False(result.Success);
        Assert.Contains("login.microsoftonline.com/common/reprocess", result.Error);
    }

    [Fact]
    public async Task ABrowserThatCannotStartIsAFailureNotAnException()
    {
        var result = await DevOpsBrowserSignIn.SignInAsync(Sso(), null,
            () => throw new InvalidOperationException("WebView2 runtime missing"));

        Assert.False(result.Success);
        Assert.Contains("WebView2 runtime missing", result.Error);
    }

    [Fact]
    public async Task CancellingStopsTheWaitAndReportsAFailure()
    {
        using var cts = new CancellationTokenSource();
        var host = new ScriptedHost(uri => uri);
        var task = DevOpsBrowserSignIn.HeadlessAsync(host, Sso(), null, cts.Token, TimeSpan.FromMinutes(5));
        cts.Cancel();

        var result = await task;
        Assert.False(result.Success);
    }

    /// <summary>A browser whose first navigation is answered by the redirect Entra would send.</summary>
    private sealed class RedirectingBrowser(string redirect) : ISignInBrowser
    {
        public string Source => "";
        public Task<string> ExecuteScriptAsync(string script) => Task.FromResult("null");

        public void Navigate(string uri) =>
            NavigationStarting?.Invoke(new SignInNavigationStarting(redirect));

        public event Action<SignInNavigationStarting>? NavigationStarting;
        public event Action<bool, string>? NavigationCompleted;
        public event Action<string>? WebMessageReceived;
    }
}
