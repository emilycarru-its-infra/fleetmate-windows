using FleetMate.Core.Config;
using FleetMate.Core.Services.Teams;
using FleetMate.Core.Teams;

namespace FleetMate.WinUI.Shell;

/// <summary>
/// The Teams tab's index of channel messages. The page builds its
/// <see cref="TeamsViewModel"/> here:
///
/// <code>
/// var vm = App.Services.CreateTeamsViewModel();
/// </code>
///
/// The live index is made on first use, from the configured API address and
/// scope; with neither set the tab says it needs a connection and calls
/// nothing. Demo mode never builds it: the tab reads
/// <see cref="TeamsDemoIndex"/>, which answers from memory.
///
/// Follows and saved threads are kept per person in the edition's own local
/// data folder, readable only by that user (see <see cref="TeamsLibraryStore"/>);
/// demo mode keeps them in memory and writes nothing.
/// </summary>
public sealed partial class ShellServices
{
    private ITeamsIndex? _teamsIndex;

    public ITeamsIndex TeamsIndex => _teamsIndex ??= DemoMode
        ? new TeamsDemoIndex()
        : new TeamsServiceIndex(TeamsSearchService.FromConfig(Config));

    private ITeamsLibraryStore? _teamsDemoLibrary;

    public TeamsViewModel CreateTeamsViewModel() =>
        new(TeamsIndex, Config.TeamsDefaultTeam, Config.TeamsDefaultChannels, Config.TeamsLinkHosts,
            openLibrary: DemoMode
                ? _ => _teamsDemoLibrary ??= ((TeamsDemoIndex)TeamsIndex).CreateLibrary()
                : key => new TeamsLibraryStore(Path.Combine(AppEdition.Current.LocalAppDataDirectory, "teams-library"), key));

    private void DisposeTeams() => (_teamsIndex as IDisposable)?.Dispose();
}
