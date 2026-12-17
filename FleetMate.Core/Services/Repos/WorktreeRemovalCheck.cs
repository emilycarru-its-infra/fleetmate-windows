namespace FleetMate.Core.Services.Repos;

/// <summary>
/// Whether one linked worktree can be removed without losing work, as
/// FleetMate for Mac decides it. It can only when its commit is proved merged
/// (an ancestor of the remote's default branch) and nothing below gives a
/// reason to keep it. A check that could not run is a reason to keep it.
///
/// This cannot see a program that has the folder open; Windows refuses to
/// delete a folder in use, so <c>git worktree remove</c> then fails and says
/// so. Removal never forces and never deletes a branch.
/// </summary>
public sealed class WorktreeRemovalCheck
{
    public enum ProofKind
    {
        /// <summary>HEAD is an ancestor of the remote's default branch.</summary>
        InDefaultBranch,
    }

    public enum Reason
    {
        MainWorktree, Locked, Missing, Uncommitted, HiddenChanges, IgnoredFiles, Submodules,
        OperationInProgress, NotMerged, CommitsOnlyHere, RecentlyUsed,
        /// <summary>Detached at a commit in the default branch: not proof of a finished task.</summary>
        DetachedOnDefault,
        /// <summary>Its branch was deleted while checked out here, so nothing shows what its files held.</summary>
        BranchMissing,
        /// <summary>A check could not run.</summary>
        Unknown,
    }

    public sealed record Finding(Reason Reason, string Detail);

    /// <summary>What to do with the worktree.</summary>
    public enum Outcome
    {
        /// <summary>Proved finished.</summary>
        Remove,
        /// <summary>Nothing says it is wanted, but it is not proved finished. A person decides.</summary>
        Review,
        /// <summary>Locked, recently used, or the main worktree.</summary>
        Keep,
    }

    public sealed class Options
    {
        /// <summary>How long a worktree must have been left alone. Zero when the person chose this one.</summary>
        public TimeSpan QuietPeriod { get; init; } = TimeSpan.FromDays(3);

        /// <summary>
        /// Ignored files or folders, by name, that a build recreates. Any other
        /// ignored file, such as an <c>.env</c>, keeps the worktree.
        /// </summary>
        public IReadOnlySet<string> Rebuildable { get; init; } = DefaultRebuildable;

        public DateTimeOffset Now { get; init; } = DateTimeOffset.Now;

        public static readonly IReadOnlySet<string> DefaultRebuildable = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "bin", "obj", ".vs", "TestResults", "packages", "node_modules", "__pycache__", ".pytest_cache",
            ".ruff_cache", ".mypy_cache", ".next", "dist", ".build", ".swiftpm", "DerivedData", ".DS_Store",
            "Thumbs.db", "desktop.ini", "tsconfig.tsbuildinfo", ".hugo_build.lock",
        };

        /// <summary>For a worktree the person picked: choosing it stands in for the quiet period.</summary>
        public static Options Chosen => new() { QuietPeriod = TimeSpan.Zero };
    }

    public string Path { get; init; } = "";
    public string? Branch { get; init; }
    public string? Head { get; private set; }
    public ProofKind? Proof { get; private set; }
    /// <summary>Why to keep it. Empty only when removal is safe.</summary>
    public List<Finding> Keep { get; } = new();

    public bool IsRemovable => Proof != null && Head != null && Keep.Count == 0;

    private static readonly Reason[] Settled = { Reason.MainWorktree, Reason.Locked, Reason.RecentlyUsed };

    /// <summary>Anything short of a proof or a plain reason to keep it is for review, a failed check included.</summary>
    public Outcome Result => IsRemovable ? Outcome.Remove : SettledFinding == null ? Outcome.Review : Outcome.Keep;

    /// <summary>The finding that explains the outcome, for a one-line summary.</summary>
    public Finding? MainFinding => SettledFinding ?? Keep.FirstOrDefault();

    private Finding? SettledFinding => Keep.FirstOrDefault(f => Settled.Contains(f.Reason));

    /// <summary>Every reason to keep it, one a line.</summary>
    public string Reasons => string.Join("\n", Keep.Select(f => f.Detail));

    private void Add(Reason reason, string detail) => Keep.Add(new Finding(reason, detail));

    // ── Inspecting ──────────────────────────────────────────────────────

    /// <summary>
    /// Checks every linked worktree of <paramref name="clone"/>. Throws when git
    /// cannot list them, so a failure never looks like a clone with none.
    /// </summary>
    public static async Task<List<WorktreeRemovalCheck>> InspectAllAsync(GitWorkingCopy clone, Options? options = null, CancellationToken ct = default)
    {
        var checks = new List<WorktreeRemovalCheck>();
        // git lists the main worktree first.
        foreach (var worktree in (await clone.ListWorktreesAsync(ct)).Skip(1))
            checks.Add(await InspectAsync(worktree, clone, options ?? new Options(), ct));
        return checks;
    }

    /// <summary>Checks the one linked worktree at <paramref name="path"/>.</summary>
    public static async Task<WorktreeRemovalCheck> InspectAsync(string path, GitWorkingCopy clone, Options? options = null, CancellationToken ct = default)
    {
        var worktree = (await clone.ListWorktreesAsync(ct)).Skip(1).FirstOrDefault(w => WorktreePaths.Same(w.Path, path))
            ?? throw RepoException.InvalidArgument($"{path} is not a linked worktree.");
        return await InspectAsync(worktree, clone, options ?? new Options(), ct);
    }

    internal static async Task<WorktreeRemovalCheck> InspectAsync(RepoWorktree worktree, GitWorkingCopy clone, Options options, CancellationToken ct)
    {
        var check = new WorktreeRemovalCheck { Path = worktree.Path, Branch = worktree.Branch, Head = worktree.Head };
        if (worktree.IsBare) check.Add(Reason.MainWorktree, "The main worktree is never removed");
        if (worktree.IsLocked) check.Add(Reason.Locked, "Locked");
        var folder = WorktreePaths.Native(worktree.Path);
        if (worktree.IsPrunable || !Directory.Exists(folder))
        {
            check.Add(Reason.Missing, "Its folder is missing");
            return check;
        }
        if (worktree.Head is not { } head)
        {
            check.Add(Reason.Unknown, "Could not read its commit");
            return check;
        }
        // git lists a worktree whose branch was deleted with a HEAD of zeros.
        if (head.All(c => c == '0'))
        {
            check.Head = null;
            check.Add(Reason.BranchMissing, $"Its branch {worktree.Branch} no longer exists, so nothing shows what its files held");
            return check;
        }

        var copy = new GitWorkingCopy(folder);
        var folders = await copy.InspectAsync(new[] { "rev-parse", "--path-format=absolute", "--git-dir", "--git-common-dir", "--show-toplevel" }, ct: ct);
        var lines = WorktreePaths.Lines(folders.StandardOutput);
        if (!folders.Succeeded || lines.Count != 3 || !WorktreePaths.Same(lines[2], folder))
        {
            check.Add(Reason.Unknown, "Could not find its git folder");
            return check;
        }
        var gitFolder = WorktreePaths.Native(lines[0]);
        if (WorktreePaths.Same(lines[0], lines[1]))
        {
            check.Add(Reason.MainWorktree, "The main worktree is never removed");
            return check;
        }

        await CheckFilesAsync(copy, options, check, ct);

        bool Exists(string name) => File.Exists(System.IO.Path.Combine(gitFolder, name)) || Directory.Exists(System.IO.Path.Combine(gitFolder, name));
        if (new[] { "rebase-merge", "rebase-apply", "MERGE_HEAD", "CHERRY_PICK_HEAD", "REVERT_HEAD", "BISECT_LOG" }.Any(Exists))
            check.Add(Reason.OperationInProgress, "A merge, rebase or similar is unfinished");
        if (Exists("modules")) check.Add(Reason.Submodules, "It has submodules, which are not checked");

        await ProveMergedAsync(head, clone, check, ct);
        if (worktree.Branch == null && check.Proof == ProofKind.InDefaultBranch)
            check.Add(Reason.DetachedOnDefault, "On no branch, so nothing shows it was for a finished task");
        if (worktree.Branch == null) await CheckDetachedHistoryAsync(head, gitFolder, copy, check, ct);

        var watched = new[] { folder, System.IO.Path.Combine(folder, ".git") }
            .Concat(new[] { "HEAD", "index", System.IO.Path.Combine("logs", "HEAD") }.Select(n => System.IO.Path.Combine(gitFolder, n)));
        var dates = watched.Select(LastWrite).OfType<DateTimeOffset>().ToList();
        if (dates.Count == 0) check.Add(Reason.Unknown, "Could not tell when it was last used");
        else if (options.Now - dates.Max() < options.QuietPeriod) check.Add(Reason.RecentlyUsed, "Used recently");
        return check;
    }

    private static DateTimeOffset? LastWrite(string path)
    {
        try
        {
            if (File.Exists(path)) return File.GetLastWriteTimeUtc(path);
            if (Directory.Exists(path)) return Directory.GetLastWriteTimeUtc(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        return null;
    }

    private static async Task CheckFilesAsync(GitWorkingCopy copy, Options options, WorktreeRemovalCheck check, CancellationToken ct)
    {
        // --ignore-submodules=none comes last, so it wins over the default.
        var status = await copy.InspectAsync(new[] { "status", "--porcelain=v2", "-z", "--untracked-files=normal", "--ignored=matching", "--ignore-submodules=none" },
            new Dictionary<string, string> { ["GIT_OPTIONAL_LOCKS"] = "0" }, ct);
        if (status.Succeeded)
        {
            var changes = GitOutputParser.Status(status.StandardOutput).Changes;
            var changed = changes.Count(c => c.Kind != RepoChangeKind.Ignored);
            if (changed > 0) check.Add(Reason.Uncommitted, CloneRemovalCheck.Count(changed, "uncommitted file"));
            var ignored = changes.Where(c => c.Kind == RepoChangeKind.Ignored
                && !c.Path.Split('/', StringSplitOptions.RemoveEmptyEntries).Any(options.Rebuildable.Contains)).ToList();
            if (ignored.Count > 0)
                check.Add(Reason.IgnoredFiles, $"{CloneRemovalCheck.Count(ignored.Count, "ignored item")} git does not hold, such as {ignored[0].Path}");
        }
        else
        {
            check.Add(Reason.Unknown, "Could not check for changes: " + status.Message);
        }

        // Lowercase is assume-unchanged and S is skip-worktree. Status hides changes to both.
        var flags = await copy.InspectAsync(new[] { "ls-files", "-v", "-z" }, ct: ct);
        if (flags.Succeeded)
        {
            if (flags.StandardOutput.Split('\0').Any(e => e.Length > 0 && (e[0] == 'S' || char.IsLower(e[0]))))
                check.Add(Reason.HiddenChanges, "Some files are set to hide their changes from git status");
        }
        else
        {
            check.Add(Reason.Unknown, "Could not check for hidden changes: " + flags.Message);
        }
    }

    private static async Task ProveMergedAsync(string head, GitWorkingCopy clone, WorktreeRemovalCheck check, CancellationToken ct)
    {
        var branch = await clone.RemoteDefaultBranchAsync(ct);
        if (branch == null)
        {
            check.Add(Reason.Unknown, "Could not check whether it is merged: the remote's default branch is not known");
            return;
        }
        // Replacement objects could make an unmerged commit look merged.
        var ancestor = await clone.InspectAsync(new[] { "merge-base", "--is-ancestor", head, $"refs/remotes/origin/{branch}" },
            new Dictionary<string, string> { ["GIT_NO_REPLACE_OBJECTS"] = "1" }, ct);
        if (ancestor.Succeeded)
        {
            check.Proof = ProofKind.InDefaultBranch;
            return;
        }
        // Exit 1 is "no". Anything else means git could not tell.
        if (ancestor.ExitCode != 1)
        {
            check.Add(Reason.Unknown, "Could not check whether it is merged: " + ancestor.Message);
            return;
        }
        var unpushed = await clone.InspectAsync(new[] { "rev-list", "--count", head, "--not", "--remotes" }, ct: ct);
        var count = unpushed.Succeeded && int.TryParse(unpushed.StandardOutput.Trim(), out var n) ? n : 0;
        check.Add(Reason.NotMerged, count > 0
            ? $"{CloneRemovalCheck.Count(count, "commit")} not on any remote"
            : $"Its commit is not in origin/{branch}");
    }

    /// <summary>Removing a worktree deletes its HEAD log. With no branch, that log can be all that still names earlier commits.</summary>
    private static async Task CheckDetachedHistoryAsync(string head, string gitFolder, GitWorkingCopy copy, WorktreeRemovalCheck check, CancellationToken ct)
    {
        string log;
        try { log = await File.ReadAllTextAsync(System.IO.Path.Combine(gitFolder, "logs", "HEAD"), ct); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            check.Add(Reason.Unknown, "Could not read its history");
            return;
        }
        var commits = log.Split('\n').SelectMany(l => l.Split(' ').Take(2))
            .Where(s => s.Length >= 40 && s.Any(c => c != '0')).Distinct().Order().ToList();
        if (commits.Count == 0) return;
        var count = await copy.InspectAsync(new[] { "rev-list", "--count" }.Concat(commits)
            .Concat(new[] { "--not", head, "--branches", "--remotes", "--tags" }), ct: ct);
        if (!count.Succeeded || !int.TryParse(count.StandardOutput.Trim(), out var number))
        {
            check.Add(Reason.Unknown, "Could not check its earlier commits");
            return;
        }
        if (number > 0) check.Add(Reason.CommitsOnlyHere, $"{CloneRemovalCheck.Count(number, "earlier commit")} no branch holds");
    }

    // ── Removing ────────────────────────────────────────────────────────

    /// <summary>
    /// Removes the worktree <paramref name="reviewed"/> describes, after checking
    /// it again. Stops if it moved to another commit or branch, or now has a
    /// reason to stay. The branch is kept, and git is never forced.
    /// </summary>
    public static async Task RemoveAsync(WorktreeRemovalCheck reviewed, GitWorkingCopy clone, Options? options = null, CancellationToken ct = default)
    {
        var worktree = (await clone.ListWorktreesAsync(ct)).Skip(1).FirstOrDefault(w => WorktreePaths.Same(w.Path, reviewed.Path))
            ?? throw RepoException.InvalidArgument($"{reviewed.Path} is no longer a linked worktree.");
        if (!reviewed.IsRemovable || worktree.Head != reviewed.Head || worktree.Branch != reviewed.Branch)
            throw RepoException.InvalidArgument($"{reviewed.Path} has changed since it was checked.");
        var now = await InspectAsync(worktree, clone, options ?? new Options(), ct);
        if (!now.IsRemovable)
            throw RepoException.InvalidArgument($"{reviewed.Path} was kept: {string.Join("; ", now.Keep.Select(f => f.Detail))}");
        var result = await clone.InspectAsync(new[] { "worktree", "remove", "--", WorktreePaths.Native(worktree.Path) }, ct: ct);
        if (!result.Succeeded) throw RepoException.GitFailed("worktree remove", result.Message);
    }
}

/// <summary>Comparing the paths git prints (forward slashes) with Windows paths.</summary>
internal static class WorktreePaths
{
    public static string Native(string path) =>
        System.IO.Path.DirectorySeparatorChar == '\\' ? path.Replace('/', '\\') : path;

    /// <summary>The full, link-resolved form, without a trailing separator.</summary>
    public static string Real(string path)
    {
        try
        {
            var full = System.IO.Path.GetFullPath(Native(path));
            var trimmed = full.Length > 3 ? full.TrimEnd('\\', '/') : full;
            return GitWorkingCopy.RealPath(trimmed);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or IOException or UnauthorizedAccessException)
        {
            return path;
        }
    }

    public static bool Same(string a, string b) =>
        string.Equals(Real(a), Real(b), OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);

    public static List<string> Lines(string text) =>
        text.Split('\n').Select(l => l.TrimEnd('\r')).Where(l => l.Length > 0).ToList();
}
