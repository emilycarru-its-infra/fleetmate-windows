using FleetMate.Core.Services.Tickets;

namespace FleetMate.Core.Models.Tickets;

/// <summary>One task in the list.</summary>
public sealed record TicketTaskItem(TdxTicketTask Task)
{
    public int Id => Task.Id;
    public string Title => Task.DisplayTitle;
    public int Percent => Math.Clamp(Task.PercentComplete, 0, 100);
    public double PercentValue => Percent;
    public string PercentText => $"{Percent}%";
    public string State => TicketTaskFormat.State(Task);
    public string Responsibility => TicketTaskFormat.Responsibility(Task);
    public string TypeLabel => TicketTaskFormat.TypeLabel(Task.Type);

    /// <summary>The second line of a row: where it stands, and who it is with.</summary>
    public string Subtitle => $"{State}  ·  {Responsibility}";

    /// <summary>Standard tasks carry no badge; the others say what they are.</summary>
    public bool ShowsTypeBadge => !Task.IsStandard;

    public string? TypeTooltip => TicketTaskInput.RestrictionNote(Task.Type);
    public string AccessibleName => $"{Title}, {TypeLabel}, {Percent} percent, {State}, {Responsibility}";
}

/// <summary>The selected task's details as lines of plain text; a line that is null is not shown.</summary>
public sealed record TicketTaskDetail(TdxTicketTask Task)
{
    public string Title => Task.DisplayTitle;

    public string TypeLine => Task.Order > 0
        ? $"{TicketTaskFormat.TypeLabel(Task.Type)} · #{Task.Order}"
        : TicketTaskFormat.TypeLabel(Task.Type);

    public string StateLine => $"{TicketTaskFormat.State(Task)} · {Math.Clamp(Task.PercentComplete, 0, 100)}% complete"
                               + (Task.DetectedConflictCount > 0 ? $" · {Task.DetectedConflictCount} scheduling conflict(s)" : "");

    public string ResponsibleLine => $"Responsible: {TicketTaskFormat.Responsibility(Task)}";
    public string? DatesLine => TicketTaskFormat.Dates(Task);
    public string? EffortLine => TicketTaskFormat.Effort(Task);

    public string? PredecessorLine => Task.PredecessorId > 0
        ? $"After: {(string.IsNullOrWhiteSpace(Task.PredecessorTitle) ? $"task {Task.PredecessorId}" : Task.PredecessorTitle!.Trim())}"
          + (Task.IsActive ? "" : " (not complete yet, so this task is inactive)")
        : null;

    public string? DescriptionText => TicketTaskFormat.PlainText(Task.Description) is { Length: > 0 } d ? d : null;
    /// <summary>The description as TeamDynamix holds it, for the formatted view; null when there is none.</summary>
    public string? DescriptionHtml => DescriptionText is null ? null : Task.Description;
    public string? RestrictionLine => TicketTaskInput.RestrictionNote(Task.Type);

    /// <summary>Set when the task waits on its predecessor: it takes a comment, not progress.</summary>
    public string? WaitingLine => TicketTaskController.WaitingOnPredecessor(Task);

    /// <summary>Only standard tasks can be edited or deleted.</summary>
    public bool CanEditOrDelete => Task.IsStandard;

    public bool ShowsComplete => !Task.IsComplete;
}
