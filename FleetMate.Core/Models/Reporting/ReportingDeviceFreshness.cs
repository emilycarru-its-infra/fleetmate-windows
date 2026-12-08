namespace FleetMate.Core.Models.Reporting;

/// <summary>When the ReportMate device list that global search reads is worth fetching again.</summary>
public static class ReportingDeviceFreshness
{
    /// <summary>A loaded list is reused for five minutes, as the dashboard does.</summary>
    private static readonly TimeSpan Fresh = TimeSpan.FromMinutes(5);

    /// <summary>A failed load is not retried on every keystroke.</summary>
    private static readonly TimeSpan RetryAfter = TimeSpan.FromMinutes(1);

    public static bool Stale(DateTime? loadedAt, DateTime? attemptedAt, DateTime now) =>
        (loadedAt is not { } loaded || now - loaded >= Fresh)
        && (attemptedAt is not { } tried || now - tried >= RetryAfter);
}
