using FleetMate.Core.Models.Projects;
using Xunit;

namespace FleetMate.Tests;

/// <summary>The Projects lists' Due column: its text, when it is overdue and how it sorts.</summary>
public class TaskDueTests
{
    private static readonly DateTime Today = new(2026, 3, 4, 15, 30, 0);

    private static UnifiedTask Task(string title, DateTime? due, TaskState state = TaskState.Open) =>
        new() { Id = title, Title = title, DueDate = due, State = state, UpdatedAt = new DateTime(2026, 3, 1).AddDays(title[0] - 'a') };

    [Fact]
    public void TheDateReadsAbbreviatedAndIsEmptyWithoutOne()
    {
        Assert.Equal("Mar 4, 2026", TaskDue.Label(Task("a", new DateTime(2026, 3, 4))));
        Assert.Equal("", TaskDue.Label(Task("a", null)));
    }

    [Fact]
    public void OverdueMeansAnOpenItemWhoseDayHasPassed()
    {
        Assert.True(TaskDue.IsOverdue(Task("a", new DateTime(2026, 3, 3)), Today));
        Assert.False(TaskDue.IsOverdue(Task("a", new DateTime(2026, 3, 4)), Today));
        Assert.False(TaskDue.IsOverdue(Task("a", new DateTime(2026, 3, 5)), Today));
        Assert.False(TaskDue.IsOverdue(Task("a", null), Today));
        Assert.False(TaskDue.IsOverdue(Task("a", new DateTime(2026, 3, 3), TaskState.Closed), Today));
    }

    [Fact]
    public void TheDescriptionSaysOverdueDueOrNone()
    {
        Assert.StartsWith("Overdue since", TaskDue.Description(Task("a", new DateTime(2026, 3, 3)), Today));
        Assert.StartsWith("Due ", TaskDue.Description(Task("a", new DateTime(2026, 3, 9)), Today));
        Assert.Equal("No due date", TaskDue.Description(Task("a", null), Today));
    }

    [Theory]
    [InlineData(true, "b,c,a,d")]
    [InlineData(false, "c,b,a,d")]
    public void UndatedRowsComeLastInBothDirections(bool ascending, string expected)
    {
        var tasks = new[] { Task("a", null), Task("b", new DateTime(2026, 3, 5)), Task("c", new DateTime(2026, 3, 9)), Task("d", null) };
        var order = TaskDue.Sort(tasks, TaskListColumn.Due, ascending).Select(t => t.Title);
        // a and d have no date: they follow the dated rows in the order they came.
        Assert.Equal(expected, string.Join(",", order));
    }

    [Fact]
    public void SameDayRowsKeepTheirOrderAndTimesOfDayDoNotSplitThem()
    {
        var tasks = new[] { Task("a", new DateTime(2026, 3, 5, 18, 0, 0)), Task("b", new DateTime(2026, 3, 5, 2, 0, 0)), Task("c", new DateTime(2026, 3, 4)) };
        Assert.Equal("c,a,b", string.Join(",", TaskDue.Sort(tasks, TaskListColumn.Due, true).Select(t => t.Title)));
    }

    [Fact]
    public void UpdatedAndTitleSortToo()
    {
        var tasks = new[] { Task("b", null), Task("c", null), Task("a", null) };
        Assert.Equal("c,b,a", string.Join(",", TaskDue.Sort(tasks, TaskListColumn.Updated, false).Select(t => t.Title)));
        Assert.Equal("a,b,c", string.Join(",", TaskDue.Sort(tasks, TaskListColumn.Title, true).Select(t => t.Title)));
        Assert.Equal("c,b,a", string.Join(",", TaskDue.Sort(tasks, TaskListColumn.Title, false).Select(t => t.Title)));
    }

    [Fact]
    public void TreeRowsStayUnderTheirParentWhenSorted()
    {
        QueryRowDisplay Row(string title, DateTime? due, int depth) => new(Task(title, due), depth, false);
        var rows = new[]
        {
            Row("a", new DateTime(2026, 3, 9), 0), Row("a1", new DateTime(2026, 3, 8), 1), Row("a2", new DateTime(2026, 3, 6), 1),
            Row("b", new DateTime(2026, 3, 5), 0), Row("b1", null, 1),
            Row("c", null, 0),
        };
        Assert.Equal("b,b1,a,a2,a1,c", string.Join(",", TaskDue.SortRows(rows, true).Select(r => r.Task.Title)));
        Assert.Equal("a,a1,a2,b,b1,c", string.Join(",", TaskDue.SortRows(rows, false).Select(r => r.Task.Title)));
    }

    [Fact]
    public void NoRowsSortToNoRows() => Assert.Empty(TaskDue.SortRows(Array.Empty<QueryRowDisplay>(), true));
}
