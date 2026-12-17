using FleetMate.Core.Models.Projects;
using FleetMate.Core.Services.Projects;
using Xunit;

namespace FleetMate.Tests;

/// <summary>The card menu's items, order and wording.</summary>
public class TaskMenuPlanTests
{
    private static UnifiedTask WorkItem(TaskState state = TaskState.Open, DateTime? due = null) => new()
    {
        Id = "101", Provider = "azdevops", Title = "Renew certificates", State = state, DueDate = due,
        ExternalUrl = "https://devops.example.edu/Campus/_workitems/edit/101",
    };

    private static UnifiedTask Issue(TaskState state = TaskState.Open, bool locked = false) => new()
    {
        Id = "17", Provider = "github", Title = "Sync fails", State = state,
        ExternalUrl = "https://github.com/example-org/sync-tool/issues/17",
        Metadata = new() { ["locked"] = locked ? "true" : "false" },
    };

    private static List<string> Texts(IEnumerable<TaskMenuEntry> plan) =>
        plan.Select(e => e.IsSeparator ? "-" : e.Text).ToList();

    [Fact]
    public void AWorkItemMenuFollowsTheMacOrder()
    {
        var plan = TaskMenuPlan.Build(WorkItem());
        Assert.Equal(new[]
        {
            "Open", "Open in Browser", "-",
            "Set State", "Set Priority", "Set Type", "Set Area", "Set Iteration", "Assign To", "Reschedule", "-",
            "Complete", "Close as Completed", "-",
            "Create New Alike…", "Create Branch…", "-",
            "Copy Title and Link", "Copy Link", "Copy Reference", "Send to Agent", "-",
            "Delete…",
        }, Texts(plan));
    }

    [Fact]
    public void AnIssueMenuHasNoFieldMenusButCloseReasonsAndALock()
    {
        var plan = TaskMenuPlan.Build(Issue());
        Assert.Equal(new[]
        {
            "Open", "Open in Browser", "-",
            "Close as Completed", "Close as Not Planned", "-",
            "Create New Alike…", "Create Branch…", "Lock Conversation", "-",
            "Copy Title and Link", "Copy Link", "Copy Reference", "Send to Agent", "-",
            "Delete…",
        }, Texts(plan));
    }

    [Fact]
    public void ALockedIssueOffersUnlock()
    {
        var plan = TaskMenuPlan.Build(Issue(locked: true));
        Assert.Contains(plan, e => e.Command == TaskMenuCommand.Unlock && e.Text == "Unlock Conversation");
        Assert.DoesNotContain(plan, e => e.Command == TaskMenuCommand.Lock);
    }

    [Fact]
    public void AClosedItemOffersReopenOrReactivate()
    {
        Assert.Contains(TaskMenuPlan.Build(Issue(TaskState.Closed)), e => e.Command == TaskMenuCommand.Reopen && e.Text == "Reopen");
        Assert.DoesNotContain(TaskMenuPlan.Build(Issue(TaskState.Closed)), e => e.Command == TaskMenuCommand.CloseAs);

        var states = WorkItemDetailRules.QuickStatesFor(new[] { "New", "Active", "Closed" }, "Closed");
        var reactivate = TaskMenuPlan.Build(WorkItem(TaskState.Closed), states).Single(e => e.Command == TaskMenuCommand.Reactivate);
        Assert.Equal("Reactivate", reactivate.Text);
        Assert.Equal("Active", reactivate.Argument);
        Assert.Equal("Reopen", TaskMenuPlan.Build(WorkItem(TaskState.Closed)).Single(e => e.Command is TaskMenuCommand.Reopen).Text);
    }

    [Fact]
    public void CompleteUsesTheTypesDoneState()
    {
        var states = WorkItemDetailRules.QuickStatesFor(new[] { "To Do", "Doing", "Done" }, "Doing");
        var plan = TaskMenuPlan.Build(WorkItem(), states);
        Assert.Equal("Done", plan.Single(e => e.Command == TaskMenuCommand.Complete).Argument);
    }

    [Fact]
    public void RescheduleHasItsChoicesAndClearsOnlyADueDate()
    {
        var without = TaskMenuPlan.Build(WorkItem()).Single(e => e.Command == TaskMenuCommand.Reschedule);
        Assert.Equal(new[] { "Tomorrow", "Next Monday", "End of Month", "-", "Clear Due Date" }, Texts(without.Children!));
        Assert.False(without.Children!.Last().Enabled);

        var with = TaskMenuPlan.Build(WorkItem(due: new DateTime(2026, 3, 10))).Single(e => e.Command == TaskMenuCommand.Reschedule);
        Assert.True(with.Children!.Last().Enabled);
    }

    [Fact]
    public void WithoutALinkTheLinkItemsAreDisabled()
    {
        var task = WorkItem();
        task.ExternalUrl = null;
        var plan = TaskMenuPlan.Build(task);
        Assert.All(plan.Where(e => e.Command is TaskMenuCommand.OpenInBrowser or TaskMenuCommand.CopyLink or TaskMenuCommand.CopyTitleAndLink),
            e => Assert.False(e.Enabled));
        Assert.True(plan.Single(e => e.Command == TaskMenuCommand.CopyReference).Enabled);
    }

    [Fact]
    public void AnotherProviderGetsOnlyTheGeneralItems()
    {
        var plan = TaskMenuPlan.Build(new UnifiedTask { Id = "3", Provider = "gitea", Title = "Fix", ExternalUrl = "https://git.example.edu/a/b/issues/3" });
        Assert.Equal(new[] { "Open", "Open in Browser", "-", "Copy Title and Link", "Copy Link", "Copy Reference", "Send to Agent" }, Texts(plan));
    }

    [Fact]
    public void ReferencesNameTheItem()
    {
        Assert.Equal(TaskMenuPlan.WorkItemPrefix + "101", TaskMenuPlan.Reference(WorkItem()));
        Assert.Equal("example-org/sync-tool#17", TaskMenuPlan.Reference(Issue()));
        var demo = new UnifiedTask { Id = "8", Provider = "github", Metadata = new() { ["repository"] = "example-org/sync-tool" } };
        Assert.Equal("example-org/sync-tool#8", TaskMenuPlan.Reference(demo));
        Assert.Equal("#9", TaskMenuPlan.Reference(new UnifiedTask { Id = "9", Provider = "gitea" }));
    }

    [Fact]
    public void TheTitleAndLinkCopyTogether() =>
        Assert.Equal("Renew certificates\nhttps://devops.example.edu/Campus/_workitems/edit/101", TaskMenuPlan.TitleAndLink(WorkItem()));
}
