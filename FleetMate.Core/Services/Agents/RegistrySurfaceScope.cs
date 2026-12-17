using FleetMate.Core.Config;
using FleetMate.Core.Models.Projects;
using FleetMate.Core.Services.Projects;

namespace FleetMate.Core.Services.Agents;

/// <summary>
/// What Development and Projects list in an edition that follows its
/// registry's <c>surfaces</c> (<see cref="AppEdition.FollowsRegistrySurfaces"/>),
/// as the Mac does: Development shows the repositories marked
/// <c>development</c>, and Projects the work of those marked <c>projects</c>.
/// A repository is matched by its provider and its remote's two parts
/// (<c>owner/name</c> on GitHub, <c>project/name</c> on Azure DevOps). With no
/// registry there is no scope, and everything shows as before.
/// </summary>
public sealed class RegistrySurfaceScope
{
    private readonly List<(PullRequestSource Source, string Container, string? Repository)> _development = new();
    private readonly List<(PullRequestSource Source, string Container, string? Repository)> _projects = new();

    public RegistrySurfaceScope(IEnumerable<AgentRepoSurface> surfaces)
    {
        foreach (var surface in surfaces)
        {
            if (SourceOf(surface.Provider) is not { } source || surface.Remote is not { } remote) continue;
            var (container, repository) = Split(remote);
            if (container == null) continue;
            if (surface.Development) _development.Add((source, container, repository));
            if (surface.Projects) _projects.Add((source, container, repository));
        }
    }

    /// <summary>The scope for <paramref name="edition"/>, or null when it shows everything: FleetMate, or no registry.</summary>
    public static RegistrySurfaceScope? For(AppEdition edition, AgentRepoList? list) =>
        edition.FollowsRegistrySurfaces && list != null ? new RegistrySurfaceScope(list.Surfaces) : null;

    /// <summary>Whether Development lists an item of this repository. An item with no repository counts when its container has one.</summary>
    public bool ShowsInDevelopment(PullRequestSource source, string? container, string? repository) =>
        Matches(_development, source, container, repository);

    public bool ShowsInProjects(PullRequestSource source, string? container, string? repository = null) =>
        Matches(_projects, source, container, repository);

    public PullRequestQueue Filter(PullRequestQueue queue)
    {
        var scoped = new PullRequestQueue
        {
            PullRequests = queue.PullRequests.Where(pr => ShowsInDevelopment(pr.Source, pr.Container, pr.Repository)).ToList(),
            Errors = queue.Errors,
        };
        scoped.ViewerNames.UnionWith(queue.ViewerNames);
        return scoped;
    }

    public List<RepositoryCommits> Filter(List<RepositoryCommits> commits) =>
        commits.Where(c => ShowsInDevelopment(c.Source, c.Container, c.Repository)).ToList();

    public List<PipelineRun> Filter(List<PipelineRun> runs) =>
        runs.Where(r => ShowsInDevelopment(r.Source, r.Container, r.Repository)).ToList();

    /// <summary>Work items of the Azure DevOps projects whose repositories are marked for Projects.</summary>
    public List<WorkItem> Filter(List<WorkItem> items) =>
        items.Where(w => ShowsInProjects(PullRequestSource.AzureDevOps, w.Fields.TeamProject)).ToList();

    /// <summary>GitHub issues of repositories marked for Projects; <see cref="GitHubIssueSummary.Repository"/> is <c>owner/name</c>.</summary>
    public List<GitHubIssueSummary> Filter(List<GitHubIssueSummary> issues) =>
        issues.Where(i => Split(i.Repository) is var (owner, name) && ShowsInProjects(PullRequestSource.GitHub, owner, name)).ToList();

    private static bool Matches(List<(PullRequestSource Source, string Container, string? Repository)> list,
        PullRequestSource source, string? container, string? repository)
    {
        if (string.IsNullOrWhiteSpace(container)) return false;
        return list.Any(entry => entry.Source == source
            && string.Equals(entry.Container, container.Trim(), StringComparison.OrdinalIgnoreCase)
            && (string.IsNullOrWhiteSpace(repository) || entry.Repository == null
                || string.Equals(entry.Repository, repository.Trim(), StringComparison.OrdinalIgnoreCase)));
    }

    public static PullRequestSource? SourceOf(string? provider) => AgentRegistrySnapshot.ProviderName(provider) switch
    {
        "GitHub" => PullRequestSource.GitHub,
        "Azure DevOps" => PullRequestSource.AzureDevOps,
        _ => null,
    };

    /// <summary>
    /// A remote's container and repository: <c>owner/name</c> as it is, a clone
    /// address by its path (an Azure DevOps address by the parts around <c>_git</c>),
    /// with <c>.git</c> dropped. (null, null) when there is nothing to read.
    /// </summary>
    public static (string? Container, string? Repository) Split(string? remote)
    {
        if (string.IsNullOrWhiteSpace(remote)) return (null, null);
        var text = remote.Trim();
        if (text.StartsWith("git@", StringComparison.Ordinal) && text.IndexOf(':') is var colon and > 0) text = text[(colon + 1)..];
        else if (Uri.TryCreate(text, UriKind.Absolute, out var uri) && uri.Scheme is "https" or "http" or "ssh") text = uri.AbsolutePath;
        var parts = text.Split('/', StringSplitOptions.RemoveEmptyEntries).Select(Uri.UnescapeDataString).ToList();
        if (parts.Count == 0) return (null, null);
        var git = parts.FindIndex(p => p.Equals("_git", StringComparison.OrdinalIgnoreCase));
        string? container, repository;
        if (git > 0) { container = parts[git - 1]; repository = git + 1 < parts.Count ? parts[git + 1] : null; }
        else if (parts.Count == 1) { container = parts[0]; repository = null; }
        else { container = parts[^2]; repository = parts[^1]; }
        if (repository != null && repository.EndsWith(".git", StringComparison.OrdinalIgnoreCase)) repository = repository[..^4];
        return (container, repository);
    }
}
