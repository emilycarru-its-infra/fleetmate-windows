using System.Text.Json;
using FleetMate.Core.Services;
using FleetMate.Core.Services.SignIn;
using Microsoft.UI.Dispatching;
using Serilog;

namespace FleetMate.SignIn;

/// <summary>
/// The hidden-browser path of <see cref="EntraTokenSource"/> in the WinUI app: an
/// authorization code + PKCE sign-in for one API scope (inventory, reporting,
/// Teams, ...) in a WebView2 that is never shown, carried by the browser
/// profile's Entra session and the device's primary refresh token, with the
/// account picker answered by exact address and Entra's pages handled as the
/// TeamDynamix sign-in handles them (<see cref="EntraPageDriver"/>). It is how
/// the APIs still get a token when the Windows account broker will not hand
/// one over, as it can refuse in a disconnected remote session. Nothing is
/// ever shown; a flow that cannot finish on its own fails.
/// </summary>
internal static class EntraHeadlessToken
{
    // One hidden browser at a time: several scopes failing together would
    // otherwise each start their own, all racing through the same profile.
    private static readonly SemaphoreSlim Gate = new(1, 1);

    /// <summary>Register with the token source. Call at startup; the browser lives on <paramref name="ui"/>'s thread.</summary>
    public static void Register(DispatcherQueue? ui)
    {
        EntraTokenSource.HeadlessSignIn = async (request, ct) =>
        {
            await Gate.WaitAsync(ct);
            try
            {
                return await OnUiAsync(ui, () => AcquireAsync(request, ct));
            }
            finally
            {
                Gate.Release();
            }
        };
    }

    private static Task<T> OnUiAsync<T>(DispatcherQueue? ui, Func<Task<T>> work)
    {
        if (ui == null || ui.HasThreadAccess) return work();
        var done = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        if (!ui.TryEnqueue(async () =>
            {
                try { done.TrySetResult(await work()); }
                catch (OperationCanceledException ex) { done.TrySetCanceled(ex.CancellationToken); }
                catch (Exception ex) { done.TrySetException(ex); }
            }))
            done.TrySetException(new InvalidOperationException("The window is closing."));
        return done.Task;
    }

    private static async Task<(string Token, DateTimeOffset ExpiresOn)> AcquireAsync(EntraHeadlessRequest request, CancellationToken ct)
    {
        var flow = new EntraAuthCodeFlow(request);
        var tcs = new TaskCompletionSource<(string, DateTimeOffset)>(TaskCreationOptions.RunContinuationsAsynchronously);
        string? lastUrl = null;
        var accountAnswered = false;

        using var browser = await HiddenSignInBrowser.CreateAsync();

        browser.WebMessageReceived += json =>
        {
            try
            {
                using var message = JsonDocument.Parse(json);
                var root = message.RootElement;
                if (root.ValueKind != JsonValueKind.Object) return;
                if (root.TryGetProperty("debug", out var debug))
                    Log.Debug("[entra-web] [page] {Line}", debug.GetString());
                if (root.TryGetProperty("account", out JsonElement _))
                    accountAnswered = true;
            }
            catch (JsonException) { /* not ours */ }
        };

        browser.NavigationStarting += starting =>
        {
            if (!Uri.TryCreate(starting.Uri, UriKind.Absolute, out var uri) || !EntraAuthCodeFlow.IsRedirect(uri)) return;
            starting.Cancel = true;
            _ = RedeemAsync(uri);
        };

        async Task RedeemAsync(Uri uri)
        {
            try
            {
                tcs.TrySetResult(await flow.RedeemAsync(uri, ct));
            }
            catch (Exception ex)
            {
                tcs.TrySetException(ex);
            }
        }

        browser.NavigationCompleted += async (success, _) =>
        {
            if (tcs.Task.IsCompleted) return;
            var url = browser.Source;
            lastUrl = url;
            if (!success || !EntraWebSignIn.IsEntraPage(url)) return;
            try
            {
                await EntraPageDriver.HandleAsync(browser, url, request.LoginHint, accountAnswered, tcs.Task,
                    reason => tcs.TrySetException(new InvalidOperationException(reason)));
            }
            catch (Exception ex)
            {
                Log.Debug(ex, "[entra-web] Page handling failed at {Url}", url);
            }
        };

        Log.Information("[entra-web] Hidden sign-in for {Scope}", request.Scope);
        browser.Navigate(flow.AuthorizeUrl.AbsoluteUri);

        var finished = await Task.WhenAny(tcs.Task, Task.Delay(EntraWebSignIn.HeadlessTimeout, ct));
        if (finished == tcs.Task) return await tcs.Task;

        var stop = Uri.TryCreate(lastUrl, UriKind.Absolute, out var stoppedAt)
            ? $"{stoppedAt.Host}{stoppedAt.AbsolutePath}"
            : "the authorize page";
        throw new TimeoutException($"stopped at {stop} after {EntraWebSignIn.HeadlessTimeout.TotalSeconds:0}s");
    }
}
