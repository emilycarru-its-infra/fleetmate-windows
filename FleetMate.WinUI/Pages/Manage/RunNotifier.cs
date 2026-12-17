using Microsoft.Windows.AppNotifications;
using Microsoft.Windows.AppNotifications.Builder;
using Serilog;

namespace FleetMate.WinUI.Pages.Manage;

/// <summary>
/// Posts the Windows notification for a run that finished while the app was not
/// in front. The text comes from <see cref="Core.Manage.RunNotification"/>: a
/// label and three counts, with no machine names and no output. Where
/// notifications cannot be registered the app only flashes its taskbar button.
/// <para>
/// Clicking the toast brings the running window forward and does nothing else. For an unpackaged
/// app Windows may either raise <see cref="AppNotificationManager.NotificationInvoked"/> in the
/// running process or start the exe again with <c>----AppNotificationActivated:</c>; that second
/// launch is not a link, takes no sign-in path, and is handed to the running window by
/// <c>LinkHost</c> like any second launch (an empty message), then exits. When the app is closed
/// the click just opens it.
/// </para>
/// </summary>
internal static class RunNotifier
{
    private static bool _registered;
    private static bool _unavailable;

    public static void Show(string title, string body)
    {
        if (_unavailable) return;
        try
        {
            if (!_registered)
            {
                // Subscribe first, so a click that arrives while registering is not lost.
                AppNotificationManager.Default.NotificationInvoked += OnInvoked;
                AppNotificationManager.Default.Register();
                _registered = true;
                AppDomain.CurrentDomain.ProcessExit += (_, _) => Stop();
            }
            AppNotificationManager.Default.Show(new AppNotificationBuilder().AddText(title).AddText(body).BuildNotification());
        }
        catch (Exception ex)
        {
            _unavailable = true;
            Log.Debug(ex, "Run notification unavailable");
        }
    }

    /// <summary>A click on the toast: the window comes forward; the payload is never read.</summary>
    private static void OnInvoked(AppNotificationManager sender, AppNotificationActivatedEventArgs args)
    {
        try
        {
            if (App.Current.Window is { } window)
                window.DispatcherQueue.TryEnqueue(() => window.OpenLink(""));
        }
        catch (Exception ex)
        {
            Log.Debug(ex, "Could not bring the window forward from the notification");
        }
    }

    /// <summary>Take the registration back as the app closes; safe to call twice, and when nothing was shown.</summary>
    internal static void Stop()
    {
        if (!_registered) return;
        _registered = false;
        try
        {
            AppNotificationManager.Default.NotificationInvoked -= OnInvoked;
            AppNotificationManager.Default.Unregister();
        }
        catch (Exception ex)
        {
            Log.Debug(ex, "Could not unregister the run notification");
        }
    }
}
