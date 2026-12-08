namespace FleetMate.Core.Knowledge;

/// <summary>
/// The pages one Handbook reader window has shown, so a link followed inside it
/// can go back. A page opened from outside the reader (a card, a search hit)
/// starts a new trail; a link followed inside it extends the trail.
/// </summary>
public sealed class HandbookReaderHistory
{
    private readonly Stack<HandbookPage> _back = new();

    /// <summary>The page showing now; null before the first.</summary>
    public HandbookPage? Current { get; private set; }

    public bool CanGoBack => _back.Count > 0;

    /// <summary>Show <paramref name="page"/> as a new start: nothing to go back to.</summary>
    public void Start(HandbookPage page)
    {
        _back.Clear();
        Current = page;
    }

    /// <summary>Follow a link to <paramref name="page"/>; the page left stays one step back. The page already showing is not stacked on itself.</summary>
    public void Follow(HandbookPage page)
    {
        if (Current != null && !Same(Current, page)) _back.Push(Current);
        Current = page;
    }

    /// <summary>Step back to the page before; null when there is none.</summary>
    public HandbookPage? Back()
    {
        if (!_back.TryPop(out var page)) return null;
        Current = page;
        return page;
    }

    private static bool Same(HandbookPage a, HandbookPage b) => string.Equals(a.Path, b.Path, StringComparison.OrdinalIgnoreCase);
}
