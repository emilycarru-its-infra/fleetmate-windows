using FleetMate.Core.Config;
using FleetMate.Core.Services.Agent;

namespace FleetMate.Core.Services.Terminal;

/// <summary>
/// What Settings › Terminal › Agent CLIs says and saves, for the WPF and WinUI
/// pages alike: each CLI's version line and detail, when it was last checked,
/// the switch for keeping them current, and the install help for Codex. Plain
/// status text only; the detail of a problem is in the app log.
/// </summary>
public static class AgentCliUpdateText
{
    public const string Title = "Agent CLIs";

    public const string KeepCurrentLabel = "Keep agent CLIs up to date";

    public static string Footer =>
        $"{FleetMate.Core.Config.AppEdition.Current.Name} updates codex and claude in the background with whatever installed them (npm, winget " +
        "or Claude's own installer) at launch and every six hours, so a session starts straight away " +
        "instead of on an update. It never installs a missing CLI or asks for elevation, and leaves an " +
        "npm or winget install a session is using until it is free. While this is on, the CLIs skip " +
        "their own update checks.";

    public const string CodexInstallHelp =
        "Install Codex in a normal PowerShell window, then open a new agent session. Node.js/npm is required for this command.";

    public const string CodexInstallCommand = "npm install -g @openai/codex@latest";

    public const string CodexGuideUrl = "https://learn.chatgpt.com/docs/codex/cli";

    /// <summary>The version column: "Not installed", the version, or a dash before the first check.</summary>
    public static string Version(AgentCliStatus? status) =>
        status?.Installed == false ? "Not installed" : status?.Version ?? "—";

    /// <summary>The line under an installed CLI: how it was installed, when it was checked, and the last note. Empty when not installed.</summary>
    public static string Detail(AgentCliStatus? status, DateTimeOffset? now = null)
    {
        if (status is not { Installed: true }) return "";
        var parts = new List<string>();
        if (status.Method is { } method) parts.Add(method.DisplayName());
        if (status.LastChecked is { } checkedAt) parts.Add($"checked {Relative(checkedAt, now)}");
        if (status.Message != null) parts.Add(status.Message);
        return string.Join(" · ", parts);
    }

    /// <summary>Codex shows its install help when it is missing; Claude installs itself.</summary>
    public static bool ShowsInstallHelp(AgentCli cli, AgentCliStatus? status) =>
        status is { Installed: false } && cli == AgentCli.Codex;

    /// <summary>The line by the Update Now button.</summary>
    public static string Status(bool isRunning, DateTimeOffset? lastChecked, DateTimeOffset? now = null) =>
        isRunning ? "Checking…" : lastChecked is { } last ? $"Last updated {Relative(last, now)}" : "";

    public static string Relative(DateTimeOffset when, DateTimeOffset? now = null)
    {
        var ago = (now ?? DateTimeOffset.UtcNow) - when;
        if (ago < TimeSpan.FromMinutes(1)) return "just now";
        if (ago < TimeSpan.FromHours(1)) return $"{(int)ago.TotalMinutes} min ago";
        if (ago < TimeSpan.FromDays(1)) return $"{(int)ago.TotalHours} h ago";
        return when.LocalDateTime.ToString("g");
    }

    /// <summary>
    /// Save the switch at once, like the Mac's. The operator's value wins over
    /// policy, and only a value that differs from what policy (or the default)
    /// would give is written, so a managed default keeps applying until someone
    /// chooses otherwise.
    /// </summary>
    public static void SaveKeepCurrent(TerminalSettings terminal, bool on, ISettingsSink sink)
    {
        var fallback = terminal.PolicyKeepClisCurrent ?? TerminalSettings.DefaultKeepClisCurrent;
        if (on == fallback)
        {
            sink.Delete("AgentKeepClisCurrent");
            terminal.UserKeepClisCurrent = null;
        }
        else
        {
            sink.Set("AgentKeepClisCurrent", on ? "1" : "0");
            terminal.UserKeepClisCurrent = on;
        }
    }
}
