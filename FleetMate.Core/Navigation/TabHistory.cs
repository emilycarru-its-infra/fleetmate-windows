namespace FleetMate.Core.Navigation;

/// <summary>
/// Where the window is: a tab and, for a tab with sub-tabs, the one showing.
/// </summary>
public readonly record struct NavigationLocation(string Tab, string? Section = null)
{
    public override string ToString() => Section == null ? Tab : $"{Tab} › {Section}";
}

/// <summary>
/// Back and Forward over the places visited, as FleetMate for Mac keeps its tab
/// history: visiting a place clears Forward, and moving through history records
/// nothing. A place is a tab and its sub-tab, so switching Development from
/// Pulls to Commits is a step Back retraces, as switching tabs is.
/// </summary>
public sealed class TabHistory
{
    private readonly List<NavigationLocation> _back = new();
    private readonly List<NavigationLocation> _forward = new();
    private const int Limit = 50;

    public bool CanGoBack => _back.Count > 0;
    public bool CanGoForward => _forward.Count > 0;

    /// <summary>Record leaving <paramref name="from"/> for <paramref name="to"/>.</summary>
    public void Visit(NavigationLocation from, NavigationLocation to)
    {
        if (from == to) return;
        _back.Add(from);
        if (_back.Count > Limit) _back.RemoveAt(0);
        _forward.Clear();
    }

    /// <summary>Record leaving one tab for another, neither with a sub-tab.</summary>
    public void Visit(string from, string to) => Visit(new NavigationLocation(from), new NavigationLocation(to));

    /// <summary>The place to show for Back from <paramref name="current"/>, or null.</summary>
    public NavigationLocation? Back(NavigationLocation current) => Move(_back, _forward, current);

    /// <summary>The place to show for Forward from <paramref name="current"/>, or null.</summary>
    public NavigationLocation? Forward(NavigationLocation current) => Move(_forward, _back, current);

    public string? Back(string current) => Back(new NavigationLocation(current))?.Tab;

    public string? Forward(string current) => Forward(new NavigationLocation(current))?.Tab;

    private static NavigationLocation? Move(List<NavigationLocation> from, List<NavigationLocation> to, NavigationLocation current)
    {
        if (from.Count == 0) return null;
        var target = from[^1];
        from.RemoveAt(from.Count - 1);
        to.Add(current);
        return target;
    }
}
