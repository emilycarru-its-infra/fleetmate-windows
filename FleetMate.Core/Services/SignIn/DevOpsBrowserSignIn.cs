using System.Text.Json;
using FleetMate.Core.Models.Projects;
using FleetMate.Core.Services.Projects;
using Serilog;

namespace FleetMate.Core.Services.SignIn;

/// <summary>
/// Azure DevOps sign-in through a never-shown browser, shared by the WPF and
/// WinUI apps through <see cref="ISignInBrowser"/>: the OAuth2
/// authorization-code + PKCE flow, carried by the browser profile's Entra
/// session (the device's primary refresh token), with the account picker
/// answered by exact address. The redirect carrying the code is caught before
/// it loads and exchanged for tokens. Nothing is shown; when the flow cannot
/// finish on its own the result is a failure.
/// </summary>
public static class DevOpsBrowserSignIn
{
    /// <summary>Run the flow in the browser <paramref name="createHost"/> makes. Call on the UI thread that hosts it.</summary>
    /// <param name="timeout">How long the flow gets; <see cref="EntraWebSignIn.HeadlessTimeout"/> when null.</param>
    public static async Task<DevOpsSsoResult> SignInAsync(DevOpsSsoService sso, string? upn,
        Func<Task<ISignInHost>> createHost, CancellationToken ct = default, TimeSpan? timeout = null)
    {
        ISignInHost host;
        try
        {
            host = await createHost();
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "[devops-sso] Could not start the hidden browser");
            return DevOpsSsoResult.Failed($"Silent SSO could not start the browser: {ex.Message}");
        }

        using (host)
        {
            return await HeadlessAsync(host, sso, upn, ct, timeout ?? EntraWebSignIn.HeadlessTimeout);
        }
    }

    /// <summary>Walk the authorize page in <paramref name="core"/> until a token, a refusal, or the timeout.</summary>
    public static async Task<DevOpsSsoResult> HeadlessAsync(ISignInBrowser core, DevOpsSsoService sso, string? upn,
        CancellationToken ct, TimeSpan timeout)
    {
        var tcs = new TaskCompletionSource<DevOpsSsoResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        string? lastUrl = null;
        var accountAnswered = false;

        void OnMessage(string json)
        {
            try
            {
                using var message = JsonDocument.Parse(json);
                var root = message.RootElement;
                if (root.ValueKind != JsonValueKind.Object) return;
                if (root.TryGetProperty("debug", out var debug))
                    Log.Debug("[devops-sso] [page] {Line}", debug.GetString());
                if (root.TryGetProperty("account", out JsonElement _))
                    accountAnswered = true;
            }
            catch (JsonException) { /* not ours */ }
        }

        void OnStarting(SignInNavigationStarting starting)
        {
            if (!Uri.TryCreate(starting.Uri, UriKind.Absolute, out var uri) || !DevOpsSsoService.IsRedirectUri(uri)) return;
            starting.Cancel = true;

            var code = DevOpsSsoService.ExtractCode(uri);
            if (string.IsNullOrEmpty(code))
            {
                tcs.TrySetResult(DevOpsSsoResult.Failed(DevOpsSsoService.ExtractError(uri) ?? "No authorization code returned"));
                return;
            }

            _ = ExchangeAsync(code);
        }

        async Task ExchangeAsync(string code)
        {
            try
            {
                tcs.TrySetResult(await sso.ExchangeCodeAsync(code));
            }
            catch (Exception ex)
            {
                tcs.TrySetResult(DevOpsSsoResult.Failed($"Token exchange failed: {ex.Message}"));
            }
        }

        async void OnCompleted(bool success, string status)
        {
            if (tcs.Task.IsCompleted) return;
            var url = core.Source ?? "";
            lastUrl = url;
            if (!success || !EntraWebSignIn.IsEntraPage(url)) return;
            try
            {
                await EntraPageDriver.HandleAsync(core, url, upn, accountAnswered, tcs.Task,
                    reason => tcs.TrySetResult(DevOpsSsoResult.Failed(reason)));
            }
            catch (Exception ex)
            {
                Log.Debug(ex, "[devops-sso] Page handling failed at {Url}", url);
            }
        }

        core.WebMessageReceived += OnMessage;
        core.NavigationStarting += OnStarting;
        core.NavigationCompleted += OnCompleted;
        try
        {
            core.Navigate(sso.BuildAuthorizeUrl(loginHint: upn).AbsoluteUri);
            var finished = await Task.WhenAny(tcs.Task, Task.Delay(timeout, ct));
            if (finished == tcs.Task) return tcs.Task.Result;
        }
        catch (OperationCanceledException) { /* reported below */ }
        finally
        {
            core.WebMessageReceived -= OnMessage;
            core.NavigationStarting -= OnStarting;
            core.NavigationCompleted -= OnCompleted;
        }

        var stop = Uri.TryCreate(lastUrl, UriKind.Absolute, out var stoppedAt)
            ? $"{stoppedAt.Host}{stoppedAt.AbsolutePath}"
            : "the authorize page";
        return DevOpsSsoResult.Failed($"Silent SSO stopped at {stop} after {timeout.TotalSeconds:0}s");
    }
}
