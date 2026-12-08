namespace FleetMate.Core.Services.Activity;

/// <summary>One action in the Activity Log's list, as its columns show it.</summary>
public sealed record ActivityActionRow(Guid Id, ActivityAction Action, string Time, string Service, string Title,
    double TitleOpacity, string Serials, int RequestCount, string Result, bool NeedsAttention)
{
    public static ActivityActionRow From(ActivityAction a) => new(
        a.Id, a, a.StartedAt.ToLocalTime().ToString("HH:mm:ss"), a.Service, a.Title,
        a.IsBackground ? 0.7 : 1.0, string.Join(", ", a.Serials), a.Requests.Count, a.Result, a.NeedsAttention);
}

/// <summary>One HTTP request under an action, as its columns show it.</summary>
public sealed record ActivityRequestRow(string Method, string Host, string Path, string Status, bool NeedsAttention, string Duration)
{
    public static ActivityRequestRow From(ActivityRequest r) => new(
        r.Method, r.Host, r.Path, r.StatusText, !r.Succeeded,
        $"{Math.Round(r.Duration.TotalMilliseconds)} ms");
}

/// <summary>What the Activity Log window shows for a log, a search text and a level.</summary>
public static class ActivityLogView
{
    /// <summary>The actions to list, newest first, as rows.</summary>
    public static List<ActivityActionRow> Rows(IEnumerable<ActivityAction> actions, string? query, bool needsAttentionOnly) =>
        ActivityLog.Filter(actions, query, needsAttentionOnly).Reverse().Select(ActivityActionRow.From).ToList();

    /// <summary>The line under the requests list when no action is selected.</summary>
    public static string Placeholder(int actionCount, int shownCount) =>
        actionCount == 0 ? "No activity yet."
        : shownCount == 0 ? "No actions match."
        : "Select an action to see its requests.";

    /// <summary>The count line: how many of the actions are listed, and how many need attention.</summary>
    public static string Summary(int total, int shown, int needAttention) =>
        total == 0 ? "" : $"{shown} of {total} actions" + (needAttention > 0 ? $", {needAttention} need attention" : "");

    /// <summary>The text Copy and Export write: the masked entries listed, oldest first.</summary>
    public static string MaskedExport(IEnumerable<ActivityAction> actions, string? query, bool needsAttentionOnly) =>
        ActivityMasker.Export(ActivityLog.Filter(actions, query, needsAttentionOnly));
}
