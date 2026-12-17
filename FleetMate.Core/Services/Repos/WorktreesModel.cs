namespace FleetMate.Core.Services.Repos;

/// <summary>
/// One linked worktree as the Worktrees pane lists it: where it is, its branch,
/// how many files changed, and how far it is from its upstream, or from the
/// remote's default branch when it has none.
/// </summary>
public sealed record WorktreeItem(RepoWorktree Worktree, int? ChangedCount = null, int Ahead = 0, int Behind = 0,
    string? Base = null, string? StatusError = null)
{
    public string Path => WorktreePaths.Native(Worktree.Path);
    public string? Branch => Worktree.Branch;
    public bool IsMissing => Worktree.IsPrunable;

    /// <summary>The branch, or the commit it is detached at.</summary>
    public string Title => Worktree.Branch
        ?? (Worktree.Head is { Length: >= 8 } head ? $"detached at {head[..8]}" : "detached");

    public string FolderName => System.IO.Path.GetFileName(Path.TrimEnd('\\', '/'));

    /// <summary>The second line: sync and change state, or why it could not be read.</summary>
    public string StatusText
    {
        get
        {
            if (IsMissing) return "Folder missing";
            if (StatusError != null) return "Could not read its status";
            var parts = new List<string>();
            var sync = (Ahead > 0 ? $"↑{Ahead}" : "") + (Behind > 0 ? (Ahead > 0 ? " " : "") + $"↓{Behind}" : "");
            if (sync.Length > 0) parts.Add(sync);
            if (ChangedCount is > 0) parts.Add($"{ChangedCount} changed");
            else if (ChangedCount == 0) parts.Add("clean");
            if (Worktree.IsLocked) parts.Add("locked");
            return parts.Count == 0 ? FolderName : string.Join("   ", parts);
        }
    }

    public string SyncDescription => Base == null ? "" : $"{Ahead} ahead, {Behind} behind {Base}";
}

/// <summary>
/// The selected repository's linked worktrees, as in FleetMate for Mac. The
/// list and each one's status are quick and local; the removal check reads
/// every worktree, so it runs only when asked. One operation at a time, on the
/// repository selected when it began.
/// </summary>
public sealed class WorktreesModel : RepoObservable
{
    private string? _clonePath;
    private IReadOnlyList<WorktreeItem> _items = Array.Empty<WorktreeItem>();
    private IReadOnlyDictionary<string, WorktreeRemovalCheck> _checks = new Dictionary<string, WorktreeRemovalCheck>();
    private bool _isBusy;
    private string? _listProblem;

    /// <summary>Failures for the workspace's error banner: title, message.</summary>
    public Action<string, string>? OnError { get; set; }

    public string? ClonePath => _clonePath;
    public IReadOnlyList<WorktreeItem> Items { get => _items; private set => Set(ref _items, value); }
    /// <summary>Removal checks by worktree path, from Check All. A worktree that moved on since loses its check.</summary>
    public IReadOnlyDictionary<string, WorktreeRemovalCheck> Checks { get => _checks; private set => Set(ref _checks, value); }
    public bool IsBusy { get => _isBusy; private set => Set(ref _isBusy, value); }
    /// <summary>Set when git could not list them, so an error never looks like none.</summary>
    public string? ListProblem { get => _listProblem; private set => Set(ref _listProblem, value); }

    public IReadOnlyList<WorktreeRemovalCheck> Removable =>
        _items.Select(i => _checks.GetValueOrDefault(i.Path)).OfType<WorktreeRemovalCheck>()
            .Where(c => c.Result == WorktreeRemovalCheck.Outcome.Remove).ToList();

    public int ReviewCount => _checks.Values.Count(c => c.Result == WorktreeRemovalCheck.Outcome.Review);

    /// <summary>The header's summary: how many, or what Check All found.</summary>
    public string Summary => _checks.Count == 0
        ? (_items.Count == 0 ? "" : _items.Count.ToString())
        : $"{Removable.Count} finished, {ReviewCount} to review";

    public WorktreeRemovalCheck? CheckFor(string path) => _checks.GetValueOrDefault(path);

    /// <summary>Where a new worktree goes unless the person chooses: <c>.worktrees\&lt;branch&gt;</c> inside the clone.</summary>
    public string? DefaultLocation(string branch) => _clonePath == null ? null
        : System.IO.Path.Combine(_clonePath, ".worktrees", branch.Trim().Replace('/', '-').Replace('\\', '-'));

    /// <summary>Where a new worktree starts unless the person says otherwise: the remote's default branch, else HEAD.</summary>
    public async Task<string> DefaultStartPointAsync() =>
        _clonePath != null && await new GitWorkingCopy(_clonePath).RemoteDefaultBranchAsync() is { } branch ? $"origin/{branch}" : "HEAD";

    public void Attach(string? clonePath)
    {
        _clonePath = clonePath;
        Items = Array.Empty<WorktreeItem>();
        Checks = new Dictionary<string, WorktreeRemovalCheck>();
        ListProblem = null;
        IsBusy = false;
        Raise(nameof(ClonePath));
    }

    private GitWorkingCopy? Clone => _clonePath == null ? null : new GitWorkingCopy(_clonePath);

    private bool IsCurrent(string path) => string.Equals(path, _clonePath, StringComparison.OrdinalIgnoreCase);

    public async Task RefreshAsync()
    {
        if (_clonePath is not { } path) return;
        var clone = new GitWorkingCopy(path);
        try
        {
            var linked = (await clone.ListWorktreesAsync()).Skip(1).ToList();
            var items = await Task.WhenAll(linked.Select(w => ItemAsync(w, clone)));
            if (!IsCurrent(path)) return;
            // A check says nothing about a worktree that moved on since.
            Checks = _checks.Where(pair => linked.Any(w => WorktreePaths.Native(w.Path) == pair.Key
                    && w.Head == pair.Value.Head && w.Branch == pair.Value.Branch))
                .ToDictionary(p => p.Key, p => p.Value);
            if (!items.SequenceEqual(_items)) Items = items;
            ListProblem = null;
        }
        catch (RepoException ex)
        {
            if (!IsCurrent(path)) return;
            Items = Array.Empty<WorktreeItem>();
            Checks = new Dictionary<string, WorktreeRemovalCheck>();
            ListProblem = ex.Message;
        }
        Raise(nameof(Summary));
    }

    /// <summary>One worktree's change count and how far it is from its upstream, or the default branch.</summary>
    internal static async Task<WorktreeItem> ItemAsync(RepoWorktree worktree, GitWorkingCopy clone)
    {
        var folder = WorktreePaths.Native(worktree.Path);
        if (worktree.IsPrunable || !Directory.Exists(folder)) return new WorktreeItem(worktree with { IsPrunable = true });
        try
        {
            var copy = new GitWorkingCopy(folder);
            var snapshot = await copy.StatusAsync();
            var changed = snapshot.Changes.Count(c => c.Kind != RepoChangeKind.Ignored);
            if (snapshot.Upstream != null)
                return new WorktreeItem(worktree, changed, snapshot.Ahead, snapshot.Behind, snapshot.Upstream);
            if (await clone.RemoteDefaultBranchAsync() is not { } branch) return new WorktreeItem(worktree, changed);
            var counts = await copy.InspectAsync(new[] { "rev-list", "--left-right", "--count", $"HEAD...refs/remotes/origin/{branch}" });
            var parts = counts.StandardOutput.Split(new[] { '\t', ' ', '\n', '\r' }, StringSplitOptions.RemoveEmptyEntries);
            return counts.Succeeded && parts.Length == 2 && int.TryParse(parts[0], out var ahead) && int.TryParse(parts[1], out var behind)
                ? new WorktreeItem(worktree, changed, ahead, behind, $"origin/{branch}")
                : new WorktreeItem(worktree, changed);
        }
        catch (RepoException ex)
        {
            return new WorktreeItem(worktree, StatusError: ex.Message);
        }
    }

    /// <summary>Checks every worktree, for the summary and Clean Up.</summary>
    public Task CheckAllAsync() => WorkAsync("Check failed", async (path, clone) =>
    {
        var found = await WorktreeRemovalCheck.InspectAllAsync(clone);
        if (!IsCurrent(path)) return;
        Checks = found.GroupBy(c => WorktreePaths.Native(c.Path)).ToDictionary(g => g.Key, g => g.First());
    });

    /// <summary>
    /// Checks one worktree the person chose. Choosing it stands in for the
    /// quiet period; everything else still applies. The view confirms a
    /// removable one and explains why any other was not removed.
    /// </summary>
    public async Task<WorktreeRemovalCheck?> RequestRemovalAsync(string worktreePath)
    {
        WorktreeRemovalCheck? check = null;
        await WorkAsync("Check failed", async (path, clone) =>
        {
            var found = await WorktreeRemovalCheck.InspectAsync(worktreePath, clone, WorktreeRemovalCheck.Options.Chosen);
            if (IsCurrent(path)) check = found;
        });
        return check;
    }

    /// <summary>
    /// Removes what the person confirmed, each checked again first.
    /// <paramref name="chosen"/> is true when they picked this one worktree.
    /// </summary>
    public Task RemoveAsync(IReadOnlyList<WorktreeRemovalCheck> confirmed, bool chosen) => WorkAsync("Some worktrees were kept", async (_, clone) =>
    {
        var kept = new List<string>();
        foreach (var check in confirmed)
        {
            try
            {
                await WorktreeRemovalCheck.RemoveAsync(check, clone, chosen ? WorktreeRemovalCheck.Options.Chosen : new WorktreeRemovalCheck.Options());
            }
            catch (RepoException ex)
            {
                kept.Add(ex.Message);
            }
        }
        if (kept.Count > 0) throw RepoException.InvalidArgument(string.Join("\n", kept));
    });

    /// <summary>Adds a worktree on a new branch. Returns what went wrong, for the dialog to show, or null.</summary>
    public async Task<string?> AddAsync(string destination, string branch, string startPoint)
    {
        string? problem = null;
        var ran = await WorkAsync("Could not add the worktree", async (_, clone) =>
        {
            try { await clone.AddWorktreeAsync(destination, branch.Trim(), startPoint.Trim()); }
            catch (RepoException ex) { problem = ex.Message; }
        });
        return problem ?? (ran ? null : "Something else is still running.");
    }

    /// <summary>The folder to open a terminal in, once it is checked; reports a refusal.</summary>
    public async Task<string?> FolderForTerminalAsync(string worktreePath)
    {
        if (_clonePath is not { } path) return null;
        var folder = await new GitWorkingCopy(path).VerifiedWorktreeFolderAsync(worktreePath);
        if (!IsCurrent(path)) return null;
        if (folder == null) OnError?.Invoke("Could not open a terminal", $"{worktreePath} is not a folder of one of this repository's worktrees.");
        return folder;
    }

    private async Task<bool> WorkAsync(string title, Func<string, GitWorkingCopy, Task> body)
    {
        if (_isBusy || _clonePath is not { } path) return false;
        IsBusy = true;
        var succeeded = true;
        try
        {
            await body(path, new GitWorkingCopy(path));
        }
        catch (RepoException ex)
        {
            succeeded = false;
            OnError?.Invoke(title, ex.Message);
        }
        // Another repository's own work may have started meanwhile.
        if (IsCurrent(path))
        {
            IsBusy = false;
            await RefreshAsync();
        }
        return succeeded;
    }
}

/// <summary>Worktree operations on a clone, run with argument lists, never a shell string.</summary>
public static class GitWorktreeOperations
{
    /// <summary>Every worktree, the main one first. Unlike <see cref="GitWorkingCopy.WorktreesAsync"/>, a failure throws.</summary>
    public static async Task<List<RepoWorktree>> ListWorktreesAsync(this GitWorkingCopy clone, CancellationToken ct = default)
    {
        var result = await clone.InspectAsync(new[] { "worktree", "list", "--porcelain" }, ct: ct);
        var list = GitOutputParser.Worktrees(result.StandardOutput);
        if (!result.Succeeded || list.Count == 0) throw RepoException.GitFailed("worktree list", result.Message);
        return list;
    }

    /// <summary>The remote's default branch: <c>origin/HEAD</c>, else <c>main</c> or <c>master</c> when origin has one.</summary>
    public static async Task<string?> RemoteDefaultBranchAsync(this GitWorkingCopy clone, CancellationToken ct = default)
    {
        var head = await clone.InspectAsync(new[] { "symbolic-ref", "--quiet", "--short", "refs/remotes/origin/HEAD" }, ct: ct);
        var name = head.StandardOutput.Trim();
        if (head.Succeeded && name.StartsWith("origin/") && name.Length > 7) return name[7..];
        foreach (var candidate in new[] { "main", "master" })
            if ((await clone.InspectAsync(new[] { "show-ref", "--verify", "--quiet", $"refs/remotes/origin/{candidate}" }, ct: ct)).Succeeded)
                return candidate;
        return null;
    }

    /// <summary>
    /// Adds a worktree at <paramref name="destination"/> on a new branch from
    /// <paramref name="startPoint"/>. The branch gets no upstream, so a push
    /// cannot land on the one it came from.
    /// </summary>
    public static async Task AddWorktreeAsync(this GitWorkingCopy clone, string destination, string newBranch, string startPoint, CancellationToken ct = default)
    {
        if (newBranch.Length == 0 || newBranch.StartsWith('-')
            || !(await clone.InspectAsync(new[] { "check-ref-format", "--branch", newBranch }, ct: ct)).Succeeded)
            throw RepoException.InvalidArgument($"'{newBranch}' is not a valid branch name.");
        if (startPoint.Length == 0 || startPoint.StartsWith('-'))
            throw RepoException.InvalidArgument($"'{startPoint}' is not a valid start point.");
        if (!System.IO.Path.IsPathFullyQualified(destination))
            throw RepoException.InvalidArgument("Choose a full path for the worktree.");
        if (File.Exists(destination) || (Directory.Exists(destination) && Directory.EnumerateFileSystemEntries(destination).Any()))
            throw RepoException.DestinationExists(destination);
        var result = await clone.InspectAsync(new[] { "worktree", "add", "--no-track", "-b", newBranch, "--", destination, startPoint }, ct: ct);
        if (!result.Succeeded) throw RepoException.GitFailed("worktree add", result.Message);
    }

    /// <summary>
    /// The real folder of one of this clone's worktrees, for handing to a
    /// terminal. The path comes from the clone's own files, so it must be a
    /// plain folder that git agrees is a worktree of this clone.
    /// </summary>
    public static async Task<string?> VerifiedWorktreeFolderAsync(this GitWorkingCopy clone, string worktree, CancellationToken ct = default)
    {
        var real = WorktreePaths.Real(worktree);
        if (!System.IO.Path.IsPathFullyQualified(real) || !Directory.Exists(real)) return null;
        var question = new[] { "rev-parse", "--path-format=absolute", "--git-common-dir", "--show-toplevel" };
        var theirs = await new GitWorkingCopy(real).InspectAsync(question, ct: ct);
        var ours = await clone.InspectAsync(question, ct: ct);
        var found = WorktreePaths.Lines(theirs.StandardOutput);
        var expected = WorktreePaths.Lines(ours.StandardOutput);
        if (!theirs.Succeeded || !ours.Succeeded || found.Count != 2 || expected.Count != 2) return null;
        return WorktreePaths.Same(found[0], expected[0]) && WorktreePaths.Same(found[1], real) ? real : null;
    }
}
