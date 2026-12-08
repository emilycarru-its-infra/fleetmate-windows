namespace FleetMate.Core.Shared;

/// <summary>One bar or slice; <see cref="Label"/> is also the filter value a click applies.</summary>
public sealed record ChartSlice(string Label, int Value)
{
    /// <summary>
    /// The value a widget click hands its tab: a label ending in "(count)"
    /// filters on the name before it, as on the Mac.
    /// </summary>
    public static string FilterValue(string label)
    {
        var cut = label.IndexOf(" (", StringComparison.Ordinal);
        return cut < 0 ? label : label[..cut];
    }

    /// <summary>The count drawn on a wedge: only one at least 12% of the whole gets one.</summary>
    public static string WedgeLabel(int value, int total) =>
        total > 0 && (double)value / total >= 0.12 ? value.ToString("N0") : "";

    /// <summary>
    /// The legend's label. Some slice labels already end in "(count)"; the
    /// legend shows the count in its own column, so it drops the duplicate.
    /// </summary>
    public static string DisplayLabel(ChartSlice slice)
    {
        var suffix = $" ({slice.Value})";
        return slice.Label.EndsWith(suffix, StringComparison.Ordinal) ? slice.Label[..^suffix.Length] : slice.Label;
    }
}
