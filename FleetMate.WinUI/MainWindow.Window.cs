using FleetMate.Core.Shared;
using Microsoft.UI;
using Microsoft.UI.Windowing;
using Windows.Graphics;

namespace FleetMate.WinUI;

/// <summary>
/// The window's opening and smallest sizes (<see cref="WindowSizing"/>): it
/// opens at its usual size cut to the monitor's work area and centred, and
/// cannot be dragged below the earlier WPF app's 900 by 600. Both are DIPs, so the
/// minimum is worked out again when the window moves to a monitor with
/// another scale (the app is per-monitor DPI aware, in app.manifest).
/// </summary>
public sealed partial class MainWindow
{
    private double _minimumScale;

    private void SizeForLaunch()
    {
        var (scale, work, origin) = MonitorMetrics();
        var size = WindowSizing.Opening(scale, work);
        AppWindow.Resize(new SizeInt32(size.Width, size.Height));
        if (work.Width > 0)
            AppWindow.Move(new PointInt32(
                origin.X + Math.Max(0, (work.Width - AppWindow.Size.Width) / 2),
                origin.Y + Math.Max(0, (work.Height - AppWindow.Size.Height) / 2)));

        ApplyMinimumSize();
        RootGrid.Loaded += (_, _) =>
        {
            if (RootGrid.XamlRoot is not { } root) return;
            root.Changed -= OnXamlRootChanged;
            root.Changed += OnXamlRootChanged;
        };
    }

    private void OnXamlRootChanged(Microsoft.UI.Xaml.XamlRoot sender, Microsoft.UI.Xaml.XamlRootChangedEventArgs args) => ApplyMinimumSize();

    private void ApplyMinimumSize()
    {
        if (AppWindow.Presenter is not OverlappedPresenter presenter) return;
        var (scale, work, _) = MonitorMetrics();
        if (Math.Abs(scale - _minimumScale) < 0.001) return;
        _minimumScale = scale;
        var minimum = WindowSizing.Minimum(scale, work);
        presenter.PreferredMinimumWidth = minimum.Width;
        presenter.PreferredMinimumHeight = minimum.Height;
    }

    /// <summary>The window's monitor: its scale, and its work area's size and corner in pixels.</summary>
    private (double Scale, PixelSize Work, PointInt32 Origin) MonitorMetrics()
    {
        var hwnd = Win32Interop.GetWindowFromWindowId(AppWindow.Id);
        var scale = GetDpiForWindow(hwnd) / 96.0;
        if (DisplayArea.GetFromWindowId(AppWindow.Id, DisplayAreaFallback.Nearest) is { } area)
        {
            var work = area.WorkArea;
            return (scale, new PixelSize(work.Width, work.Height), new PointInt32(work.X, work.Y));
        }
        return (scale, default, default);
    }
}
