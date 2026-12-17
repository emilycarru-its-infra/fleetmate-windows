using System.Text.Json;
using FleetMate.Core.Models.Projects;

namespace FleetMate.Core.Services.Projects;

/// <summary>
/// What the Azure DevOps command line prints for shared queries, kept apart from
/// the console so the same words and JSON shape can be tested. The names, columns
/// and JSON keys match the macOS command line.
/// </summary>
public static class DevOpsCliText
{
    private static readonly JsonSerializerOptions Pretty = new() { WriteIndented = true };

    /// <summary>The query to run for what was typed: its id, then its exact name, then the first name that contains it, ignoring case.</summary>
    public static AdoSharedQuery? ResolveQuery(string needle, IReadOnlyList<AdoSharedQuery> queries) =>
        queries.FirstOrDefault(q => string.Equals(q.Id, needle, StringComparison.OrdinalIgnoreCase))
        ?? queries.FirstOrDefault(q => string.Equals(q.Name, needle, StringComparison.OrdinalIgnoreCase))
        ?? queries.FirstOrDefault(q => q.Name.Contains(needle, StringComparison.OrdinalIgnoreCase));

    /// <summary>A cell padded, or cut, to <paramref name="width"/> characters.</summary>
    public static string Col(string text, int width) =>
        text.Length > width ? text[..width] : text.PadRight(width);

    public static string QueryListHeader() => Col("Type", 8) + " " + Col("Folder", 26) + " Name";

    public static string QueryListLine(AdoSharedQuery q) =>
        Col(q.QueryType, 8) + " " + Col(q.FolderPath.Length == 0 ? "-" : q.FolderPath, 26) + " " + q.Name;

    /// <summary>All queries as a JSON array of objects with the keys folder, id, name and type.</summary>
    public static string QueryListJson(IEnumerable<AdoSharedQuery> queries) =>
        JsonSerializer.Serialize(queries.Select(q => new SortedDictionary<string, object>
        {
            ["folder"] = q.FolderPath, ["id"] = q.Id, ["name"] = q.Name, ["type"] = q.QueryType,
        }), Pretty);

    /// <summary>A run as a JSON array of rows with the keys assignee, depth, id, state, title and type; a missing value is left out.</summary>
    public static string RowsJson(StoredQueryRun run) =>
        JsonSerializer.Serialize(run.Rows.Select(r =>
        {
            var row = new SortedDictionary<string, object> { ["depth"] = r.Depth, ["id"] = r.Item.Id };
            var f = r.Item.Fields;
            if (f?.WorkItemType is { } type) row["type"] = type;
            if (f?.State is { } state) row["state"] = state;
            if (f?.Title is { } title) row["title"] = title;
            if (f?.AssignedTo?.DisplayName is { } who) row["assignee"] = who;
            return row;
        }), Pretty);

    public static string RunHeading(AdoSharedQuery query, StoredQueryRun run) =>
        $"{query.Name} ({run.QueryType}, {run.Rows.Count} rows)";

    /// <summary>The cells of one result row, each already padded to its column; the console colours them.</summary>
    public sealed record RowCells(string Id, string Type, string State, string Indent, string Title, string? Assignee);

    public static RowCells Cells(StoredQueryRow row)
    {
        var f = row.Item.Fields;
        return new RowCells(Col(row.Item.Id.ToString(), 6), Col(f?.WorkItemType ?? "?", 12), Col(f?.State ?? "?", 12),
            new string(' ', row.Depth * 2), f?.Title ?? "-", f?.AssignedTo?.DisplayName is { Length: > 0 } who ? who : null);
    }

    /// <summary>One result row: id, type and state in columns, the title indented by depth, then the assignee.</summary>
    public static string RowLine(StoredQueryRow row)
    {
        var c = Cells(row);
        return $"  {c.Id} {c.Type} {c.State} {c.Indent}{c.Title}" + (c.Assignee is { } who ? "  \u2192 " + who : "");
    }

    /// <summary>The colour a state is shown in, or null for none: active in cyan, closed in green, resolved in yellow.</summary>
    public static string? StateColor(string state) => state.Trim().ToLowerInvariant() switch
    {
        "active" or "in progress" => "cyan",
        "closed" or "done" or "completed" => "green",
        "resolved" => "yellow",
        _ => null,
    };

    public static string RunAllLine(AdoSharedQuery query, StoredQueryRun run) =>
        $"  {Col(run.Rows.Count.ToString(), 5)} {query.Name}" + (query.FolderPath.Length == 0 ? "" : $" [{query.FolderPath}]") + (run.Truncated ? " (truncated)" : "");

    public static string TruncatedNote(StoredQueryRun run) => $"  (truncated at {run.Rows.Count} rows)";
}
