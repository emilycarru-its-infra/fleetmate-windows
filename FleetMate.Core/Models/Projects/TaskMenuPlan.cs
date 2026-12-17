using FleetMate.Core.Services.Projects;

namespace FleetMate.Core.Models.Projects;

/// <summary>What a card menu item does; the page maps each to its action.</summary>
public enum TaskMenuCommand
{
    Separator,
    Open,
    OpenInBrowser,
    SetState,
    SetPriority,
    SetType,
    SetArea,
    SetPlan,
    AssignTo,
    Reschedule,
    Complete,
    Close,
    CloseAs,
    Reactivate,
    Reopen,
    CreateNewAlike,
    CreateBranch,
    Lock,
    Unlock,
    CopyTitleAndLink,
    CopyLink,
    CopyReference,
    SendToAgent,
    Delete,
    /// <summary>A Reschedule choice; <see cref="TaskMenuEntry.Argument"/> is tomorrow, monday, month or clear.</summary>
    RescheduleTo,
}

/// <summary>One menu line. A submenu's <see cref="Children"/> are fixed lines; option lists load when it opens.</summary>
public sealed record TaskMenuEntry(
    TaskMenuCommand Command,
    string Text,
    string? Argument = null,
    bool Enabled = true,
    bool IsSubmenu = false,
    IReadOnlyList<TaskMenuEntry>? Children = null)
{
    public bool IsSeparator => Command == TaskMenuCommand.Separator;
}

/// <summary>
/// The context menu of a card, a row and a query row: which items, in which
/// order, under which words. It follows the Mac's work item menu (Open, Open in
/// Browser, the field menus, Complete or Close, Create New Alike, Create
/// Branch, Lock, the Copy items, the agent items, Delete), so both apps read
/// alike. Only what a provider can do shows: Azure DevOps items have fields,
/// GitHub issues have close reasons, a lock and Delete.
/// </summary>
public static class TaskMenuPlan
{
    public const string Reschedule = "Reschedule";

    private static readonly TaskMenuEntry Separator = new(TaskMenuCommand.Separator, "");

    /// <summary>The menu for <paramref name="task"/>; <paramref name="states"/> are the quick states of its work item type, when known.</summary>
    public static List<TaskMenuEntry> Build(UnifiedTask task, QuickStates? states = null)
    {
        var devOps = task.Provider == "azdevops" && int.TryParse(task.Id, out _);
        var gitHub = task.Provider == "github";
        var hasLink = !string.IsNullOrEmpty(task.ExternalUrl);
        var plan = new List<TaskMenuEntry>
        {
            new(TaskMenuCommand.Open, "Open"),
            new(TaskMenuCommand.OpenInBrowser, "Open in Browser", Enabled: hasLink),
        };

        if (devOps)
        {
            plan.Add(Separator);
            plan.Add(new(TaskMenuCommand.SetState, "Set State", IsSubmenu: true));
            plan.Add(new(TaskMenuCommand.SetPriority, "Set Priority", IsSubmenu: true));
            plan.Add(new(TaskMenuCommand.SetType, "Set Type", IsSubmenu: true));
            plan.Add(new(TaskMenuCommand.SetArea, "Set Area", IsSubmenu: true));
            plan.Add(new(TaskMenuCommand.SetPlan, "Set Iteration", IsSubmenu: true));
            plan.Add(new(TaskMenuCommand.AssignTo, "Assign To", IsSubmenu: true));
            plan.Add(new(TaskMenuCommand.Reschedule, Reschedule, IsSubmenu: true, Children: new TaskMenuEntry[]
            {
                new(TaskMenuCommand.RescheduleTo, "Tomorrow", "tomorrow"),
                new(TaskMenuCommand.RescheduleTo, "Next Monday", "monday"),
                new(TaskMenuCommand.RescheduleTo, "End of Month", "month"),
                Separator,
                new(TaskMenuCommand.RescheduleTo, "Clear Due Date", "clear", Enabled: task.DueDate != null),
            }));
        }

        if (devOps || gitHub)
        {
            plan.Add(Separator);
            if (task.State != TaskState.Closed)
            {
                if (devOps) plan.Add(new(TaskMenuCommand.Complete, "Complete", states?.Done ?? "Closed"));
                if (devOps) plan.Add(new(TaskMenuCommand.CloseAs, "Close as Completed", states?.Done ?? "Closed"));
                else
                {
                    plan.Add(new(TaskMenuCommand.CloseAs, "Close as Completed", "completed"));
                    plan.Add(new(TaskMenuCommand.CloseAs, "Close as Not Planned", "not_planned"));
                }
            }
            else if (devOps && states?.Reopen is { } reactivate) plan.Add(new(TaskMenuCommand.Reactivate, "Reactivate", reactivate));
            else plan.Add(new(TaskMenuCommand.Reopen, "Reopen", states?.Reopen ?? "Active"));

            plan.Add(Separator);
            plan.Add(new(TaskMenuCommand.CreateNewAlike, "Create New Alike…"));
            plan.Add(devOps
                ? new(TaskMenuCommand.CreateBranch, "Create Branch…", IsSubmenu: true)
                : new(TaskMenuCommand.CreateBranch, "Create Branch…"));
            if (gitHub)
                plan.Add(IsLocked(task)
                    ? new(TaskMenuCommand.Unlock, "Unlock Conversation")
                    : new(TaskMenuCommand.Lock, "Lock Conversation"));
        }

        plan.Add(Separator);
        plan.Add(new(TaskMenuCommand.CopyTitleAndLink, "Copy Title and Link", Enabled: hasLink));
        plan.Add(new(TaskMenuCommand.CopyLink, "Copy Link", Enabled: hasLink));
        plan.Add(new(TaskMenuCommand.CopyReference, "Copy Reference"));
        plan.Add(new(TaskMenuCommand.SendToAgent, "Send to Agent"));
        if (devOps || gitHub)
        {
            plan.Add(Separator);
            plan.Add(new(TaskMenuCommand.Delete, "Delete…"));
        }
        return plan;
    }

    /// <summary>GitHub reports a locked conversation on the issue; the list carries it as metadata.</summary>
    public static bool IsLocked(UnifiedTask task) =>
        string.Equals(TaskBoard.Meta(task, "locked"), "true", StringComparison.OrdinalIgnoreCase);

    /// <summary>Owner, repository and number of a GitHub issue: from its web address, else from the repository the list recorded.</summary>
    public static (string Owner, string Repo, int Number)? IssueOf(UnifiedTask task)
    {
        if (task.Provider != "github") return null;
        if (IssueDetailRules.ParseIssueUrl(task.ExternalUrl) is { } parsed) return parsed;
        return int.TryParse(task.Id, out var number) && TaskBoard.Meta(task, "repository").Split('/') is [var owner, var repo]
            ? (owner, repo, number)
            : null;
    }

    /// <summary>What a work item's reference starts with, as Azure Boards links it.</summary>
    public const string WorkItemPrefix = "AB#";

    /// <summary>What Copy Reference puts on the clipboard: the prefix and number for a work item, owner/repo and number for an issue.</summary>
    public static string Reference(UnifiedTask task)
    {
        if (task.Provider == "azdevops") return WorkItemPrefix + task.Id;
        if (IssueOf(task) is { } issue) return $"{issue.Owner}/{issue.Repo}#{issue.Number}";
        return TaskCardText.CopyId(task);
    }

    /// <summary>The title and its link, one under the other, as the Mac copies them.</summary>
    public static string TitleAndLink(UnifiedTask task) => $"{task.Title}\n{task.ExternalUrl}";
}
