namespace FleetMate.Core.Models.Tickets;

/// <summary>
/// When the app's one Inbox runs. It starts as soon as the signed-in person
/// is known, from launch, whatever tab shows, so the taskbar count is right
/// before the Tickets page is ever opened; and it never starts a sign-in.
/// </summary>
public static class TicketInboxLaunch
{
    /// <summary>
    /// Whether the Inbox should be running. Never in demo mode (the page shows
    /// fixtures itself), never without TeamDynamix configured, never when the
    /// Tickets module is off for this edition or configuration, and, where
    /// TeamDynamix uses single sign-on, only once that session is signed in:
    /// waiting for it is how a launch avoids prompting.
    /// </summary>
    public static bool ShouldRun(bool demoMode, bool tdxConfigured, bool ticketsModuleOn, bool ssoEnabled, bool signedIn) =>
        !demoMode && tdxConfigured && ticketsModuleOn && (!ssoEnabled || signedIn);

    public const string TicketsTab = "Tickets";
}
