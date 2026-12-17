using FleetMate.Core.Services.Projects;

namespace FleetMate.Core.Models.Projects;

/// <summary>
/// Demo mode's task detail: the full work item and issue the Projects detail
/// opens on, with a discussion, relations and an attachment. Everything is
/// made up; addresses use example.* domains.
/// </summary>
public static class TaskDetailDemoData
{
    public static readonly string[] States = { "New", "Active", "Resolved", "Closed" };

    public static readonly DevOpsMember[] Members =
    {
        new("Avery Quinn", "avery.quinn@example.edu"), new("Jordan Lee", "jordan.lee@example.edu"),
        new("Sam Rivera", "sam.rivera@example.edu"), new("Taylor Brooks", "taylor.brooks@example.edu"),
    };

    public static readonly string[] Areas =
    {
        @"Campus\Devices\Printers", @"Campus\Devices\Kiosks", @"Campus\Network", @"Campus\Identity", @"Campus\Service Desk",
    };

    public static readonly string[] Iterations = { @"Campus\Sprint 13", @"Campus\Sprint 14", @"Campus\Sprint 15" };

    public static readonly string[] OwnNames = { "Avery Quinn", "avery.quinn@example.edu" };

    /// <summary>A work item as the detail loads it. An id that is not in the demo list still gets a plain item.</summary>
    public static WorkItemDetail WorkItem(int id, DateTime nowUtc)
    {
        var item = ProjectsDemoData.WorkItems(nowUtc).FirstOrDefault(w => w.Id == id) ?? ProjectsDemoData.WorkItems(nowUtc)[0];
        var f = item.Fields;
        var web = $"{ProjectsDemoData.Organization}/{ProjectsDemoData.Project}/_workitems/edit/{item.Id}";
        var relations = new List<WorkItemRelationInfo>
        {
            new(WorkItemRelationKind.Parent, "System.LinkTypes.Hierarchy-Reverse", $"{ProjectsDemoData.Organization}/_apis/wit/workItems/105", "Parent", null),
            new(WorkItemRelationKind.Related, "System.LinkTypes.Related", $"{ProjectsDemoData.Organization}/_apis/wit/workItems/102", "Related", null),
            new(WorkItemRelationKind.Child, "System.LinkTypes.Hierarchy-Forward", $"{ProjectsDemoData.Organization}/_apis/wit/workItems/104", "Child", null),
            new(WorkItemRelationKind.Artifact, "ArtifactLink", "vstfs:///Git/Ref/demo%2Frepo%2FGBfeature%252Fcertificates", "Branch", null),
            new(WorkItemRelationKind.Artifact, "ArtifactLink", "vstfs:///Git/PullRequestId/demo%2Frepo%2F31", "Pull Request", "Renews the lab certificates"),
            new(WorkItemRelationKind.Attachment, "AttachedFile", $"{ProjectsDemoData.Organization}/_apis/wit/attachments/00000000-0000-0000-0000-000000000001", "certificate-report.txt", null),
        };
        return new WorkItemDetail
        {
            Id = item.Id,
            Title = f.Title ?? "",
            State = f.State ?? "New",
            Reason = f.State == "Active" ? "Implementation started" : null,
            Type = f.WorkItemType ?? "Task",
            Project = ProjectsDemoData.Project,
            AssignedTo = f.AssignedTo?.DisplayName,
            AssignedToUniqueName = f.AssignedTo?.UniqueName,
            AreaPath = f.AreaPath,
            IterationPath = f.IterationPath,
            Tags = f.Tags,
            Priority = f.Priority,
            DueDate = f.DueDate,
            Description = "<p>Three of the lab printers report an expired certificate and stop accepting jobs.</p>"
                + "<p>Renew the certificates, push the new ones to the printers and confirm a test page prints from each lab.</p>",
            AcceptanceCriteria = f.WorkItemType == "User Story" ? "<p>Every library laptop joins the new profile on its next sync.</p>" : null,
            OriginalEstimate = 6,
            RemainingWork = 3.5,
            CompletedWork = 2.5,
            BoardColumn = "Doing",
            Created = f.CreatedDate,
            CreatedBy = "Jordan Lee",
            Changed = f.ChangedDate,
            ChangedBy = "Avery Quinn",
            StateChanged = f.ChangedDate?.AddHours(-3),
            WebUrl = web,
            Relations = relations,
        };
    }

    public static WorkItemDetail Parent(DateTime nowUtc) => WorkItem(105, nowUtc);

    public static List<WorkItemDiscussionComment> Discussion(DateTime nowUtc) => new()
    {
        new()
        {
            Id = 2, Author = "Avery Quinn", AuthorUniqueName = "avery.quinn@example.edu", Created = nowUtc.AddHours(-2),
            Text = "<p>Certificates are renewed. Pushing them to the two remaining printers now.</p>",
            Reactions = new() { new("like", 1, false) },
        },
        new()
        {
            Id = 1, Author = "Jordan Lee", AuthorUniqueName = "jordan.lee@example.edu", Created = nowUtc.AddDays(-1),
            Text = "<p>@Avery Quinn can you take the printer certificates?</p>",
            Reactions = new() { new("heart", 2, true), new("hooray", 1, false) },
        },
    };

    public static List<CodeLinkCandidate> Branches() => new()
    {
        new("branch", "feature/certificates", "feature/certificates", "Updated 2 hours ago"),
        new("branch", "main", "main", "Default branch"),
        new("branch", "fix/kiosk-update", "fix/kiosk-update", "Updated 3 days ago"),
    };

    public static List<CodeLinkCandidate> Commits() => new()
    {
        new("commit", "9f3c2a1b7d", "Renew the lab printer certificates", "Jordan Lee · 2 hours ago"),
        new("commit", "4be81c0d52", "Document the printer certificate steps", "Avery Quinn · yesterday"),
    };

    public static List<CodeLinkCandidate> PullRequests() => new()
    {
        new("pr", "31", "Renew the lab printer certificates", "Jordan Lee · Active"),
    };

    public static readonly DevOpsRepository[] Repositories =
    {
        new("00000000-0000-0000-0000-0000000000a1", "device-config", "00000000-0000-0000-0000-0000000000b1", ProjectsDemoData.Project),
        new("00000000-0000-0000-0000-0000000000a2", "lab-scripts", "00000000-0000-0000-0000-0000000000b1", ProjectsDemoData.Project),
    };

    /// <summary>The GitHub issue the detail opens on for a demo issue number.</summary>
    public static GitHubIssueDetail Issue(string owner, string repo, int number, DateTime nowUtc)
    {
        var summary = ProjectsDemoData.Issues(nowUtc).FirstOrDefault(i => i.Number == number) ?? ProjectsDemoData.Issues(nowUtc)[0];
        return new GitHubIssueDetail
        {
            Id = 9000 + number,
            NodeId = $"demo-{number}",
            Number = summary.Number,
            Title = summary.Title,
            Body = "The sync tool stops with an access error when the cache folder is read-only.\n\n"
                + "**Steps**\n\n1. Mark the cache folder read-only.\n2. Run a sync.\n\n"
                + "Expected: a clear message and the sync continues without the cache.",
            State = "open",
            HtmlUrl = summary.WebUrl,
            Milestone = new GitHubMilestone { Number = 3, Title = "Spring release", DueOn = nowUtc.AddDays(21) },
            Assignees = new() { new GitHubUser { Id = 1, Login = ProjectsDemoData.Viewer } },
            Labels = new()
            {
                new GitHubLabelDetail { Name = "bug", Color = "d73a4a" },
                new GitHubLabelDetail { Name = "good first issue", Color = "7057ff" },
            },
            CreatedAt = nowUtc.AddDays(-6),
            UpdatedAt = summary.UpdatedAt,
            User = new GitHubUser { Id = 2, Login = "jordan-lee" },
        };
    }

    public static List<GitHubComment> IssueComments(DateTime nowUtc) => new()
    {
        new()
        {
            Id = 1, NodeId = "demo-comment-1", User = new GitHubUser { Id = 2, Login = "jordan-lee" }, CreatedAt = nowUtc.AddDays(-2),
            Body = "I can reproduce this on a clean install.",
            Reactions = new() { new("THUMBS_UP", 2, true), new("HEART", 1, false) },
        },
        new()
        {
            Id = 2, NodeId = "demo-comment-2", User = new GitHubUser { Id = 1, Login = ProjectsDemoData.Viewer }, CreatedAt = nowUtc.AddHours(-6),
            Body = "A fix is in progress. The cache will fall back to a temporary folder.",
            Reactions = new() { new("HOORAY", 1, false) },
        },
    };
}
