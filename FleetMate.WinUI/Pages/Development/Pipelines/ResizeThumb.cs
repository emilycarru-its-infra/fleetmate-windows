using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;

namespace FleetMate.WinUI.Pages.Development.Pipelines;

/// <summary>
/// A divider dragged left and right, or moved with the arrow keys once focused,
/// showing the resize pointer. A button underneath, so it takes focus and has a name
/// for a screen reader; WinUI exposes the cursor to subclasses alone.
/// </summary>
public sealed partial class ResizeThumb : Button
{
    private double _last;
    private bool _dragging;

    public ResizeThumb()
    {
        ProtectedCursor = InputSystemCursor.Create(InputSystemCursorShape.SizeWestEast);
        AddHandler(PointerPressedEvent, new PointerEventHandler(OnPressed), true);
        AddHandler(PointerMovedEvent, new PointerEventHandler(OnMoved), true);
        AddHandler(PointerReleasedEvent, new PointerEventHandler(OnReleased), true);
        AddHandler(PointerCaptureLostEvent, new PointerEventHandler(OnReleased), true);
    }

    /// <summary>The horizontal distance moved since the last report.</summary>
    public event EventHandler<double>? Moved;

    /// <summary>A drag ended.</summary>
    public event EventHandler? Completed;

    private void OnPressed(object sender, PointerRoutedEventArgs e)
    {
        _dragging = CapturePointer(e.Pointer);
        _last = e.GetCurrentPoint(null).Position.X;
    }

    private void OnMoved(object sender, PointerRoutedEventArgs e)
    {
        if (!_dragging) return;
        var x = e.GetCurrentPoint(null).Position.X;
        Moved?.Invoke(this, x - _last);
        _last = x;
    }

    private void OnReleased(object sender, PointerRoutedEventArgs e)
    {
        if (!_dragging) return;
        _dragging = false;
        ReleasePointerCapture(e.Pointer);
        Completed?.Invoke(this, EventArgs.Empty);
    }
}
