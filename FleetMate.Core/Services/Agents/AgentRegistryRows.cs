namespace FleetMate.Core.Services.Agents;

/// <summary>
/// One row the edition's registry gives the agent sidebar: its name (which is
/// also the session's name), its section, its folder on this PC, and the
/// account its remote belongs to. <see cref="Unavailable"/> says why a row
/// cannot start here; such a row is listed and never started anywhere else.
/// </summary>
public sealed record AgentRegistryRow(string Id, string Name, string Section, string Folder, string? Account, string? Unavailable)
{
    public bool IsAvailable => Unavailable == null;
}

/// <summary>
/// What the agent sidebar shows from the edition's registry file: its sections
/// and rows in the file's order, and a short problem when the file exists but
/// could not be used (the last good rows stay). With no file there are no rows
/// and no problem, and the sidebar works as it does without a registry.
/// </summary>
public sealed record AgentRegistrySnapshot(
    IReadOnlyList<string> Sections, IReadOnlyList<AgentRegistryRow> Rows, string? Problem, AgentRepoList? List)
{
    public static AgentRegistrySnapshot None { get; } = new(Array.Empty<string>(), Array.Empty<AgentRegistryRow>(), null, null);

    /// <summary>The banner's text: what is wrong, and that the last good rows are kept when there are any.</summary>
    public string? Banner => Problem == null ? null
        : Rows.Count > 0 ? $"{Problem} The last list that could be read is shown."
        : Problem;

    public static AgentRegistrySnapshot From(AgentRegistryResolution resolution)
    {
        var problem = resolution.Problem?.Message;
        if (resolution.List is not { } list) return new(Array.Empty<string>(), Array.Empty<AgentRegistryRow>(), problem, null);
        var sections = new List<string>();
        var rows = new List<AgentRegistryRow>();
        foreach (var entry in list.Listed)
        {
            var section = string.IsNullOrWhiteSpace(entry.Section) ? "Repositories" : entry.Section.Trim();
            if (!sections.Contains(section)) sections.Add(section);
            rows.Add(new AgentRegistryRow(entry.Id, string.IsNullOrWhiteSpace(entry.Name) ? entry.Id : entry.Name.Trim(), section,
                entry.Path, Account(entry.Provider, entry.Remote), entry.IsHere ? null : NotHere(entry.Path)));
        }
        return new(sections, rows, problem, list);
    }

    /// <summary>Why a row whose folder is missing does not start.</summary>
    public static string NotHere(string folder) => $"Its folder is not on this computer: {folder}";

    /// <summary>
    /// The account a remote belongs to, as "GitHub · owner" or "Azure DevOps · project":
    /// the first part of an <c>owner/name</c> remote, or of the path of a clone address.
    /// Null when the remote does not say.
    /// </summary>
    public static string? Account(string? provider, string? remote)
    {
        if (string.IsNullOrWhiteSpace(remote)) return null;
        var (container, _) = RegistrySurfaceScope.Split(remote);
        if (container == null) return null;
        var host = ProviderName(provider);
        return host == null ? container : $"{host} · {container}";
    }

    /// <summary>The provider as the app names it elsewhere; null when the registry names none.</summary>
    public static string? ProviderName(string? provider) => provider?.Trim().ToLowerInvariant() switch
    {
        null or "" => null,
        "github" => "GitHub",
        "azure-devops" or "azuredevops" or "devops" or "azure" => "Azure DevOps",
        var other => other,
    };
}

/// <summary>
/// The gate every agent session started from the registry or an extra folder
/// passes before it starts or resumes. It asks <see cref="AgentFolderPolicy.AllowsFrom"/>,
/// which needs a work registry, so it fails closed: with no registry, no work
/// zone or any doubt about the folder, the session does not start, and the
/// answer is a plain sentence saying why.
/// </summary>
public static class AgentFolderGate
{
    /// <summary>Null when an agent may start in <paramref name="folder"/>; otherwise why not.</summary>
    public static string? Refusal(AgentRepoList? list, string? folder, string home, AgentFolderPolicyOptions options)
    {
        if (string.IsNullOrWhiteSpace(folder)) return "It has no folder to start in.";
        if (AgentFolderPolicy.AllowsFrom(list, folder, home, options)) return null;
        if (list == null) return "No repository list for this app has reached this computer, so agents start only where the list allows.";
        if (string.IsNullOrWhiteSpace(options.WorkZone))
            return "No work zone is set for agent folders, so no agent starts from the repository list.";
        if (!string.Equals(list.Zone, options.WorkZone, StringComparison.OrdinalIgnoreCase))
            return "The repository list is not a work list, so no agent starts from it.";
        if (!Directory.Exists(folder)) return AgentRegistrySnapshot.NotHere(folder);
        return $"{folder} is not a work folder, or is one agents are kept out of.";
    }
}

/// <summary>
/// Demo mode's registry: DEMO- and example names under a made-up clone root,
/// with one row whose folder is not on this computer, and the same rows with
/// a problem banner for the capture. Nothing is read from disk.
/// </summary>
public static class AgentRegistryDemo
{
    public const string Root = @"C:\Users\demo\Clones";

    /// <summary>The extra folders Settings lists in demo mode.</summary>
    public static IReadOnlyList<string> ExtraFolders { get; } = new[] { @"C:\Users\demo\Clones\example-notes", @"C:\Users\demo\Clones\DEMO-scratch" };

    public static AgentRegistrySnapshot Snapshot(bool problem = false)
    {
        var entries = new[]
        {
            Entry("example-org/DEMO-infra", "DEMO-infra", "Infrastructure", "github", "example-org/DEMO-infra"),
            Entry("example-org/DEMO-runbooks", "DEMO-runbooks", "Infrastructure", "github", "example-org/DEMO-runbooks"),
            Entry("example-project/DEMO-pipelines", "DEMO-pipelines", "Pipelines", "azure-devops", "example-project/DEMO-pipelines"),
            Entry("example-project/DEMO-archive", "DEMO-archive", "Pipelines", "azure-devops", "example-project/DEMO-archive") with { IsHere = false },
        };
        var list = new AgentRepoList(entries.Where(e => e.IsHere).ToList(), Array.Empty<string>(), AgentRegistrySettings.Defaults with { CloneRoot = Root },
            "example", Array.Empty<string>())
        {
            Listed = entries,
            Surfaces = entries.Select(e => new AgentRepoSurface(e.Id, e.Provider, e.Remote, true, true, true)).ToList(),
        };
        var snapshot = AgentRegistrySnapshot.From(new AgentRegistryResolution(list, null,
            problem ? new AgentRegistryError(AgentRegistryErrorKind.UnsupportedSchema, "2") : null));
        return snapshot;
    }

    private static AgentRepoEntry Entry(string id, string name, string section, string provider, string remote) =>
        new(id, name, Root + "\\" + id.Replace('/', '\\'), section, Kind: "repo", Remote: remote, Provider: provider);
}
