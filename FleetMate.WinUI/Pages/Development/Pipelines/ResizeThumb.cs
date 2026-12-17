using Microsoft.UI.Input;
using Microsoft.UI.Xaml.Controls.Primitives;

namespace FleetMate.WinUI.Pages.Development.Pipelines;

/// <summary>A divider dragged left and right, or moved with the arrow keys, showing the resize pointer; WinUI exposes the cursor to subclasses alone.</summary>
public sealed partial class ResizeThumb : Thumb
{
    public ResizeThumb()
    {
        ProtectedCursor = InputSystemCursor.Create(InputSystemCursorShape.SizeWestEast);
    }
}
