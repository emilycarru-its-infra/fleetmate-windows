namespace FleetMate.Core.Models.Projects;

/// <summary>How the lightbox divides its width between reading, discussion and fields.</summary>
public enum LightboxArrangement
{
    /// <summary>One scrolling column: reading, discussion, then fields.</summary>
    Stacked,
    /// <summary>Reading and discussion in one column, the fields beside it.</summary>
    ReadingAndSide,
    /// <summary>Reading, discussion and fields side by side, each scrolling on its own.</summary>
    ReadingDiscussionAndSide,
}

/// <summary>
/// The lightbox's column layout, as the Mac plans it. The lightbox is 90% of
/// the window, from under 500 to well over 2,000 units wide. The reading column
/// grows to a comfortable line length and the fields column stays beside it;
/// once there is room for two readable columns the discussion moves into one
/// of its own. Width left over after every column reaches its maximum stays with
/// the reading column, whose text keeps to <see cref="ReadingMax"/> from the
/// leading edge, so the fields sit at the trailing edge and no empty gutter
/// opens on either side.
/// </summary>
public sealed record LightboxColumns(LightboxArrangement Arrangement, double ReadingWidth, double DiscussionWidth, double SideWidth)
{
    // Prose reads best between roughly 60 and 110 characters a line.
    public const double ReadingMin = 520, ReadingMax = 960;
    public const double DiscussionMin = 440, DiscussionMax = 840;
    public const double SideMin = 300, SideMax = 400;

    /// <summary>The hairline between columns.</summary>
    public const double Divider = 1;

    /// <summary>Below this the fields column would squeeze the reading column under its minimum, so everything stacks.</summary>
    public const double SideBySideWidth = ReadingMin + Divider + SideMin;

    /// <summary>From here reading and discussion each get a readable column of their own.</summary>
    public const double ThreeColumnWidth = ReadingMin + DiscussionMin + SideMax + 2 * Divider;

    /// <summary>The widest the columns are worth together, every one at its maximum: what a panel sized to its content needs.</summary>
    public static double NaturalWidth(bool hasDiscussion) =>
        hasDiscussion ? ReadingMax + DiscussionMax + SideMax + 2 * Divider : ReadingMax + Divider + SideMax;

    /// <summary>How wide the reading column's text runs: never past <see cref="ReadingMax"/>.</summary>
    public double ReadingTextWidth => Math.Min(ReadingWidth, ReadingMax);

    /// <summary>The total width the columns take.</summary>
    public double ContentWidth => Arrangement switch
    {
        LightboxArrangement.Stacked => ReadingWidth,
        LightboxArrangement.ReadingAndSide => ReadingWidth + Divider + SideWidth,
        _ => ReadingWidth + DiscussionWidth + SideWidth + 2 * Divider,
    };

    /// <summary>The plan for a content area <paramref name="rawWidth"/> wide. A view with no discussion never goes to three columns.</summary>
    public static LightboxColumns Plan(double rawWidth, bool hasDiscussion = true)
    {
        var width = double.IsFinite(rawWidth) ? Math.Max(rawWidth, 0) : 0;
        if (width < SideBySideWidth) return new(LightboxArrangement.Stacked, width, 0, 0);

        // The fields column takes about a fifth of the width, within its bounds.
        var side = Math.Min(Math.Max(Math.Floor(width * 0.22), SideMin), SideMax);

        if (hasDiscussion && width >= ThreeColumnWidth)
        {
            var available = width - side - 2 * Divider;
            // Reading gets the larger share: the description usually carries the most prose.
            var reading = Math.Min(Math.Max(Math.Floor(available * 0.54), ReadingMin), ReadingMax);
            var discussion = Math.Min(Math.Max(available - reading, DiscussionMin), DiscussionMax);
            // When the discussion hit its maximum first, hand the rest back to reading.
            reading = Math.Min(available - discussion, ReadingMax);
            discussion = Math.Min(available - reading, DiscussionMax);
            var leftover = Math.Max(available - reading - discussion, 0);
            return new(LightboxArrangement.ReadingDiscussionAndSide, reading + leftover, discussion, side);
        }

        return new(LightboxArrangement.ReadingAndSide, width - side - Divider, 0, side);
    }
}

/// <summary>
/// The places a lightbox has shown, in the order they were reached, and which
/// one it shows now: what its breadcrumb trail draws and what Back and Forward
/// move through. It behaves like a browser's history for one tab: following a
/// link drops anything ahead of the current place and adds the new one; going
/// back to a crumb keeps what lies ahead of it, so Forward can return there.
/// </summary>
public sealed class LightboxHistory<T> where T : notnull
{
    private readonly List<T> _entries;

    public LightboxHistory(T root)
    {
        _entries = new List<T> { root };
        Index = 0;
    }

    public IReadOnlyList<T> Entries => _entries;

    public int Index { get; private set; }

    public T Current => _entries[Index];

    public bool CanGoBack => Index > 0;

    public bool CanGoForward => Index < _entries.Count - 1;

    /// <summary>Follow a link to <paramref name="destination"/>. A link to the place already shown changes nothing.</summary>
    public void Push(T destination)
    {
        if (EqualityComparer<T>.Default.Equals(destination, Current)) return;
        _entries.RemoveRange(Index + 1, _entries.Count - Index - 1);
        _entries.Add(destination);
        Index = _entries.Count - 1;
    }

    public void Back()
    {
        if (CanGoBack) Index--;
    }

    public void Forward()
    {
        if (CanGoForward) Index++;
    }

    /// <summary>Jump to the crumb at <paramref name="position"/>, keeping the places after it.</summary>
    public void GoTo(int position)
    {
        if (position >= 0 && position < _entries.Count) Index = position;
    }
}
