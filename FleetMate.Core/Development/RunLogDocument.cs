using System.Text;
using System.Text.RegularExpressions;

namespace FleetMate.Core.Development;

public enum RunLogKind { Plain, Command, Section, Warning, Error, Debug, GroupHeader }

/// <summary>One line of a log as shown: the text without colour codes or the host's markers, and where it came from.</summary>
public sealed class RunLogLine
{
    public RunLogLine(int number, string text, RunLogKind kind, int group, int? opens)
    {
        Number = number;
        Text = text;
        Kind = kind;
        Group = group;
        Opens = opens;
    }

    /// <summary>The line's number in the raw log, from 1.</summary>
    public int Number { get; }

    public string Text { get; }
    public RunLogKind Kind { get; }

    /// <summary>The group this line sits in, or -1. A header line sits outside the group it opens.</summary>
    public int Group { get; }

    /// <summary>The group a header line opens.</summary>
    public int? Opens { get; }
}

/// <summary>
/// A log read for display: ANSI colour codes and leading timestamps taken
/// off, the <c>##[group]</c> markers of Azure DevOps and the <c>::group::</c>
/// markers of GitHub folded into collapsible groups, and lines that failed or
/// warned marked. The raw text is kept for the raw view and for copying.
/// </summary>
public sealed class RunLogDocument
{
    public static readonly RunLogDocument Empty = new("", new List<RunLogLine>(), 0);

    private RunLogDocument(string raw, List<RunLogLine> lines, int groups)
    {
        Raw = raw;
        Lines = lines;
        GroupCount = groups;
    }

    public string Raw { get; }
    public IReadOnlyList<RunLogLine> Lines { get; }
    /// <summary>How many groups the log has. Groups do not nest: a new one ends the one before.</summary>
    public int GroupCount { get; }

    private static readonly Regex Ansi = new(@"\u001B\[[0-9;?]*[ -/]*[@-~]", RegexOptions.Compiled);
    private static readonly Regex Stamp = new(@"^\uFEFF?\d{4}-\d\d-\d\dT\d\d:\d\d:\d\d(\.\d+)?Z ?", RegexOptions.Compiled);

    public static RunLogDocument Parse(string? raw)
    {
        if (string.IsNullOrEmpty(raw)) return Empty;
        var lines = new List<RunLogLine>();
        var groups = 0;
        var open = -1;
        var number = 0;
        foreach (var source in SplitLines(raw))
        {
            number++;
            var text = Ansi.Replace(source, "");
            var stamp = Stamp.Match(text);
            if (stamp.Success) text = text[stamp.Length..];
            var kind = RunLogKind.Plain;
            var trimmed = text.TrimStart();

            if (Marker(trimmed, "group") is { } title)
            {
                lines.Add(new RunLogLine(number, title, RunLogKind.GroupHeader, -1, groups));
                open = groups++;
                continue;
            }
            if (Marker(trimmed, "endgroup") != null)
            {
                open = -1;
                continue;
            }

            if (Marker(trimmed, "error") is { } error) { text = error; kind = RunLogKind.Error; }
            else if (Marker(trimmed, "warning") is { } warning) { text = warning; kind = RunLogKind.Warning; }
            else if (Marker(trimmed, "section") is { } section) { text = section; kind = RunLogKind.Section; }
            else if (Marker(trimmed, "command") is { } command) { text = command; kind = RunLogKind.Command; }
            else if (Marker(trimmed, "debug") is { } debug) { text = debug; kind = RunLogKind.Debug; }
            else if (trimmed.StartsWith("Error:", StringComparison.Ordinal) || trimmed.StartsWith("fatal:", StringComparison.Ordinal)) kind = RunLogKind.Error;

            lines.Add(new RunLogLine(number, text, kind, open, null));
        }
        return new RunLogDocument(raw, lines, groups);
    }

    /// <summary>The text after <c>##[name]</c> or <c>::name::</c>, or null when the line is not that marker.</summary>
    private static string? Marker(string line, string name)
    {
        var azure = "##[" + name + "]";
        if (line.StartsWith(azure, StringComparison.OrdinalIgnoreCase)) return line[azure.Length..];
        var github = "::" + name;
        if (line.StartsWith(github, StringComparison.Ordinal))
        {
            var end = line.IndexOf("::", github.Length, StringComparison.Ordinal);
            // "::error file=a.cs,line=3::message" carries parameters before the closing pair.
            if (end > 0 && (line.Length == github.Length + 2 || line[github.Length] is ' ' or ':')) return line[(end + 2)..];
        }
        return null;
    }

    private static IEnumerable<string> SplitLines(string raw)
    {
        var start = 0;
        for (var i = 0; i < raw.Length; i++)
        {
            if (raw[i] != '\n') continue;
            yield return raw.Substring(start, i - start > 0 && raw[i - 1] == '\r' ? i - start - 1 : i - start);
            start = i + 1;
        }
        // A log that ends in a newline has no last, empty line.
        if (start < raw.Length) yield return raw[start..].TrimEnd('\r');
    }

    /// <summary>Indexes of the lines to draw, in order, leaving out lines inside a collapsed group.</summary>
    public List<int> Visible(IReadOnlySet<int> collapsed)
    {
        var shown = new List<int>(Lines.Count);
        if (collapsed.Count == 0)
        {
            for (var i = 0; i < Lines.Count; i++) shown.Add(i);
            return shown;
        }
        for (var i = 0; i < Lines.Count; i++)
            if (!collapsed.Contains(Lines[i].Group)) shown.Add(i);
        return shown;
    }

    /// <summary>Every group that holds a line that failed is left open; the rest start collapsed.</summary>
    public HashSet<int> DefaultCollapsed()
    {
        var closed = Enumerable.Range(0, GroupCount).ToHashSet();
        foreach (var line in Lines.Where(l => l.Kind == RunLogKind.Error)) closed.Remove(line.Group);
        return closed;
    }

    /// <summary>The groups that must be open for <paramref name="line"/> to show.</summary>
    public IEnumerable<int> GroupsAround(int line)
    {
        if (Lines[line].Group >= 0) yield return Lines[line].Group;
    }

    /// <summary>The lines containing <paramref name="query"/>, as indexes into <see cref="Lines"/>. An empty query matches nothing.</summary>
    public List<int> Find(string? query)
    {
        var found = new List<int>();
        if (string.IsNullOrEmpty(query)) return found;
        for (var i = 0; i < Lines.Count; i++)
            if (Lines[i].Text.Contains(query, StringComparison.OrdinalIgnoreCase)) found.Add(i);
        return found;
    }

    /// <summary>The next match after <paramref name="current"/> (or before, going back), wrapping round; -1 when there are none.</summary>
    public static int Step(IReadOnlyList<int> matches, int current, bool forward)
    {
        if (matches.Count == 0) return -1;
        if (current < 0) return forward ? 0 : matches.Count - 1;
        return (current + (forward ? 1 : matches.Count - 1)) % matches.Count;
    }

    /// <summary>The displayed text of the lines, for copying what is shown.</summary>
    public string Text(IEnumerable<int>? indexes = null)
    {
        var sb = new StringBuilder();
        foreach (var i in indexes ?? Enumerable.Range(0, Lines.Count)) sb.AppendLine(Lines[i].Text);
        return sb.ToString();
    }
}
