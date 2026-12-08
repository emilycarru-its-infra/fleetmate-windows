namespace FleetMate.Core.Models.Reporting;

/// <summary>What the Reporting authentication card says is missing.</summary>
public static class ReportMateAuthText
{
    /// <summary>The settings Reporting still lacks, by the names they are set under.</summary>
    public static string Needs(bool hasUrl) => hasUrl
        ? "ReportMateOidcAudience in managed settings"
        : "API URL (ReportMate, above) and ReportMateOidcAudience in managed settings";
}
