using FleetMate.Core.Models;
using FleetMate.Core.Services;
using Microsoft.UI.Dispatching;
using Serilog;
using System.ComponentModel;

namespace FleetMate.WinUI;

/// <summary>
/// The toolbar Authentication popover: a card per system (see
/// <see cref="AuthPopupCards"/>), kept current while it is open. Demo mode
/// shows a neutral line and makes no call.
/// </summary>
public sealed partial class MainWindow
{
    private bool _authPopupRebuildQueued;
    private bool _authPopupOpen;

    private void AuthFlyout_Opening(object sender, object e)
    {
        UpdateElevatedSessions();
        var services = App.Services;
        if (services.DemoMode)
        {
            AuthCards.Bind(() => Array.Empty<AuthPopupGroup>(), "Demo mode: fictional data, nothing signed in.", null, null);
            return;
        }
        if (!_authPopupOpen)
        {
            _authPopupOpen = true;
            services.Auth.PropertyChanged += OnAuthPopupChanged;
        }
        AuthCards.Bind(() => AuthPopupCards.Build(services.Auth, DateTime.Now), "Nothing is configured.",
            SignInFromPopupAsync, () => Task.Run(() =>
                services.Auth.ProbeAllAsync(services.Graph, services.Tdx, services.Snipe, services.DevOpsService)));
    }

    private void AuthFlyout_Closed(object sender, object e)
    {
        if (!_authPopupOpen) return;
        _authPopupOpen = false;
        App.Services.Auth.PropertyChanged -= OnAuthPopupChanged;
    }

    private void OnAuthPopupChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (_authPopupRebuildQueued) return;
        _authPopupRebuildQueued = true;
        DispatcherQueue.TryEnqueue(DispatcherQueuePriority.Low, () =>
        {
            _authPopupRebuildQueued = false;
            if (_authPopupOpen) AuthCards.Rebuild();
        });
    }

    /// <summary>Sign In was clicked: the one moment a sign-in is started on the person's say, then the system is checked again.</summary>
    private static async Task SignInFromPopupAsync(AuthSystemId id)
    {
        var services = App.Services;
        switch (id)
        {
            case AuthSystemId.Tdx:
                await services.TdxSession.RetryAsync();
                break;
            case AuthSystemId.DevOps:
                await services.AttemptSilentDevOpsSsoAsync();
                break;
        }
        try
        {
            await services.Auth.RecheckAsync(id, services.Graph, services.Tdx, services.Snipe, services.DevOpsService);
        }
        catch (Exception ex)
        {
            Log.Debug(ex, "[auth-popup] Re-check of {System} failed", id);
        }
    }
}
