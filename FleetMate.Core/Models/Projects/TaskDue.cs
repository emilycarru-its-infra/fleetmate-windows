namespace FleetMate.Core.Models.Projects;

/// <summary>What the Projects lists sort their rows by.</summary>
public enum TaskListColumn { Updated, Due, Title }

/// <summary>
/// The Due column of the Projects lists: the date as it reads, when it counts
/// as overdue, and the sort. Rows with no date come last whichever way the
/// column is sorted, so reversing it never buries the dated rows.
/// </summary>
public static class TaskDue
{
    /// <summary>The date the way the lists show it, "Mar 4, 2026"; empty with none.</summary>
    public static string Label(UnifiedTask task) => task.DueDate is { } due ? due.ToString("MMM d, yyyy") : "";

    /// <summary>Open work whose due day is before <paramref name="today"/>.</summary>
    public static bool IsOverdue(UnifiedTask task, DateTime today) =>
        task.State != TaskState.Closed && task.DueDate is { } due && due.Date < today.Date;

    /// <summary>What the date's tooltip and spoken name say: overdue since the day, or due on it.</summary>
    public static string Description(UnifiedTask task, DateTime today) =>
        task.DueDate is not { } due ? "No due date"
        : IsOverdue(task, today) ? $"Overdue since {due:dddd, MMMM d, yyyy}"
        : $"Due {due:dddd, MMMM d, yyyy}";

    /// <summary>The rows ordered by due date, earliest first or last first; the undated stay at the end, in their order.</summary>
    public static List<T> SortByDue<T>(IEnumerable<T> rows, Func<T, DateTime?> due, bool ascending)
    {
        var list = rows.ToList();
        var dated = list.Where(r => due(r) != null);
        var undated = list.Where(r => due(r) == null);
        var ordered = ascending ? dated.OrderBy(r => due(r)!.Value.Date) : dated.OrderByDescending(r => due(r)!.Value.Date);
        return ordered.Concat(undated).ToList();
    }

    /// <summary>The task list ordered by a column. Updated runs newest first, Due and Title in the order asked for.</summary>
    public static List<UnifiedTask> Sort(IEnumerable<UnifiedTask> tasks, TaskListColumn column, bool ascending) => column switch
    {
        TaskListColumn.Due => SortByDue(tasks, t => t.DueDate, ascending),
        TaskListColumn.Title => (ascending
            ? tasks.OrderBy(t => t.Title, StringComparer.CurrentCultureIgnoreCase)
            : tasks.OrderByDescending(t => t.Title, StringComparer.CurrentCultureIgnoreCase)).ToList(),
        _ => (ascending ? tasks.OrderBy(t => t.UpdatedAt) : tasks.OrderByDescending(t => t.UpdatedAt)).ToList(),
    };

    /// <summary>The direction a column starts in when first picked: titles A to Z, dates the soonest and the newest first.</summary>
    public static bool DefaultAscending(TaskListColumn column) => column != TaskListColumn.Updated;

    /// <summary>
    /// A query's rows ordered by due date. Rows of a tree query stay under their
    /// parent: the siblings at each level are ordered, and each keeps its children.
    /// </summary>
    public static List<QueryRowDisplay> SortRows(IReadOnlyList<QueryRowDisplay> rows, bool ascending)
    {
        var index = 0;
        return Level(rows, ref index, rows.Count == 0 ? 0 : rows[0].Depth, ascending);
    }

    private static List<QueryRowDisplay> Level(IReadOnlyList<QueryRowDisplay> rows, ref int index, int depth, bool ascending)
    {
        var siblings = new List<List<QueryRowDisplay>>();
        while (index < rows.Count && rows[index].Depth >= depth)
        {
            var group = new List<QueryRowDisplay> { rows[index++] };
            var children = Level(rows, ref index, depth + 1, ascending);
            group.AddRange(children);
            siblings.Add(group);
        }
        return SortByDue(siblings, g => g[0].Task.DueDate, ascending).SelectMany(g => g).ToList();
    }
}
