using Microsoft.Windows.AppNotifications;
using Microsoft.Windows.AppNotifications.Builder;
using Serilog;

namespace FleetMate.WinUI.Pages.Manage;

/// <summary>
/// Posts the Windows notification for a run that finished while the app was not
/// in front. The text comes from <see cref="Core.Manage.RunNotification"/>: a
/// label and three counts, with no machine names and no output. Where
/// notifications cannot be registered the app only flashes its taskbar button.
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
                AppNotificationManager.Default.Register();
                _registered = true;
            }
            AppNotificationManager.Default.Show(new AppNotificationBuilder().AddText(title).AddText(body).BuildNotification());
        }
        catch (Exception ex)
        {
            _unavailable = true;
            Log.Debug(ex, "Run notification unavailable");
        }
    }
}
