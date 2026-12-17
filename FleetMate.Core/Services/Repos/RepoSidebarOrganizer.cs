namespace FleetMate.Core.Services.Repos;

/// <summary>How the Repos sidebar orders repositories within a group, or the whole list when it is not grouped.</summary>
public enum RepoSidebarSort
{
    Name,
    /// <summary>The order the person set by dragging or Move Up and Move Down (<see cref="RepoSidebarOrder"/>), else by name.</summary>
    Custom,
    /// <summary>Most recent commit on HEAD first.</summary>
    RecentlyChanged,
    /// <summary>Most uncommitted paths first.</summary>
    MostChanges,
    /// <summary>Furthest behind its upstream first.</summary>
    MostBehind,
}

public static class RepoSidebarSortExtensions
{
    public static string Title(this RepoSidebarSort sort) => sort switch
    {
        RepoSidebarSort.RecentlyChanged => "Recently Changed",
        RepoSidebarSort.MostChanges => "Most Changes",
        RepoSidebarSort.MostBehind => "Most Behind",
        RepoSidebarSort.Custom => "Custom Order",
        _ => "Name",
    };
}

/// <summary>
/// One host in the sidebar — Azure DevOps, GitHub, or another — holding its
/// projects or owners, the way checkouts are laid out on disk.
/// </summary>
public sealed record RepoSidebarSection(RepoProvider Provider, IReadOnlyList<RepoRecordGroup> Groups)
{
    public string Id => Provider.Code();
    public string Title => Provider.Title();
    public int RepositoryCount => Groups.Sum(g => g.Records.Count);
}

/// <summary>
/// Builds the Repos sidebar: filter, group by host ▸ project/owner, sort.
/// Pure, so the ordering rules are tested without a view.
/// </summary>
public static class RepoSidebarOrganizer
{
    /// <summary>
    /// Host sections, each with its projects or owners alphabetically, and
    /// repositories inside each ordered by <paramref name="sort"/>. Empty groups
    /// are dropped. Under Custom Order the projects and owners follow
    /// <paramref name="order"/> too (the saved one when none is given).
    /// </summary>
    public static List<RepoSidebarSection> Sections(IEnumerable<RepoRecord> records,
        IReadOnlyDictionary<string, RepoStatus> statuses, RepoSidebarSort sort, string? query = null, RepoSidebarOrder? order = null)
    {
        if (sort == RepoSidebarSort.Custom) order ??= RepoSidebarOrder.Load();
        var groups = RepoRecordGroup.Groups(records, query);
        if (sort == RepoSidebarSort.Custom && order is { Groups.Count: > 0 } custom)
            groups = groups.Select((g, i) => (g, i))
                .OrderBy(p => (int)p.g.Provider)
                .ThenBy(p => custom.GroupRank(p.g.Id) ?? int.MaxValue)
                .ThenBy(p => p.i)
                .Select(p => p.g)
                .ToList();
        var sections = new List<RepoSidebarSection>();
        foreach (var group in groups)
        {
            var sorted = group with { Records = Sorted(group.Records, statuses, sort, order) };
            if (sections.Count > 0 && sections[^1].Provider == group.Provider)
                sections[^1] = sections[^1] with { Groups = sections[^1].Groups.Append(sorted).ToList() };
            else
                sections.Add(new RepoSidebarSection(group.Provider, new[] { sorted }));
        }
        return sections;
    }

    /// <summary>Every match in one list ordered by <paramref name="sort"/>, for the ungrouped sidebar.</summary>
    public static List<RepoRecord> Flat(IEnumerable<RepoRecord> records,
        IReadOnlyDictionary<string, RepoStatus> statuses, RepoSidebarSort sort, string? query = null, RepoSidebarOrder? order = null) =>
        Sorted(RepoRecordGroup.Groups(records, query).SelectMany(g => g.Records).ToList(), statuses, sort, order);

    /// <summary>
    /// Orders by the chosen key, falling back to the name so the order is
    /// stable while statuses load.
    /// </summary>
    public static List<RepoRecord> Sorted(IReadOnlyList<RepoRecord> records,
        IReadOnlyDictionary<string, RepoStatus> statuses, RepoSidebarSort sort, RepoSidebarOrder? order = null)
    {
        RepoStatus? S(RepoRecord r) => statuses.GetValueOrDefault(r.Id);
        if (sort == RepoSidebarSort.Custom) order ??= RepoSidebarOrder.Load();
        var ordered = sort switch
        {
            RepoSidebarSort.Custom => records.OrderBy(r => order!.RepositoryRank(r.Id) ?? int.MaxValue),
            RepoSidebarSort.RecentlyChanged => records.OrderByDescending(r => S(r)?.LastCommitAt ?? DateTimeOffset.MinValue),
            RepoSidebarSort.MostChanges => records.OrderByDescending(r => S(r)?.ChangedCount ?? 0),
            RepoSidebarSort.MostBehind => records.OrderByDescending(r => S(r)?.Behind ?? 0),
            _ => records.OrderBy(_ => 0),
        };
        return ordered
            .ThenBy(r => r.Key.Name, NaturalComparer.Instance)
            .ThenBy(r => r.Key.DisplayName, StringComparer.Ordinal)
            .ToList();
    }
}

/// <summary>
/// The person's own order for the Repos sidebar: repositories by registry id,
/// and projects or owners by group id. Saved per computer with the sidebar's
/// other choices (<see cref="RepoWorkspacePreferences"/>), as FleetMate for Mac
/// keeps it in its defaults. Anything it does not name follows, by name.
/// </summary>
public sealed record RepoSidebarOrder(IReadOnlyList<string> Repositories, IReadOnlyList<string> Groups)
{
    public const string RepositoriesKey = "sidebar.order";
    public const string GroupsKey = "sidebar.groupOrder";

    public static RepoSidebarOrder Empty { get; } = new(Array.Empty<string>(), Array.Empty<string>());

    public bool HasCustomOrder => Repositories.Count > 0 || Groups.Count > 0;

    public int? RepositoryRank(string id) => Rank(Repositories, id);
    public int? GroupRank(string id) => Rank(Groups, id);

    private static int? Rank(IReadOnlyList<string> list, string id)
    {
        for (var i = 0; i < list.Count; i++)
            if (string.Equals(list[i], id, StringComparison.OrdinalIgnoreCase)) return i;
        return null;
    }

    public static RepoSidebarOrder Load() => new(Split(RepoWorkspacePreferences.Read(RepositoriesKey)), Split(RepoWorkspacePreferences.Read(GroupsKey)));

    public void Save()
    {
        RepoWorkspacePreferences.Write(RepositoriesKey, Repositories.Count == 0 ? null : string.Join("\n", Repositories));
        RepoWorkspacePreferences.Write(GroupsKey, Groups.Count == 0 ? null : string.Join("\n", Groups));
    }

    /// <summary>Drops the person's order, so the list goes back to names.</summary>
    public static void Reset()
    {
        RepoWorkspacePreferences.Write(RepositoriesKey, null);
        RepoWorkspacePreferences.Write(GroupsKey, null);
    }

    private static IReadOnlyList<string> Split(string? text) =>
        (text ?? "").Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    /// <summary>
    /// <paramref name="full"/> (every id, in the order shown now) after the run
    /// <paramref name="shown"/> is rearranged to <paramref name="reordered"/>.
    /// Ids outside the run keep their places. Null when the run is not part of
    /// <paramref name="full"/> or nothing moved.
    /// </summary>
    public static List<string>? Rearranged(IReadOnlyList<string> full, IReadOnlyList<string> shown, IReadOnlyList<string> reordered)
    {
        var members = shown.ToHashSet(StringComparer.OrdinalIgnoreCase);
        var places = Enumerable.Range(0, full.Count).Where(i => members.Contains(full[i])).ToList();
        if (places.Count != reordered.Count || shown.SequenceEqual(reordered)) return null;
        var result = full.ToList();
        for (var i = 0; i < places.Count; i++) result[places[i]] = reordered[i];
        return result;
    }

    /// <summary><paramref name="shown"/> with <paramref name="id"/> taken out and put at <paramref name="index"/>, the place of the row it was dropped on.</summary>
    public static List<string> Placed(IReadOnlyList<string> shown, string id, int index)
    {
        var list = shown.ToList();
        var from = list.FindIndex(s => string.Equals(s, id, StringComparison.OrdinalIgnoreCase));
        if (from < 0) return list;
        list.RemoveAt(from);
        list.Insert(Math.Clamp(index, 0, list.Count), id);
        return list;
    }

    /// <summary>Whether <paramref name="id"/> can move <paramref name="offset"/> places within <paramref name="shown"/>.</summary>
    public static bool CanMove(IReadOnlyList<string> shown, string id, int offset)
    {
        var index = shown.ToList().FindIndex(s => string.Equals(s, id, StringComparison.OrdinalIgnoreCase));
        return index >= 0 && index + offset >= 0 && index + offset < shown.Count;
    }

    /// <summary>
    /// Moves a repository within <paramref name="shown"/>, the ids of one run of
    /// the sidebar (a group, or the whole flat list) in the order it shows them,
    /// to <paramref name="index"/>. <paramref name="all"/> is every listed
    /// repository in the order the sidebar shows them now, which becomes the
    /// custom order.
    /// </summary>
    public RepoSidebarOrder MoveRepository(IReadOnlyList<string> all, IReadOnlyList<string> shown, string id, int index) =>
        Rearranged(all, shown, Placed(shown, id, index)) is { } moved ? this with { Repositories = moved } : this;

    /// <summary>Moves a project or owner within its host, the same way.</summary>
    public RepoSidebarOrder MoveGroup(IReadOnlyList<string> all, IReadOnlyList<string> shown, string id, int index) =>
        Rearranged(all, shown, Placed(shown, id, index)) is { } moved ? this with { Groups = moved } : this;

    /// <summary>Move Up (-1) and Move Down (+1) as an index for <see cref="MoveRepository"/> and <see cref="MoveGroup"/>.</summary>
    public static int Target(IReadOnlyList<string> shown, string id, int offset) =>
        shown.ToList().FindIndex(s => string.Equals(s, id, StringComparison.OrdinalIgnoreCase)) + offset;
}
