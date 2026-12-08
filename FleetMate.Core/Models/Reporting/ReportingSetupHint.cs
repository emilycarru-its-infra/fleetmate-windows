namespace FleetMate.Core.Models.Reporting;

public static class ReportingSetupHint
{
    /// <summary>
    /// The FleetMate setting a fleet page needs, in the words Settings uses, or,
    /// when everything is set but no token could be had, the sign-in failure
    /// itself rather than an empty page.
    /// </summary>
    public static string Text(bool hasUrl, string? audience, string? signInError = null)
    {
        if (!hasUrl)
            return "Set the ReportMate API URL in FleetMate Settings, or ReportMateUrl in managed settings, "
                 + "and ReportMateOidcAudience in managed settings so FleetMate can sign in to it.";
        if (audience is null)
            return "Set ReportMateOidcAudience in managed settings so FleetMate can sign in to ReportMate.";
        return signInError is not null
            ? $"Sign-in failed: {signInError}. Check the ReportMate card under Settings › Authentication Status."
            : "FleetMate could not get a ReportMate sign-in token. Check the ReportMate card under Settings › Authentication Status.";
    }
}
