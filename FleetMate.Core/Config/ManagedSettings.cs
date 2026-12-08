using Microsoft.Win32;

namespace FleetMate.Core.Config;

/// <summary>
/// Which Settings values a policy supplies, so a page can show them read-only.
/// Managed settings (machine policy, then user policy) are applied over the
/// operator's own, so changing one in Settings would have no effect. The
/// exceptions are the defaults a policy offers that the operator may still
/// choose against: the agent command, auto-start, keeping the agent CLIs
/// current, and the repository list.
/// </summary>
public sealed class ManagedSettings
{
    /// <summary>Policy values the operator can still override in Settings.</summary>
    public static readonly IReadOnlySet<string> Overridable = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        "AgentCommand", "AgentAutoStart", "AgentKeepClisCurrent", "Repos", "RepoDefaults",
    };

    private readonly HashSet<string> _names;

    private ManagedSettings(HashSet<string> names) => _names = names;

    /// <summary>No policy at all, as in demo mode.</summary>
    public static ManagedSettings None { get; } = new(new HashSet<string>(StringComparer.OrdinalIgnoreCase));

    /// <summary>The settings named by <paramref name="policyValueNames"/>, the value names found under the policy keys.</summary>
    public static ManagedSettings From(IEnumerable<string> policyValueNames) =>
        new(new HashSet<string>(policyValueNames.Where(n => !string.IsNullOrWhiteSpace(n)), StringComparer.OrdinalIgnoreCase));

    /// <summary>Read the value names set under this edition's HKLM and HKCU policy keys.</summary>
    public static ManagedSettings Read()
    {
        var names = new List<string>();
        foreach (var hive in new[] { Registry.LocalMachine, Registry.CurrentUser })
        {
            try
            {
                using var key = hive.OpenSubKey(FleetMateConfig.PolicyRegistryPath);
                if (key == null) continue;
                names.AddRange(key.GetValueNames().Where(n => key.GetValue(n)?.ToString() is { Length: > 0 }
                    || key.GetValue(n) is string[] { Length: > 0 }));
            }
            catch (Exception ex) when (ex is System.Security.SecurityException or UnauthorizedAccessException or IOException)
            {
                // A policy key this user cannot read manages nothing they can see.
            }
        }
        return From(names);
    }

    /// <summary>True when a policy fixes the setting stored under <paramref name="name"/>.</summary>
    public bool IsManaged(string name) => !Overridable.Contains(name) && _names.Contains(name);

    /// <summary>True when a policy offers a default for <paramref name="name"/> that the operator may change.</summary>
    public bool HasDefault(string name) => Overridable.Contains(name) && _names.Contains(name);

    /// <summary>The note a managed field carries.</summary>
    public const string ManagedNote = "Set by your organization. Change it in your management policy.";

    /// <summary>The note on a policy default the operator may change.</summary>
    public const string DefaultNote = "Set by your organization. Changing it here overrides that for you.";
}
