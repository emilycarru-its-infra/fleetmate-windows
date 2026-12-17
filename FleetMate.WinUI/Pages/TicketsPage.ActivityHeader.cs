using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace FleetMate.WinUI.Pages;

/// <summary>
/// The Activity title, Add Comment and the filter stay in view while the feed
/// scrolls, as on the Mac: they are the last section of the pane, so once the
/// header's place has scrolled off the top it is moved down by the amount
/// scrolled past it and drawn over the feed (the header has its own background
/// and sits above its siblings). Nothing is duplicated, so focus, the filter
/// and Add Comment are the same controls in either place.
/// </summary>
public sealed partial class TicketsPage
{
    private void AttachActivityHeader()
    {
        DetailScroller.ViewChanged += (_, _) => PinActivityHeader();
        DetailScroller.SizeChanged += (_, _) => PinActivityHeader();
        ActivityHeader.SizeChanged += (_, _) => PinActivityHeader();
    }

    private void PinActivityHeader()
    {
        if (ActivityHeader.ActualHeight <= 0 || DetailScroller.Content is not UIElement content) return;
        try
        {
            // Where the header would sit unmoved, in the scrolled content's own space.
            var top = ActivityHeader.TransformToVisual(content).TransformPoint(new Windows.Foundation.Point(0, 0)).Y - ActivityHeaderShift.Y;
            var shift = Math.Max(0, DetailScroller.VerticalOffset - top);
            if (Math.Abs(ActivityHeaderShift.Y - shift) > 0.5) ActivityHeaderShift.Y = shift;
        }
        catch (ArgumentException)
        {
            // Not in the tree yet, or being collapsed: nothing to pin.
        }
    }
}
