namespace FleetMate.Core.Shared;

/// <summary>A size in physical pixels.</summary>
public readonly record struct PixelSize(int Width, int Height);

/// <summary>
/// The main window's opening and smallest sizes, in DIPs scaled to the
/// monitor, and never larger than its work area. The minimum is
/// the earlier WPF app's, under the 960 by 720 the QA capture checks the toolbar at.
/// </summary>
public static class WindowSizing
{
    public const int OpeningWidth = 1600;
    public const int OpeningHeight = 1000;
    public const int MinimumWidth = 900;
    public const int MinimumHeight = 600;

    /// <summary>The size the window opens at: the usual size, cut to fit the work area.</summary>
    public static PixelSize Opening(double scale, PixelSize workArea) =>
        Fit(OpeningWidth, OpeningHeight, scale, workArea);

    /// <summary>The smallest the window can be dragged to; a work area smaller than that wins.</summary>
    public static PixelSize Minimum(double scale, PixelSize workArea) =>
        Fit(MinimumWidth, MinimumHeight, scale, workArea);

    private static PixelSize Fit(int width, int height, double scale, PixelSize workArea)
    {
        if (!double.IsFinite(scale) || scale <= 0) scale = 1;
        var w = (int)Math.Round(width * scale);
        var h = (int)Math.Round(height * scale);
        if (workArea.Width > 0) w = Math.Min(w, workArea.Width);
        if (workArea.Height > 0) h = Math.Min(h, workArea.Height);
        return new PixelSize(w, h);
    }
}
