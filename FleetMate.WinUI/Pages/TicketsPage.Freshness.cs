using FleetMate.Core.Models.Tickets;
using FleetMate.Core.Services.Tickets;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Serilog;

namespace FleetMate.WinUI.Pages;

/// <summary>
/// Keeping the list, the board and the open ticket current while the page is
/// showing, as FleetMate.GUI does. <see cref="ActiveTicketRefreshLoop"/> ticks
/// every minute while the window is active and the page is on screen;
/// <see cref="TicketFreshnessPolicy"/> says what is due: the board every five
/// minutes (two right after the window comes back), the open ticket and its
/// activity every minute, and a failure holds a read off for five. Nothing is
/// read while the window is in the background, minimized or the page is
/// away. A write (a save, a comment, a menu change) already redraws the list
/// and the open ticket itself; this is for what others change meanwhile.
/// </summary>
public sealed partial class TicketsPage
{
    private readonly DispatcherQueue _ui = DispatcherQueue.GetForCurrentThread();
    private ActiveTicketRefreshLoop? _refreshLoop;
    private MainWindow? _refreshWindow;
    private bool _windowActive = true;
    private bool _windowMinimized;
    private DateTime _boardAttemptUtc = DateTime.MinValue;
    private DateTime _boardRetryUtc = DateTime.MinValue;
    private DateTime _detailAttemptUtc = DateTime.MinValue;
    private DateTime _detailRetryUtc = DateTime.MinValue;

    private void AttachFreshness()
    {
        // Demo data has nothing to read again.
        if (ViewModel.IsDemo) return;
        var window = App.Current.Window;
        if (window != null && !ReferenceEquals(window, _refreshWindow))
        {
            DetachFreshness();
            _refreshWindow = window;
            window.Activated += Window_Activated;
            window.AppWindow.Changed += AppWindow_Changed;
            window.Closed += Window_Closed;
            _windowMinimized = IsMinimized(window);
        }
        _refreshLoop ??= new ActiveTicketRefreshLoop(RefreshOnUiAsync);
        if (!_watchingSleep)
        {
            _watchingSleep = true;
            App.Services.WindowActivity.Changed += OnWindowActivityChanged;
        }
        UpdateFreshnessActivity();
    }

    private void DetachFreshness()
    {
        _refreshLoop?.SetActive(false);
        if (_watchingSleep)
        {
            _watchingSleep = false;
            App.Services.WindowActivity.Changed -= OnWindowActivityChanged;
        }
        if (_refreshWindow is { } window)
        {
            window.Activated -= Window_Activated;
            window.Closed -= Window_Closed;
            try { window.AppWindow.Changed -= AppWindow_Changed; }
            catch (Exception) { /* The window is already gone. */ }
            _refreshWindow = null;
        }
    }

    /// <summary>The window is closing: stop reading, and never touch it again.</summary>
    private void Window_Closed(object sender, WindowEventArgs args) => DetachFreshness();

    private static bool IsMinimized(Window window)
    {
        try { return window.AppWindow.Presenter is OverlappedPresenter { State: OverlappedPresenterState.Minimized }; }
        catch (Exception) { return false; }
    }

    private void Window_Activated(object sender, WindowActivatedEventArgs args)
    {
        _windowActive = args.WindowActivationState != WindowActivationState.Deactivated;
        UpdateFreshnessActivity();
        if (_windowActive) Inbox.Activated();
    }

    private void AppWindow_Changed(AppWindow sender, AppWindowChangedEventArgs args)
    {
        if (!args.DidPresenterChange && !args.DidVisibilityChange) return;
        _ui.TryEnqueue(() =>
        {
            if (_refreshWindow == null) return;
            _windowMinimized = IsMinimized(_refreshWindow);
            UpdateFreshnessActivity();
        });
    }

    private bool _watchingSleep;

    /// <summary>The PC went to sleep or woke: nothing is read while it sleeps, and waking counts as the window coming back.</summary>
    private void OnWindowActivityChanged() => UpdateFreshnessActivity();

    private bool IsFreshnessActive => IsLoaded && _windowActive && !_windowMinimized && !App.Services.WindowActivity.IsSuspended;

    private void UpdateFreshnessActivity() => _refreshLoop?.SetActive(IsFreshnessActive);

    /// <summary>The loop ticks off the UI thread; the read and the redraw happen on it.</summary>
    private Task RefreshOnUiAsync(bool activation, CancellationToken ct)
    {
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var queued = _ui.TryEnqueue(async () =>
        {
            try
            {
                await RefreshActiveTicketsAsync(activation, ct);
                done.TrySetResult();
            }
            catch (OperationCanceledException) { done.TrySetCanceled(ct); }
            catch (Exception ex) { done.TrySetException(ex); }
        });
        if (!queued) done.TrySetCanceled(ct);
        return done.Task;
    }

    private async Task RefreshActiveTicketsAsync(bool activation, CancellationToken ct)
    {
        if (!IsFreshnessActive || ViewModel.IsDemo || ViewModel.Tdx is not { IsSsoAuthenticated: true } service) return;

        var now = DateTime.UtcNow;
        var lastList = App.Services.TicketCache.LastRefreshUtc ?? DateTime.MinValue;
        if (TicketFreshnessPolicy.IsBoardDue(now, activation, ViewModel.IsLoading, lastList, _boardAttemptUtc, _boardRetryUtc))
        {
            _boardAttemptUtc = now;
            try
            {
                await ReloadBoardQuietlyAsync(ct);
                _boardRetryUtc = DateTime.MinValue;
            }
            catch (OperationCanceledException) { return; }
            catch (Exception ex)
            {
                _boardRetryUtc = TicketFreshnessPolicy.RetryAt(DateTime.UtcNow);
                Log.Debug(ex, "[tickets] Background board refresh deferred");
            }
        }

        ct.ThrowIfCancellationRequested();
        if (Detail.Ticket == null || !_detailOpen) return;
        now = DateTime.UtcNow;
        if (!TicketFreshnessPolicy.IsDetailDue(now, _detailAttemptUtc, _detailRetryUtc)) return;
        _detailAttemptUtc = now;
        try
        {
            await Detail.RefreshQuietlyAsync(service, ct);
            _detailRetryUtc = DateTime.MinValue;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            _detailRetryUtc = TicketFreshnessPolicy.RetryAt(DateTime.UtcNow);
            Log.Debug(ex, "[tickets] Background detail refresh deferred");
        }
    }

    /// <summary>Read the board again without clearing it; the list keeps its scroll position and selection.</summary>
    private async Task ReloadBoardQuietlyAsync(CancellationToken ct)
    {
        var scroller = Find(TicketList, e => e is ScrollViewer) as ScrollViewer;
        var offset = scroller?.VerticalOffset ?? 0;
        await App.Services.TicketCache.LoadAsync(ct);
        ViewModel.NoteQuietRefresh();
        if (scroller != null && offset > 0)
            _ui.TryEnqueue(DispatcherQueuePriority.Low, () => scroller.ChangeView(null, offset, null, disableAnimation: true));
    }

    /// <summary>A manual open or Refresh reads the ticket itself: a quiet read in flight is stale and the next waits its minute.</summary>
    private void NoteManualDetailRefresh()
    {
        Detail.NoteManualRefresh();
        _detailAttemptUtc = DateTime.UtcNow;
        _detailRetryUtc = DateTime.MinValue;
    }
}
