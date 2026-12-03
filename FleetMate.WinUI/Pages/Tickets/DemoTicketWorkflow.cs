using System.Text.Json;
using FleetMate.Core.Models.Tickets;
using FleetMate.Core.Services.Tickets;

namespace FleetMate.WinUI.Pages.Tickets;

/// <summary>
/// A made-up workflow and task list for demo mode, on the first demo ticket
/// only. Everything is fictional; nothing is read from or sent to a service,
/// and every change is refused with the same plain sentence.
/// </summary>
public sealed class DemoTicketWorkflow : ITicketWorkflowApi, ITicketWorkflowAssignmentApi, ITicketWorkflowCatalog
{
    public const int TicketId = 204811;
    private const string Refusal = "Demo data can't be changed.";

    public static DemoTicketWorkflow Instance { get; } = new();

    private static readonly TdxTicketWorkflow Workflow = new()
    {
        Id = 7001,
        WorkflowConfigurationId = 310,
        Name = "Laptop repair approval",
        Description = "Checks the fault, gets approval for any parts, then books the repair.",
        StartDateUtc = DateTime.UtcNow.AddDays(-2),
        CurrentStepIds = new() { "step-parts", "step-loaner" },
        Steps = new()
        {
            new() { Id = "step-triage", Name = "Triage the fault", TypeName = "Task", TypeDescription = "A person does a piece of work." },
            new()
            {
                Id = "step-parts", Name = "Approve replacement parts", TypeName = "Approval",
                TypeDescription = "A person approves or rejects.", Description = "The wireless card and battery are on the quote.",
                IsCurrent = true,
            },
            new()
            {
                Id = "step-loaner", Name = "Arrange a loaner laptop", TypeName = "Task",
                TypeDescription = "A person does a piece of work.", Description = "Offer a loaner while the repair is booked.",
                IsCurrent = true, IsInError = true,
            },
            new() { Id = "step-book", Name = "Book the repair", TypeName = "Task" },
        },
    };

    private static readonly Dictionary<string, TdxWorkflowStepAction[]> Actions = new()
    {
        ["step-parts"] = new TdxWorkflowStepAction[]
        {
            new() { Id = "approve", Name = "Approve", Tooltip = "Approve the replacement parts." },
            new() { Id = "reject", Name = "Reject", Tooltip = "Reject the quote and close the request." },
            new() { Id = "more", Name = "Ask for More Detail" },
        },
        ["step-loaner"] = new TdxWorkflowStepAction[]
        {
            new() { Id = "retry", Name = "Retry" },
            new() { Id = "skip", Name = "Skip This Step", Tooltip = "Carry on without a loaner." },
        },
    };

    private static readonly TdxWorkflowChoice[] Choices =
    {
        new(310, "Laptop repair approval", "Checks the fault, gets approval for parts, then books the repair."),
        new(311, "Standard hardware request"),
        new(312, "Software licence request", "Routes a licence request to the licensing group."),
    };

    public Task<TdxTicketWorkflow?> GetTicketWorkflowAsync(int ticketId, CancellationToken ct = default) =>
        Task.FromResult(ticketId == TicketId ? Workflow : null);

    public Task<IReadOnlyList<TdxWorkflowStepAction>> GetWorkflowStepActionsAsync(int ticketId, string stepId, CancellationToken ct = default) =>
        Task.FromResult<IReadOnlyList<TdxWorkflowStepAction>>(
            ticketId == TicketId && Actions.TryGetValue(stepId, out var list) ? list : Array.Empty<TdxWorkflowStepAction>());

    public Task<TdxWorkflowActionResult> PerformWorkflowActionAsync(int ticketId, TdxWorkflowApproveRequest request, CancellationToken ct = default) =>
        throw new TdxWorkflowException(Refusal);

    public Task<TdxTicket?> AssignTicketWorkflowAsync(int ticketId, int newWorkflowId, bool allowRemoveExisting, CancellationToken ct = default) =>
        throw new TdxWorkflowException(Refusal);

    public Task<IReadOnlyList<TdxWorkflowChoice>> GetAssignableWorkflowsAsync(int ticketId, CancellationToken ct = default) =>
        Task.FromResult<IReadOnlyList<TdxWorkflowChoice>>(Choices);
}

/// <summary>Made-up tasks and activity for the first demo ticket; see <see cref="DemoTicketWorkflow"/>.</summary>
public sealed class DemoTicketTasks : ITicketTaskApi
{
    private const string Refusal = "Demo data can't be changed.";

    public static DemoTicketTasks Instance { get; } = new();

    /// <summary>Task templates the apply dialog offers in demo mode.</summary>
    public static IReadOnlyList<TaskTemplateChoice> Templates { get; } = new[]
    {
        new TaskTemplateChoice(41, "New laptop build checklist"),
        new TaskTemplateChoice(42, "Leaver equipment return"),
        new TaskTemplateChoice(43, "Classroom AV inspection"),
    };

    private static readonly DateTimeOffset Now = DateTimeOffset.UtcNow;

    private static readonly TdxTicketTask[] Tasks =
    {
        new()
        {
            Id = 9001, TicketId = DemoTicketWorkflow.TicketId, TypeId = 1, Order = 1, Title = "Back up the user's files",
            Description = "Copy the Documents and Desktop folders to the shared backup location.",
            IsActive = true, PercentComplete = 100, CompletedDate = Now.AddHours(-20), CompletedFullName = "Jordan Lee",
            StartDate = Now.AddDays(-2), EndDate = Now.AddDays(-1), EstimatedMinutes = 30, ActualMinutes = 25,
            ResponsibleFullName = "Jordan Lee", ResponsibleUid = new Guid(11, 0, 0, new byte[8]),
        },
        new()
        {
            Id = 9002, TicketId = DemoTicketWorkflow.TicketId, TypeId = 1, Order = 2, Title = "Reproduce the Wi-Fi drop",
            Description = "<p>Sleep and wake the laptop on the <strong>campus network</strong> and note when the connection drops.</p><ol><li>Close the lid for a minute</li><li>Open it and watch <code>netsh wlan show interfaces</code></li></ol>",
            IsActive = true, PercentComplete = 60, StartDate = Now.AddDays(-1), EndDate = Now.AddDays(1),
            EstimatedMinutes = 90, ActualMinutes = 45, ResponsibleFullName = "Jordan Lee", ResponsibleUid = new Guid(11, 0, 0, new byte[8]),
            ResponsibleGroupName = "Endpoint Team", ResponsibleGroupId = 21,
        },
        new()
        {
            Id = 9003, TicketId = DemoTicketWorkflow.TicketId, TypeId = 1, Order = 3, Title = "Update the wireless driver",
            IsActive = false, PercentComplete = 0, PredecessorId = 9002, PredecessorTitle = "Reproduce the Wi-Fi drop",
            EstimatedMinutes = 20, ResponsibleGroupName = "Endpoint Team", ResponsibleGroupId = 21, NotifyResponsible = true,
        },
        new()
        {
            Id = 9004, TicketId = DemoTicketWorkflow.TicketId, TypeId = 3, Order = 4, Title = "Approve replacement parts",
            Description = "Created by the Laptop repair approval workflow.", IsActive = true, PercentComplete = 25,
            ResponsibleFullName = "Sam Patel", ResponsibleUid = new Guid(12, 0, 0, new byte[8]),
        },
        new()
        {
            Id = 9005, TicketId = DemoTicketWorkflow.TicketId, TypeId = 2, Order = 5, Title = "Replace the battery",
            IsActive = true, PercentComplete = 0, ResponsibleGroupName = "Endpoint Team", ResponsibleGroupId = 21,
        },
    };

    public Task<IReadOnlyList<TdxTicketTask>> GetTasksAsync(int ticketId, bool eligiblePredecessorsOnly = false, CancellationToken ct = default) =>
        Task.FromResult<IReadOnlyList<TdxTicketTask>>(
            ticketId != DemoTicketWorkflow.TicketId
                ? Array.Empty<TdxTicketTask>()
                : eligiblePredecessorsOnly ? Tasks.Where(t => t.IsStandard).ToArray() : Tasks);

    public Task<(TdxTicketTask Task, JsonElement Raw)> GetTaskAsync(int ticketId, int taskId, CancellationToken ct = default)
    {
        var task = Tasks.FirstOrDefault(t => t.Id == taskId) ?? throw new TdxTicketTaskException("That task was not found.", 404);
        return Task.FromResult((task, JsonDocument.Parse("{}").RootElement.Clone()));
    }

    public Task<IReadOnlyList<TdxFeedEntry>> GetTaskFeedAsync(int ticketId, int taskId, CancellationToken ct = default)
    {
        var entries = new List<TdxFeedEntry>();
        if (taskId == 9002)
        {
            entries.Add(new()
            {
                Id = 1, CreatedFullName = "Jordan Lee", CreatedDate = DateTime.UtcNow.AddHours(-26),
                Body = "<p>Dropped twice after waking from sleep. Both times the adapter reported <em>no network</em> for about ten seconds.</p><ul><li>First drop at 09:12</li><li>Second drop at 09:40</li></ul>",
            });
            entries.Add(new()
            {
                Id = 2, CreatedFullName = "Jordan Lee", CreatedDate = DateTime.UtcNow.AddHours(-4), IsPrivate = true,
                Body = "Reproduced on the docking station too. The driver is two releases behind.",
            });
        }
        return Task.FromResult<IReadOnlyList<TdxFeedEntry>>(entries);
    }

    public Task<TdxFeedEntry> PostTaskFeedAsync(int ticketId, int taskId, TdxTicketTaskFeedRequest request, CancellationToken ct = default) =>
        throw new TdxTicketTaskException(Refusal);

    public Task<TdxTicketTask> CreateTaskAsync(int ticketId, IDictionary<string, object?> body, CancellationToken ct = default) =>
        throw new TdxTicketTaskException(Refusal);

    public Task<TdxTicketTask> UpdateTaskAsync(int ticketId, int taskId, IDictionary<string, object?> body, CancellationToken ct = default) =>
        throw new TdxTicketTaskException(Refusal);

    public Task DeleteTaskAsync(int ticketId, int taskId, CancellationToken ct = default) =>
        throw new TdxTicketTaskException(Refusal);

    public Task<IReadOnlyList<TdxTicketTask>> ApplyTaskTemplateAsync(int ticketId, TdxApplyTaskTemplateRequest request, CancellationToken ct = default) =>
        throw new TdxTicketTaskException(Refusal);

    public Task<IReadOnlyList<TdxPerson>> SearchPeopleAsync(string text, CancellationToken ct = default) =>
        DemoSearchAsync(text, ct);

    private static async Task<IReadOnlyList<TdxPerson>> DemoSearchAsync(string text, CancellationToken ct) =>
        await DemoTicketPeople.Instance.SearchAsync(text, 8, ct);

    public Task<IReadOnlyList<TdxGroup>> SearchGroupsAsync(string text, CancellationToken ct = default) =>
        Task.FromResult<IReadOnlyList<TdxGroup>>(new TdxGroup[]
        {
            new() { Id = 21, Name = "Endpoint Team" },
            new() { Id = 22, Name = "Network" },
            new() { Id = 23, Name = "Service Desk" },
        }.Where(g => g.Name!.Contains(text, StringComparison.OrdinalIgnoreCase)).ToArray());

    public Task<TdxPerson?> GetMeAsync(CancellationToken ct = default) => Task.FromResult<TdxPerson?>(null);
}
