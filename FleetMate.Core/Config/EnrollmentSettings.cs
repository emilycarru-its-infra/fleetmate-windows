using FleetMate.Core.Models.Devices;

namespace FleetMate.Core.Config;

/// <summary>One source of enrollment records and whether it is connected.</summary>
public sealed record EnrollmentSourceRow(string Glyph, string Title, string Detail);

/// <summary>
/// Settings › Enrollment, for the WPF and WinUI pages alike: where the
/// enrollment records joined into Devices come from (Windows registrations
/// through the Devices connection, Apple School and Business Manager API
/// profiles kept in Windows Credential Manager), and the rules for adding one.
/// Nothing here touches Credential Manager; the page passes what it read.
/// </summary>
public static class EnrollmentSettings
{
    public const string Subtitle =
        "Where the enrollment records joined into Devices come from, so devices that are registered but not yet enrolled show up too.";

    public const string RecordsNote =
        "Enrollment records appear in Devices beside each device's management record. Switch Enrollment off in General to stop reading them.";

    public const string ProfilesNote =
        "Every organization is read. Each API profile is kept in Windows Credential Manager for your account, never in a file or policy.";

    public const string SwitchedOffNote = "Enrollment is switched off in General, so neither source is read.";

    public const string KeyFileFilterName = "Private key";

    /// <summary>The extensions Apple's key files carry.</summary>
    public static readonly string[] KeyFileExtensions = { ".p8", ".pem" };

    /// <summary>The two sources and whether each is connected.</summary>
    public static IReadOnlyList<EnrollmentSourceRow> Sources(bool graphConfigured, int appleProfiles) => new[]
    {
        new EnrollmentSourceRow("", "Windows",
            graphConfigured ? "Registrations are read through the Devices connection." : "Connect Devices to read Windows registrations."),
        new EnrollmentSourceRow("", "Mac, iPad and iPhone",
            appleProfiles == 0
                ? "Add an enrollment organization below."
                : $"{appleProfiles} organization{(appleProfiles == 1 ? "" : "s")} read."),
    };

    /// <summary>The list line for a stored profile: the service it belongs to, then its name.</summary>
    public static IReadOnlyList<string> ProfileLines(IReadOnlyList<AppleOrgProfile> profiles)
    {
        var labels = AppleOrgProfile.Labels(profiles);
        return profiles.Select(p => $"{labels[p.Name]} — {p.Name}").ToList();
    }

    /// <summary>Why a new profile cannot be saved yet, or null when it can.</summary>
    public static string? Validate(string? name, string? clientId, string? keyId, string? keyFilePath, Func<string, bool>? fileExists = null)
    {
        fileExists ??= File.Exists;
        if (string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(clientId) || string.IsNullOrWhiteSpace(keyId)
            || string.IsNullOrWhiteSpace(keyFilePath) || !fileExists(keyFilePath))
            return "Fill in the name, client ID and key ID, and choose the private key file.";
        return null;
    }

    public static string Saved(AppleOrgProfile profile) =>
        $"Saved {profile.ServiceName} profile \"{profile.Name}\". Refresh Devices to read it.";

    public static string Removed(string name) => $"Removed \"{name}\".";

    public static string RemoveQuestion(AppleOrgProfile profile) =>
        $"Remove the {profile.ServiceName} profile \"{profile.Name}\" from Credential Manager?";
}
