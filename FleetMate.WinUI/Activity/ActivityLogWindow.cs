using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using WinRT.Interop;

namespace FleetMate.WinUI.Activity;

/// <summary>The one Activity Log window, opened from Recent Activity.</summary>
internal sealed class ActivityLogWindow : Window
{
    private static ActivityLogWindow? _open;

    /// <summary>Show the Activity Log, bringing it forward when it is already open.</summary>
    public static void ShowSingle()
    {
        if (_open == null)
        {
            _open = new ActivityLogWindow();
            _open.Closed += (_, _) => _open = null;
        }
        else if (_open.AppWindow.Presenter is OverlappedPresenter { State: OverlappedPresenterState.Minimized } presenter)
        {
            presenter.Restore();
        }
        _open.Activate();
    }

    private ActivityLogWindow()
    {
        Title = "Activity Log";
        Content = new ActivityLogPanel { WindowHandle = WindowNative.GetWindowHandle(this) };
        AppWindow.Resize(new Windows.Graphics.SizeInt32(1100, 700));
        var icon = Path.Combine(AppContext.BaseDirectory, "Assets", Core.Config.AppEdition.Current.IconFile);
        if (File.Exists(icon)) AppWindow.SetIcon(icon);
    }
}
