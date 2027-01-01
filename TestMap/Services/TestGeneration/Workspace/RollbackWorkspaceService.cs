using LibGit2Sharp;
using TestMap.App;
using TestMap.Models.Targets;
using TestMap.Services.RepoOperations;

namespace TestMap.Services.TestGeneration.Workspace;

/// <summary>Puts the checkout back to its commit, whatever was changed in it.</summary>
public sealed class RollbackWorkspaceService
{
    private readonly ProjectContext _context;

    public RollbackWorkspaceService(ProjectContext context)
    {
        _context = context;
    }

    public Task EnsureWorkspaceReadyAsync(CancellationToken cancellationToken = default)
    {
        return RollbackChangesAsync(cancellationToken);
    }

    /// <summary>
    /// Discards what a run left in the checkout when it was killed during an attempt. The attempt is repeated on resume. Changes in
    /// a checkout without a leftover marker are not TestMap's, and stay.
    /// </summary>
    public async Task DiscardInterruptedRunAsync(CancellationToken cancellationToken = default)
    {
        var workspacePath = _context.Project.DirectoryPath;
        using var interrupted = ExperimentWorkspaceMarker.TakeOverInterrupted(workspacePath);
        if (interrupted is null) return;

        using (var repository = new Repository(workspacePath))
        {
            var changes = repository.RetrieveStatus()
                .Where(x => x.State != FileStatus.Ignored && x.State != FileStatus.Unaltered)
                .Select(x => x.FilePath)
                .ToList();
            _context.Project.Logger?.Warning(
                "An earlier run was interrupted in {WorkspacePath}. Discarding what it left behind: {Changes}",
                workspacePath,
                changes.Count == 0 ? "no uncommitted changes" : string.Join(", ", changes));
        }

        await RollbackChangesAsync(cancellationToken);
    }

    public Task RollbackChangesAsync(CancellationToken cancellationToken = default)
    {
        string baseCommitSha;
        string gitDirectory;
        using (var head = new Repository(_context.Project.DirectoryPath))
        {
            baseCommitSha = _context.VerifiedBaseCommit ?? head.Head.Tip?.Sha ??
                            throw new InvalidOperationException("Repository has no verified base commit to restore.");
            gitDirectory = head.Info.Path;
        }
        RemoveStaleIndexLock(gitDirectory);
        // Without a pinned commit, the line endings of the checkout were read by now, and stay as they are.
        if (_context.RepositoryTarget != null)
            RepositoryLineEndings.EnsureExactCheckout(_context.Project.DirectoryPath, baseCommitSha);

        var remaining = RestoreBaseCommit(baseCommitSha);
        if (remaining.Count > 0)
        {
            // A path that differs only by line endings survives a forced checkout plus hard reset,
            // because its normalized content already matches. Rewriting the tree from a fresh
            // index puts the committed bytes back.
            _context.Project.Logger?.Warning(
                "Workspace still differs from pinned base commit {BaseCommit} after reset; rewriting the working tree. Remaining: {Remaining}",
                baseCommitSha,
                string.Join(", ", remaining));
            RepositoryLineEndings.RewriteWorkingTree(_context.Project.DirectoryPath, baseCommitSha);
            remaining = RestoreBaseCommit(baseCommitSha);
        }

        if (remaining.Count > 0)
            throw new RepositoryMaterializationException(
                MaterializationStatus.Failed,
                $"Workspace restoration to the pinned base commit failed. Remaining: {string.Join(", ", remaining.Take(20))}");
        _context.CurrentCommit = baseCommitSha.ToLowerInvariant();
        _context.Project.Logger?.Debug("Repository rolled back to pinned base commit {BaseCommit}", baseCommitSha);
        return Task.CompletedTask;
    }

    /// <summary>
    /// Forces the workspace to <paramref name="baseCommitSha"/> and returns what still differs:
    /// a moved HEAD and every non-ignored status entry. Empty means restored.
    /// </summary>
    private List<string> RestoreBaseCommit(string baseCommitSha)
    {
        using var repo = new Repository(_context.Project.DirectoryPath);
        var baseCommit = repo.Lookup<Commit>(baseCommitSha) ??
                         throw new InvalidOperationException("The verified base commit is unavailable locally.");
        // Checking out a commit takes the checkout off its branch, so only when it isn't there already.
        if (repo.Info.IsHeadDetached || repo.Head.Tip?.Id != baseCommit.Id)
            Commands.Checkout(repo, baseCommit, new CheckoutOptions { CheckoutModifiers = CheckoutModifiers.Force });
        repo.Reset(ResetMode.Hard, baseCommit);
        DeleteUntrackedFiles(repo);
        DeleteIgnoredBuildArtifacts(repo.Info.WorkingDirectory);

        var remaining = new List<string>();
        if (!string.Equals(repo.Head.Tip?.Sha, baseCommitSha, StringComparison.OrdinalIgnoreCase))
            remaining.Add($"HEAD at {repo.Head.Tip?.Sha ?? "<none>"}");
        remaining.AddRange(repo.RetrieveStatus()
            .Where(x => x.State != FileStatus.Ignored && x.State != FileStatus.Unaltered)
            .Select(x => $"{x.State} {x.FilePath}"));
        return remaining;
    }

    /// <summary>
    /// Agents run git inside their container against this workspace. One killed mid-command (for
    /// example by its own per-command timeout during <c>git status</c>) leaves <c>index.lock</c>
    /// behind, and every later checkout or reset then fails. Rollback runs after the container has
    /// exited and while TestMap holds the exclusive workspace lock, so no live git process owns it.
    /// </summary>
    private void RemoveStaleIndexLock(string gitDirectory)
    {
        var indexLock = Path.Combine(gitDirectory, "index.lock");
        if (!File.Exists(indexLock)) return;

        _context.Project.Logger?.Warning(
            "Removing stale git index lock {IndexLock} left in the workspace before rollback.",
            indexLock);
        File.Delete(indexLock);
    }

    private static void DeleteUntrackedFiles(Repository repo)
    {
        var status = repo.RetrieveStatus(new StatusOptions());
        var workingDirectory = Path.GetFullPath(repo.Info.WorkingDirectory);
        var untrackedPaths = status.Untracked
            .Select(x => Path.GetFullPath(Path.Combine(workingDirectory, x.FilePath)))
            .Where(x => IsUnderWorkingDirectory(x, workingDirectory))
            .OrderByDescending(x => x.Length)
            .ToList();

        foreach (var path in untrackedPaths)
        {
            if (File.Exists(path)) File.Delete(path);
            else if (Directory.Exists(path)) Directory.Delete(path, true);
        }

        var candidateDirectories = untrackedPaths
            .SelectMany(x => EnumerateParentDirectories(x, workingDirectory))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderByDescending(x => x.Length);

        foreach (var directory in candidateDirectories)
        {
            if (string.Equals(directory, workingDirectory, StringComparison.OrdinalIgnoreCase) ||
                !Directory.Exists(directory) ||
                Directory.EnumerateFileSystemEntries(directory).Any())
                continue;

            Directory.Delete(directory, false);
        }
    }

    private static IEnumerable<string> EnumerateParentDirectories(string path, string workingDirectory)
    {
        var directory = File.Exists(path) ? Path.GetDirectoryName(path) : path;

        while (!string.IsNullOrWhiteSpace(directory) &&
               IsUnderWorkingDirectory(directory, workingDirectory))
        {
            yield return directory;
            directory = Path.GetDirectoryName(directory);
        }
    }

    private static bool IsUnderWorkingDirectory(string path, string workingDirectory)
    {
        var relativePath = Path.GetRelativePath(workingDirectory, path);
        return relativePath != "." &&
               !relativePath.StartsWith("..", StringComparison.Ordinal) &&
               !Path.IsPathRooted(relativePath);
    }

    private static void DeleteIgnoredBuildArtifacts(string workingDirectory)
    {
        var root = Path.GetFullPath(workingDirectory);
        var directories = Directory.EnumerateDirectories(root, "*", SearchOption.AllDirectories)
            .Where(path =>
            {
                var name = Path.GetFileName(path);
                return name.Equals("bin", StringComparison.OrdinalIgnoreCase) ||
                       name.Equals("obj", StringComparison.OrdinalIgnoreCase);
            })
            .Where(path => IsUnderWorkingDirectory(Path.GetFullPath(path), root))
            .Where(path => !Path.GetRelativePath(root, path)
                .Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
                .Any(part => part.Equals(".git", StringComparison.OrdinalIgnoreCase)))
            .OrderByDescending(path => path.Length)
            .ToList();

        foreach (var directory in directories)
        {
            if (Directory.Exists(directory))
                Directory.Delete(directory, recursive: true);
        }
    }
}
