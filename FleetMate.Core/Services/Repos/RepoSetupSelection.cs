using System.Text.Json;
using FleetMate.Core.Config;
using Serilog;

namespace FleetMate.Core.Services.Repos;

/// <summary>
/// The setup wizard's Repositories step, as data, for the WPF and WinUI
/// wizards alike: "Where do you keep your code?" The folders start as the
/// ones already chosen, or on a first run the usual places that exist on this
/// PC. Every clone found in them is listed, all selected, and any can be left
/// out. Catalog repositories not on this PC can be picked for cloning, none by
/// default. <see cref="Save"/> watches the folders, tracks the selected
/// clones and records the rest as untracked so they are never picked up behind
/// the person's back; <see cref="CloneSelectedAsync"/> clones in the background.
/// </summary>
public sealed class RepoSetupSelection
{
    private readonly RepoManager _manager;
    private int _scanVersion;

    public RepoSetupSelection(RepoManager manager) => _manager = manager;

    /// <summary>The folders to watch, or null before <see cref="Load"/>.</summary>
    public List<string>? Roots { get; private set; }

    /// <summary>Every clone the scan found in <see cref="Roots"/>.</summary>
    public List<DiscoveredCheckout> Found { get; private set; } = new();

    /// <summary>Paths of found clones the person unticked.</summary>
    public HashSet<string> Skipped { get; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Paths of opt-in clones the person ticked: ones only a VS Code workspace
    /// file names, and ones whose settings can run commands. Those start
    /// unticked, because neither the file nor the settings are their choice.
    /// </summary>
    public HashSet<string> OptedIn { get; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Catalog ids ticked for cloning.</summary>
    public HashSet<string> ToClone { get; } = new(StringComparer.OrdinalIgnoreCase);

    public List<CatalogRepo> Catalog { get; private set; } = new();

    public bool IsScanning { get; private set; }

    public bool IsCatalogLoading { get; private set; }

    public string? CatalogError { get; private set; }

    /// <summary>The step was opened, so Finish saves it; one never opened changes nothing.</summary>
    public bool WasShown { get; private set; }

    public RepoManager Manager => _manager;

    /// <summary>Where ticked catalog repositories are cloned, for the note under the list.</summary>
    public string CloneRoot
    {
        get
        {
            try { return _manager.Settings().CloneRoot; }
            catch (Exception ex) when (IsReadError(ex)) { return RepoSettings.Default.CloneRoot; }
        }
    }

    private static bool IsReadError(Exception ex) => ex is IOException or UnauthorizedAccessException or JsonException;

    public static bool IsOptIn(DiscoveredCheckout checkout) => checkout.FromWorkspace || checkout.RunsCommands;

    public bool IsChosen(DiscoveredCheckout checkout) =>
        IsOptIn(checkout) ? OptedIn.Contains(checkout.Path) : !Skipped.Contains(checkout.Path);

    public bool IsChosen(string path) =>
        Found.FirstOrDefault(c => string.Equals(c.Path, path, StringComparison.OrdinalIgnoreCase)) is { } checkout
            ? IsChosen(checkout) : !Skipped.Contains(path);

    public void SetChosen(string path, bool on)
    {
        var checkout = Found.FirstOrDefault(c => string.Equals(c.Path, path, StringComparison.OrdinalIgnoreCase));
        if (checkout != null && IsOptIn(checkout))
        {
            if (on) OptedIn.Add(path); else OptedIn.Remove(path);
        }
        else if (on) Skipped.Remove(path);
        else Skipped.Add(path);
    }

    /// <summary>The clones with an origin FleetMate can read; the rest cannot be tracked.</summary>
    public List<DiscoveredCheckout> Usable => Found.Where(c => c.Key != null).ToList();

    /// <summary>How many found clones have no readable origin and are left out.</summary>
    public int WithoutRemote => Found.Count(c => c.Key == null);

    /// <summary>The clones as repository records, grouped the way the Repos sidebar groups them.</summary>
    public IReadOnlyList<RepoRecordGroup> FoundGroups() =>
        RepoRecordGroup.Groups(Usable.Select(c => new RepoRecord(c.Key!, null,
            new RepoRegistryEntry { Key = c.Key!, Path = c.Path, Tracked = true })).ToList());

    /// <summary>Catalog repositories not on this PC, grouped for the "Clone more" list.</summary>
    public IReadOnlyList<RepoRecordGroup> AvailableGroups()
    {
        var foundIds = Usable.Select(c => c.Key!.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
        return RepoRecordGroup.Groups(Catalog.Where(c => !foundIds.Contains(c.Id)).Select(c => new RepoRecord(c.Key, c, null)).ToList());
    }

    /// <summary>The note on a found clone: where it is, and why it starts unticked.</summary>
    public string Detail(DiscoveredCheckout checkout) =>
        RepoShell.Abbreviate(checkout.Path)
        + (checkout.FromWorkspace ? " · from a VS Code workspace" : "")
        + (checkout.RunsCommands ? $" · This repository's settings can run commands: {string.Join(", ", checkout.CommandConfig)}" : "");

    public int WorkspaceCount => Usable.Count(c => c.FromWorkspace);

    public int CommandCount => Usable.Count(c => c.RunsCommands);

    /// <summary>The first time the step opens: read the folders and the cached catalog. Later calls change nothing.</summary>
    public void Load()
    {
        WasShown = true;
        if (Roots != null) return;
        RepoSettings settings;
        try { settings = _manager.Settings(); }
        catch (Exception ex) when (IsReadError(ex)) { settings = RepoSettings.Default; }
        Roots = settings.RootsChosen ? settings.ScanRoots.ToList() : RepoDiscovery.ExistingCommonLocations();
        Catalog = AvailableCatalog(_manager.CachedCatalog());
    }

    /// <summary>Add folders the person chose, shown abbreviated and without repeats.</summary>
    public void AddFolders(IEnumerable<string> folders)
    {
        Roots ??= new List<string>();
        foreach (var folder in folders.Select(RepoSettings.Abbreviate))
            if (!Roots.Contains(folder, StringComparer.OrdinalIgnoreCase)) Roots.Add(folder);
    }

    public void RemoveFolder(string root) => Roots?.Remove(root);

    /// <summary>
    /// Look for clones in <see cref="Roots"/>. A scan overtaken by a newer one
    /// is dropped; <paramref name="changed"/> is told when the state moves.
    /// </summary>
    public async Task ScanAsync(Action? changed = null)
    {
        var version = ++_scanVersion;
        IsScanning = true;
        changed?.Invoke();
        try
        {
            var roots = (Roots ?? new List<string>()).ToList();
            var found = roots.Count == 0 ? new List<DiscoveredCheckout>() : await Task.Run(() => _manager.PreviewAsync(roots));
            if (version != _scanVersion) return;
            Found = found;
        }
        catch (Exception ex) when (IsReadError(ex) || ex is RepoException)
        {
            Log.Warning(ex, "[setup] Could not scan for clones");
        }
        finally
        {
            if (version == _scanVersion)
            {
                IsScanning = false;
                changed?.Invoke();
            }
        }
    }

    /// <summary>Ask Azure DevOps and GitHub which repositories the person can see.</summary>
    public async Task LoadCatalogAsync(FleetMateConfig config, Action? changed = null)
    {
        IsCatalogLoading = true;
        CatalogError = null;
        changed?.Invoke();
        try
        {
            var catalog = await _manager.RefreshCatalogAsync(RepoCatalogService.FromConfig(config, _manager.Settings()));
            Catalog = AvailableCatalog(catalog);
            if (catalog.Errors.Count > 0) CatalogError = string.Join(Environment.NewLine, catalog.Errors);
        }
        catch (Exception ex) when (IsReadError(ex) || ex is System.Net.Http.HttpRequestException or RepoException)
        {
            CatalogError = ex.Message;
        }
        finally
        {
            IsCatalogLoading = false;
            changed?.Invoke();
        }
    }

    /// <summary>Catalog repositories worth offering: not archived, not already on this PC.</summary>
    public List<CatalogRepo> AvailableCatalog(RepoCatalog? catalog)
    {
        if (catalog == null) return new();
        HashSet<string> local;
        try { local = _manager.Registry().Repos.Values.Where(e => Directory.Exists(e.Path)).Select(e => e.Key.Id).ToHashSet(StringComparer.OrdinalIgnoreCase); }
        catch (Exception) { local = new(StringComparer.OrdinalIgnoreCase); }
        return catalog.Repos.Where(r => !r.IsArchived && !local.Contains(r.Id)).ToList();
    }

    /// <summary>The Summary step's line for this step.</summary>
    public string Summary()
    {
        var tracked = Usable.Count(IsChosen);
        var parts = new List<string>
        {
            Roots is { Count: > 0 } roots ? "Watching " + string.Join(", ", roots) : "No folders watched",
            $"{tracked} clone{(tracked == 1 ? "" : "s")} tracked",
        };
        if (ToClone.Count > 0) parts.Add($"{ToClone.Count} to clone");
        return string.Join(" · ", parts);
    }

    /// <summary>
    /// Watch the chosen folders, track the ticked clones and record the
    /// unticked ones as untracked. Returns an error to show, or null when it
    /// saved (or the step was never opened).
    /// </summary>
    public string? Save()
    {
        if (!WasShown || Roots == null) return null;
        try
        {
            var roots = Roots.Select(RepoSettings.Abbreviate).ToList();
            _manager.UpdateSettings(s =>
            {
                s.ScanRoots = roots;
                s.RootsChosen = true;
            });
            var usable = Usable;
            // Ticking a flagged clone is the person trusting its settings.
            _manager.Register(usable.Where(IsChosen), track: true, trustCommandConfig: true);
            // Unticked clones from the folders are recorded as untracked so
            // FleetMate never offers them again; unticked workspace proposals
            // are simply left alone.
            _manager.Register(usable.Where(c => !c.FromWorkspace && !IsChosen(c)));
            RepoWorkspaceModel.NotifyRegistryChanged();
            return null;
        }
        catch (Exception ex) when (IsReadError(ex) || ex is RepoException)
        {
            Log.Warning(ex, "[setup] Could not save repositories");
            return $"Couldn't save the repositories:\n{ex.Message}";
        }
    }

    /// <summary>Clone the ticked catalog repositories one at a time; each finished clone tells the workspace to reload.</summary>
    public Task CloneSelectedAsync(Action<Action>? onUi = null)
    {
        var toClone = ToClone.ToList();
        if (toClone.Count == 0) return Task.CompletedTask;
        var manager = _manager;
        return Task.Run(async () =>
        {
            foreach (var id in toClone)
            {
                try
                {
                    await manager.CloneAsync(id);
                    if (onUi != null) onUi(RepoWorkspaceModel.NotifyRegistryChanged);
                    else RepoWorkspaceModel.NotifyRegistryChanged();
                }
                catch (Exception ex) when (ex is RepoException or IOException or UnauthorizedAccessException)
                {
                    Log.Warning(ex, "[setup] Could not clone {Repository}", id);
                }
            }
        });
    }
}
