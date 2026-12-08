using FleetMate.Core.Config;
using FleetMate.Core.Services.Terminal;

namespace FleetMate.WinUI.Shell;

/// <summary>
/// The Agent Terminal's services: the FLEETMATE_CONTEXT file every session
/// reads (<see cref="AgentContext"/>, which Development already reports to),
/// and the host that writes each session's brief and keeps the agent CLIs
/// current. Neither exists in demo mode or in TicketsMate, so a capture can
/// never start a shell or an agent, or write the context file.
/// </summary>
public sealed partial class ShellServices
{
    /// <summary>The brief, start directory and CLI updates; null in demo mode and TicketsMate.</summary>
    public AgentSessionHost? AgentHost { get; private set; }

    /// <summary>
    /// Called from the constructor, on the UI thread, outside demo mode. After a
    /// configuration reload the previous host is kept, so open sessions go on;
    /// it reads the terminal settings and sign-ins of whichever services are current.
    /// </summary>
    private void InitializeTerminal(FleetMateConfig config, ShellServices? previous = null)
    {
        if (!AppEdition.Current.HasAgentTerminal) return;
        if (previous?.AgentHost is { } running && previous.AgentContext is { } context)
        {
            AgentContext = context;
            AgentHost = running;
            return;
        }
        AgentContext = new AppContextFile(AppContextFile.DefaultPath);
        AgentHost = new AgentSessionHost(AgentContext, () => (App.Services ?? this).Config.Terminal, () => (App.Services ?? this).Auth);
    }

    /// <summary>Starting is idempotent, so a host carried over from a reload carries on.</summary>
    private void StartTerminal() => AgentHost?.Start();
}
