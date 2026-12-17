using System.Globalization;

namespace FleetMate.Core.Models.Tickets;

/// <summary>A predecessor choice in the task editor; Id 0 is "None".</summary>
public sealed record TaskPredecessorChoice(int Id, string Name)
{
    public override string ToString() => Name;
}

/// <summary>One activity entry of a task: its text as plain text in <see cref="Body"/>, and the HTML it came from in <see cref="Html"/> for the formatted view.</summary>
public sealed record TaskFeedItem(string Author, string When, string Body, bool IsPrivate, IReadOnlyList<TaskFeedItem> Replies)
{
    public string Html { get; init; } = "";

    public static TaskFeedItem From(TdxFeedEntry entry) => new(
        string.IsNullOrWhiteSpace(entry.CreatedFullName) ? "Someone" : entry.CreatedFullName!.Trim(),
        entry.CreatedDate.Year > 1900 ? entry.CreatedDate.ToLocalTime().ToString("MMM d, yyyy 'at' h:mm tt", CultureInfo.CurrentCulture) : "",
        TicketTaskFormat.PlainText(entry.Body),
        entry.IsPrivate,
        entry.ReplyList.OrderBy(r => r.CreatedDate).Select(From).ToList())
    {
        Html = entry.Body ?? "",
    };
}

/// <summary>The task start-date choices Apply Template offers, with the words the dialog uses.</summary>
public sealed record TaskTemplateStartOption(TaskTemplateStartDate Value, string Label)
{
    public override string ToString() => Label;
}

/// <summary>
/// What the task surfaces say and accept, with no UI behind it: the words of
/// the confirmations, how typed progress, dates and minutes are read, and how
/// the task editor's form becomes the values that are sent. Both apps use
/// these, so a confirmation never reads differently in one of them.
/// </summary>
public static class TicketTaskInput
{
    /// <summary>What a non-standard task allows, for its badge and details.</summary>
    public static string? RestrictionNote(TicketTaskType type) => type switch
    {
        TicketTaskType.Workflow =>
            "A workflow task is a step of the ticket's workflow. Its progress can be updated here; completing it can advance the workflow. It cannot be added, edited or deleted as a task.",
        TicketTaskType.MaintenanceActivity =>
            "A maintenance activity is scheduled by TeamDynamix. Its progress can be updated here; it cannot be added, edited or deleted as a task.",
        TicketTaskType.Standard => null,
        _ => "TeamDynamix did not say what kind of task this is, so only its progress can be updated here.",
    };

    /// <summary>A whole number from 0 to 100, nothing else.</summary>
    public static bool TryReadPercent(string? text, out int percent) =>
        int.TryParse((text ?? "").Trim().TrimEnd('%').Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out percent)
        && percent is >= 0 and <= 100;

    /// <summary>The confirmation before a task is completed.</summary>
    public static string CompletePrompt(TdxTicketTask task, int ticketId)
    {
        var prompt = $"Complete “{task.DisplayTitle}” on ticket #{ticketId}? Its progress is set to 100%.";
        if (task.Type == TicketTaskType.Workflow) prompt += "\n\nCompleting a workflow task can advance the ticket's workflow.";
        return prompt;
    }

    /// <summary>The confirmation before a task is deleted.</summary>
    public static string DeletePrompt(TdxTicketTask task, int ticketId) =>
        $"Delete the task “{task.DisplayTitle}” from ticket #{ticketId}?\n\nThis cannot be undone.";

    /// <summary>The confirmation before a task template is applied; removal adds its warning.</summary>
    public static string ApplyTemplatePrompt(string templateName, int ticketId, bool removeExisting)
    {
        var prompt = $"Apply the task template “{templateName}” to ticket #{ticketId}?";
        if (removeExisting)
            prompt += "\n\nThe ticket's existing tasks will be removed first. Removed tasks cannot be restored. "
                      + "TeamDynamix only removes them if you are allowed to delete tasks; otherwise they are kept.";
        return prompt;
    }

    public static string ApplyTemplateTitle(bool removeExisting) => removeExisting ? "Remove tasks and apply template" : "Apply task template";

    public static IReadOnlyList<TaskTemplateStartOption> StartOptions { get; } =
    [
        new(TaskTemplateStartDate.Current, "Now"),
        new(TaskTemplateStartDate.TicketCreated, "The ticket's created date"),
        new(TaskTemplateStartDate.TicketStart, "The ticket's start date (next operational day)"),
    ];

    /// <summary>What the template list says about how many templates it holds.</summary>
    public static string TemplateCount(int count) => count switch
    {
        0 => "TeamDynamix offers no task templates for this ticket.",
        1 => "1 template offered for this ticket.",
        _ => $"{count} templates offered for this ticket.",
    };

    /// <summary>"Estimate 1h, within 2h of operational time", or nothing when neither is a positive number.</summary>
    public static string EstimateHint(string? estimateText, string? withinText)
    {
        var parts = new List<string>();
        if (int.TryParse((estimateText ?? "").Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var est) && est > 0)
            parts.Add($"Estimate {TicketTaskFormat.Minutes(est)}");
        if (int.TryParse((withinText ?? "").Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var within) && within > 0)
            parts.Add($"within {TicketTaskFormat.Minutes(within)} of operational time");
        return string.Join(", ", parts);
    }

    /// <summary>
    /// The date a day and a time box describe, or null when no day is picked.
    /// Unchanged to the minute, the original value is kept exactly, so opening
    /// and saving does not rewrite a date. A blank time is the start of the
    /// day for a start and its last minute for an end.
    /// </summary>
    public static bool TryReadDate(DateTime? day, string timeText, DateTimeOffset? original, bool isEnd,
        out DateTimeOffset? value, out string? error)
    {
        value = null;
        error = null;
        if (day == null) return true;

        TimeSpan time;
        var text = (timeText ?? "").Trim();
        if (text.Length == 0)
        {
            time = isEnd ? new TimeSpan(23, 59, 0) : TimeSpan.Zero;
        }
        else if (!TimeSpan.TryParseExact(text, new[] { @"h\:mm", @"hh\:mm" }, CultureInfo.InvariantCulture, out time)
                 || time >= TimeSpan.FromDays(1))
        {
            error = $"“{text}” is not a 24-hour time like 09:30.";
            return false;
        }

        var local = day.Value.Date + time;
        if (original is { } o)
        {
            var was = o.ToLocalTime();
            if (was.Date == local.Date && was.Hour == local.Hour && was.Minute == local.Minute)
            {
                value = o;
                return true;
            }
        }
        value = new DateTimeOffset(DateTime.SpecifyKind(local, DateTimeKind.Local));
        return true;
    }

    /// <summary>The day and 24-hour time boxes' text for a date; blank when none.</summary>
    public static (DateTime? Day, string Time) SplitDate(DateTimeOffset? value)
    {
        if (value is not { } date) return (null, "");
        var local = date.ToLocalTime();
        return (local.Date, local.ToString("HH:mm", CultureInfo.InvariantCulture));
    }

    /// <summary>
    /// The predecessor choices for the editor: None, the tasks TeamDynamix
    /// lists as eligible, and the task's current predecessor even when it is
    /// no longer listed, so the editor never silently drops it.
    /// </summary>
    public static List<TaskPredecessorChoice> PredecessorChoices(
        IEnumerable<TdxTicketTask> eligible, TicketTaskWrite original, TdxTicketTask? existing)
    {
        var choices = new List<TaskPredecessorChoice> { new(0, "None") };
        choices.AddRange(eligible.Select(t => new TaskPredecessorChoice(t.Id, t.DisplayTitle)));
        if (original.PredecessorId > 0 && choices.All(c => c.Id != original.PredecessorId))
            choices.Add(KeptPredecessor(original, existing));
        return choices;
    }

    /// <summary>The task's own predecessor as a choice, for when the eligible list could not be read.</summary>
    public static TaskPredecessorChoice KeptPredecessor(TicketTaskWrite original, TdxTicketTask? existing) =>
        new(original.PredecessorId, existing?.PredecessorTitle ?? $"Task {original.PredecessorId}");

    /// <summary>
    /// The editor's form as the values to send, or the sentence that says what
    /// is wrong with it. The description is edited as plain text; an untouched
    /// one keeps its original markup rather than being flattened.
    /// </summary>
    public static (TicketTaskWrite? Values, string? Error) ReadForm(
        TicketTaskForm form, TicketTaskWrite original, int? existingTaskId)
    {
        if (!int.TryParse((form.EstimateText ?? "").Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var estimate))
            return (null, "The estimate must be a whole number of minutes (0 or more).");

        int? within = null;
        if ((form.WithinText ?? "").Trim().Length > 0)
        {
            if (!int.TryParse(form.WithinText!.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var w))
                return (null, "Complete within must be a whole number of minutes, or blank for none.");
            within = w;
        }
        if (!TryReadDate(form.StartDay, form.StartTime ?? "", original.StartDate, false, out var start, out var error)
            || !TryReadDate(form.EndDay, form.EndTime ?? "", original.EndDate, true, out var end, out error))
            return (null, error);

        var values = new TicketTaskWrite
        {
            Title = (form.Title ?? "").Trim(),
            Description = form.DescriptionHtml is { } html
                ? (TdxComposerBody.IsBlank(TdxComposerBody.Marker + html) ? null : html)
                : TicketTaskWrite.DescriptionFromEditor(original.Description, form.Description),
            EstimatedMinutes = estimate,
            CompleteWithinMinutes = within,
            StartDate = start,
            EndDate = end,
            PredecessorId = form.PredecessorId ?? original.PredecessorId,
            ResponsibleUid = form.ResponsibleUid,
            ResponsibleGroupId = form.ResponsibleGroupId,
            NotifyResponsible = form.NotifyResponsible,
        };
        return values.Validate(existingTaskId) is { } invalid ? (null, invalid) : (values, null);
    }
}

/// <summary>What is typed in the task editor, before it is read.</summary>
public sealed record TicketTaskForm
{
    public string? Title { get; init; }
    public string? Description { get; init; }
    /// <summary>The description as HTML from the rich editor; null while it is untouched, which keeps the original exactly.</summary>
    public string? DescriptionHtml { get; init; }
    public string? EstimateText { get; init; }
    public string? WithinText { get; init; }
    public DateTime? StartDay { get; init; }
    public string? StartTime { get; init; }
    public DateTime? EndDay { get; init; }
    public string? EndTime { get; init; }
    public int? PredecessorId { get; init; }
    public Guid? ResponsibleUid { get; init; }
    public int ResponsibleGroupId { get; init; }
    public bool NotifyResponsible { get; init; } = true;
}
