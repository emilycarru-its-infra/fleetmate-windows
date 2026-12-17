namespace FleetMate.Core.Config;

/// <summary>
/// The agent terminal panel's settings. The names match the macOS client:
/// AgentCommand, AgentAutoStart, Repos (the operator's own list) and
/// RepoDefaults (the managed default list from policy).
///
/// AgentCommand and AgentAutoStart come in three layers: the operator's own
/// value (HKCU\SOFTWARE\FleetMate) wins, then the managed value
/// (SOFTWARE\Policies\FleetMate), then the built-in default (codex, on).
/// Unlike FleetMate's other managed settings, policy here supplies a default
/// the operator can change.
/// </summary>
public sealed class TerminalSettings
{
    public const bool DefaultAutoStart = true;
    /// <summary>What sessions run when neither the operator nor policy says: Codex, as on the Mac.</summary>
    public const string DefaultAgentCommand = "codex";
    public const bool DefaultKeepClisCurrent = true;

    /// <summary>The operator's own AgentCommand; "" is an explicit choice of the shell. Null when unset.</summary>
    public string? UserAgentCommand { get; set; }
    public string? PolicyAgentCommand { get; set; }
    public bool? UserAgentAutoStart { get; set; }
    public bool? PolicyAgentAutoStart { get; set; }

    /// <summary>What sessions run: "" or "shell", a preset key, or a custom command line.</summary>
    public string AgentCommand => (UserAgentCommand ?? PolicyAgentCommand ?? DefaultAgentCommand).Trim();

    /// <summary>True when AgentCommand is the built-in default, which falls back to the shell where Codex is not installed.</summary>
    public bool AgentCommandIsBuiltInDefault => UserAgentCommand == null && PolicyAgentCommand == null;

    /// <summary>
    /// Keep codex and claude at their latest versions in the background, and
    /// have sessions skip the CLIs' own update checks. On unless turned off.
    /// </summary>
    public bool? UserKeepClisCurrent { get; set; }
    public bool? PolicyKeepClisCurrent { get; set; }
    public bool KeepClisCurrent => UserKeepClisCurrent ?? PolicyKeepClisCurrent ?? DefaultKeepClisCurrent;

    /// <summary>Open a session when FleetMate starts.</summary>
    public bool AgentAutoStart => UserAgentAutoStart ?? PolicyAgentAutoStart ?? DefaultAutoStart;

    /// <summary>What AgentCommand falls back to without the operator's own value.</summary>
    public string AgentCommandFallback => (PolicyAgentCommand ?? DefaultAgentCommand).Trim();
    public bool AgentAutoStartFallback => PolicyAgentAutoStart ?? DefaultAutoStart;

    public bool AgentCommandFromPolicy => UserAgentCommand == null && PolicyAgentCommand != null;
    public bool AgentAutoStartFromPolicy => UserAgentAutoStart == null && PolicyAgentAutoStart != null;

    /// <summary>The operator's repos: local paths or clone URLs.</summary>
    public List<string> Repos { get; set; } = new();

    /// <summary>The managed default repos, from policy. Seeds <see cref="Repos"/> while that is empty.</summary>
    public List<string> RepoDefaults { get; set; } = new();

    /// <summary>The list the panel offers: the operator's own, or the managed defaults until they make one.</summary>
    public IReadOnlyList<string> EffectiveRepos => Repos.Count > 0 ? Repos : RepoDefaults;

    /// <summary>
    /// Folders the operator added in Settings › Terminal for agents of this
    /// edition, offered by the New menu. Each passes the agent folder policy
    /// when added and again whenever a session starts in it.
    /// </summary>
    public List<string> ExtraFolders { get; set; } = new();

    /// <summary>
    /// The registry's <c>app.zone</c> that counts as work (AgentWorkZone). Policy's
    /// value wins. Unset, no agent starts from the registry or an extra folder.
    /// </summary>
    public string? PolicyWorkZone { get; set; }
    public string? UserWorkZone { get; set; }
    public string WorkZone => (PolicyWorkZone ?? UserWorkZone ?? "").Trim();

    /// <summary>Folders always allowed for agents, with everything inside them (AgentWorkRoots, policy only).</summary>
    public List<string> WorkRoots { get; set; } = new();

    /// <summary>Folders no agent may start in or above (AgentDeniedFolders, from policy and the operator's key together).</summary>
    public List<string> DeniedFolders { get; set; } = new();

    /// <summary>A registry file to read instead of finding the edition's own by its key (AgentRegistryPath).</summary>
    public string? RegistryPath { get; set; }

    /// <summary>The agent folder policy's options, from these settings.</summary>
    public Services.Agents.AgentFolderPolicyOptions FolderPolicy => new(WorkZone, WorkRoots, DeniedFolders);

    /// <summary>A list value from the registry: REG_MULTI_SZ, or text with one entry per line or separated by semicolons.</summary>
    public static List<string> ParseList(object? value) => value switch
    {
        string[] items => items.Select(i => i.Trim()).Where(i => i.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).ToList(),
        string text => text.Split(new[] { '\n', '\r', ';' }, StringSplitOptions.RemoveEmptyEntries)
            .Select(i => i.Trim()).Where(i => i.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).ToList(),
        _ => new List<string>(),
    };

    public static bool? ParseBool(object? value) => value?.ToString()?.Trim().ToLowerInvariant() switch
    {
        "1" or "true" or "yes" or "on" => true,
        "0" or "false" or "no" or "off" => false,
        _ => null,
    };
}

/// <summary>
/// Settings ▸ Terminal's "Runs" picker. Each choice stores its key in
/// AgentCommand: "" for Shell, the preset's key, or for Custom the command
/// line typed beside it.
/// </summary>
public static class AgentCommandPicker
{
    public const string Custom = "custom";

    public static readonly IReadOnlyList<(string Key, string Label)> Choices = new[]
    {
        ("", "Shell"),
        ("claude", "Claude"),
        ("codex", "Codex"),
        ("codex-workspace", "Codex (workspace)"),
        ("claude-remote", "Claude (remote)"),
        ("codex-remote", "Codex (remote)"),
        (Custom, "Custom…"),
    };

    /// <summary>The choices to show: Shell, Custom, and each preset <paramref name="isInstalled"/> accepts.</summary>
    public static IReadOnlyList<(string Key, string Label)> InstalledChoices(Func<string, bool> isInstalled) =>
        Choices.Where(c => c.Key.Length == 0 || c.Key == Custom || isInstalled(c.Key)).ToList();

    /// <summary>
    /// The picker choice and custom text a stored AgentCommand shows as. A
    /// preset that <paramref name="isInstalled"/> rejects is not in the picker,
    /// so it shows as a custom command rather than a blank choice.
    /// </summary>
    public static (string Key, string CustomCommand) FromSetting(string? agentCommand, Func<string, bool>? isInstalled = null)
    {
        var value = agentCommand?.Trim() ?? "";
        if (value.Length == 0 || value.Equals("shell", StringComparison.OrdinalIgnoreCase)) return ("", "");
        foreach (var (key, _) in Choices)
            if (key.Length > 0 && key != Custom && key.Equals(value, StringComparison.OrdinalIgnoreCase))
                return isInstalled == null || isInstalled(key) ? (key, "") : (Custom, value);
        return (Custom, value);
    }

    /// <summary>The AgentCommand a picker choice stores. Custom with nothing typed is the shell.</summary>
    public static string ToSetting(string key, string? customCommand) =>
        key == Custom ? (customCommand?.Trim() ?? "") : key;
}
