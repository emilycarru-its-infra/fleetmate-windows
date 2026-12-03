using FleetMate.Core.Services.Tickets;

namespace FleetMate.Core.Models.Tickets;

/// <summary>An action button: one action TeamDynamix offered on one step.</summary>
public sealed record WorkflowActionItem(int TicketId, string StepId, string StepName, string ActionId, string Name, string? Tooltip)
{
    public string WithCommentHeader => TicketWorkflowRows.WithCommentHeader(Name);

    /// <summary>The button's tooltip: what the action does, then how to add a comment.</summary>
    public string ButtonTooltip => TicketWorkflowRows.ButtonTooltip(Name, Tooltip);
}

/// <summary>An active step as the Workflow section draws it.</summary>
public sealed record WorkflowStepItem(
    string Name, string? TypeName, string? TypeDescription, string? Description,
    bool IsInError, string? Note, IReadOnlyList<WorkflowActionItem> Actions)
{
    public bool HasTypeName => !string.IsNullOrWhiteSpace(TypeName);
    public bool HasDescription => !string.IsNullOrWhiteSpace(Description);
    public bool HasNote => !string.IsNullOrWhiteSpace(Note);
}

/// <summary>What the Workflow section says, and the rows it draws, for both apps.</summary>
public static class TicketWorkflowRows
{
    public static string WithCommentHeader(string actionName) => $"{actionName} with Comment…";

    public static string ButtonTooltip(string actionName, string? tooltip) => tooltip == null
        ? $"{actionName} now. Right-click to add a comment."
        : $"{tooltip}\nRight-click to add a comment.";

    /// <summary>The rows for a snapshot, one per active step, actions in the order TeamDynamix gave them.</summary>
    public static IReadOnlyList<WorkflowStepItem> From(TicketWorkflowSnapshot snapshot) =>
        snapshot.ActiveSteps.Select(view => new WorkflowStepItem(
            view.Step.DisplayName,
            Blank(view.Step.TypeName),
            Blank(view.Step.TypeDescription),
            Blank(view.Step.Description),
            view.Step.IsInError,
            view.ActionsNote,
            view.Actions.Select(a => new WorkflowActionItem(
                snapshot.TicketId, view.Step.Id, view.Step.DisplayName, a.Id, a.DisplayName, Blank(a.Tooltip))).ToList()))
        .ToList();

    private static string? Blank(string? text) => string.IsNullOrWhiteSpace(text) ? null : text.Trim();
}
