using FleetMate.Core.Models;

namespace FleetMate.Core.Services;

/// <summary>One system's card in the toolbar Authentication popover.</summary>
/// <param name="Title">The system's name.</param>
/// <param name="Glyph">The system's icon glyph.</param>
/// <param name="Status">State as text and tone; the app draws it with an icon, never colour alone.</param>
/// <param name="Account">The account the sign-in belongs to, when known.</param>
/// <param name="Problem">What went wrong, when the check failed.</param>
/// <param name="Checked">When it was last verified, as "just now", "5m ago" or a date; null before the first check.</param>
/// <param name="OffersSignIn">A Sign In button belongs on the card: the ticketing system or the DevOps host, not signed in.</param>
public sealed record AuthPopupCard(
    AuthSystemId Id,
    string Title,
    string Glyph,
    AuthDisplayStatus Status,
    string? Account,
    string? Problem,
    string? Checked,
    bool OffersSignIn);

/// <summary>The cards of one category, under its heading.</summary>
public sealed record AuthPopupGroup(AuthCategory Category, string Title, IReadOnlyList<AuthPopupCard> Cards);

/// <summary>
/// What the Authentication popover shows: one card per configured system, grouped by
/// category. Systems an edition does not use are not configured, so they never appear.
/// There is no sign-out and no signed-in badge.
/// </summary>
public static class AuthPopupCards
{
    public static IReadOnlyList<AuthPopupGroup> Build(AuthManager auth, DateTime now) =>
        Enum.GetValues<AuthCategory>()
            .Select(category => (category, systems: auth.SystemsForCategory(category)))
            .Where(g => g.systems.Count > 0)
            .Select(g => new AuthPopupGroup(g.category, g.category.DisplayName(),
                g.systems.Select(s => Card(s, now)).ToList()))
            .ToList();

    public static AuthPopupCard Card(AuthSystemStatus system, DateTime now)
    {
        var status = AuthDisplayStatus.From(system.State, system.LastChecked);
        var canSignIn = system.SystemId is AuthSystemId.Tdx or AuthSystemId.DevOps
            && !system.State.IsHealthy
            && system.State.Kind != AuthStateKind.NotConfigured
            && system.State.Kind != AuthStateKind.Authenticating;
        return new AuthPopupCard(
            system.SystemId,
            system.SystemId.DisplayName(),
            system.SystemId.Icon(),
            status,
            string.IsNullOrWhiteSpace(system.User) ? system.State.User : system.User,
            status.Kind == AuthDisplayKind.Failed ? status.Text : null,
            system.LastChecked is { } at ? Relative(at, now) : null,
            canSignIn);
    }

    /// <summary>"just now", "5m ago", "3h ago", "2d ago", then the date.</summary>
    public static string Relative(DateTime then, DateTime now)
    {
        var span = now - then;
        if (span.TotalMinutes < 2) return "just now";
        if (span.TotalMinutes < 60) return $"{(int)span.TotalMinutes}m ago";
        if (span.TotalHours < 24) return $"{(int)span.TotalHours}h ago";
        if (span.TotalDays < 7) return $"{(int)span.TotalDays}d ago";
        return then.ToString("MMM d", System.Globalization.CultureInfo.InvariantCulture);
    }
}
