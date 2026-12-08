namespace FleetMate.Core.Shared;

/// <summary>The toolbar's width rules, free of any UI toolkit: what yields first as the window narrows.</summary>
public static class ToolbarFit
{
    /// <summary>The search field's width with room to spare, and in a narrow window.</summary>
    public const double SearchFullWidth = 320;
    public const double SearchCompactWidth = 200;

    /// <summary>
    /// How the toolbar fits a width of <paramref name="width"/>. The tab bar is
    /// centered, so the right group has half the width less half the tabs. The
    /// right group yields first (<paramref name="right"/> down to
    /// <paramref name="compactRight"/>); only then do inactive tab names
    /// collapse, and last the tab bar moves left by <c>Shift</c>.
    /// </summary>
    /// <remarks>
    /// <paramref name="left"/> is the least the leading group can shrink to,
    /// Back and Forward with the sub-tabs folded: the right group yields for it
    /// too, and the tab bar never slides over it.
    /// </remarks>
    public static (bool CompactRight, bool CompactTabs, double Shift) Fit(
        double width, double fullTabs, double compactTabs, double right, double compactRight, double gap,
        double left = 0)
    {
        double Overflow(double tabs, double group) => tabs / 2 + gap + group - width / 2;
        bool Fits(double tabs, double group) => Overflow(tabs, group) <= 0 && Overflow(tabs, left) <= 0;
        if (Fits(fullTabs, right)) return (false, false, 0);
        if (Fits(fullTabs, compactRight)) return (true, false, 0);
        var room = left > 0 ? Math.Max(0, -Overflow(compactTabs, left)) : double.MaxValue;
        return (true, true, Math.Min(room, Math.Max(0, Overflow(compactTabs, compactRight))));
    }

    /// <summary>Whether a switch of <paramref name="count"/> segments needing <paramref name="needed"/> folds in <paramref name="available"/>.</summary>
    public static bool ShouldFold(int count, double needed, double available) =>
        count > 2 && available > 0 && needed > available;
}
