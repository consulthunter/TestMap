using LibGit2Sharp;
using TestMap.App;
using TestMap.Services.RepoOperations;
using TestMap.Services.TestExecution.Images;

namespace TestMap.Services.TestGeneration.Workspace;

/// <summary>
/// Keeps the accepted tests of a <c>generate-tests</c> run in a branch and leaves the checkout at its commit. The checkout has to
/// stay there while the run goes on too: what an attempt changed is told by comparing it with the commit that the repository's
/// image was built from.
/// </summary>
public sealed class GenerationWorkspaceService(ProjectContext context, RollbackWorkspaceService checkout)
    : IGenerationWorkspaceService
{
    private ExperimentWorkspaceMarker? _inUse;
    private KeptChanges _kept = new([], []);
    private string? _branchName;

    private string Folder => context.Project.DirectoryPath;

    public Task EnsureWorkspaceReadyAsync(CancellationToken cancellationToken = default)
    {
        if (_inUse != null) return Task.CompletedTask;

        var changes = ReadChanges();
        if (!changes.IsEmpty)
            throw new InvalidOperationException(
                "generate-tests needs a checkout without changes. Commit or remove these first: " +
                $"{string.Join(", ", changes.Paths.Take(10))}.");

        // When the run is stopped, the next one knows by this that the changes are an attempt's.
        _inUse = ExperimentWorkspaceMarker.Hold(Folder);
        return Task.CompletedTask;
    }

    public async Task KeepChangesAsync(CancellationToken cancellationToken = default)
    {
        var changes = ReadChanges();
        var files = new List<KeptFile>();
        foreach (var file in changes.Files)
            files.Add(new KeptFile(
                file.Path, await File.ReadAllBytesAsync(HostPath(file.Path), cancellationToken), file.IsExecutable));
        _kept = new KeptChanges(files, changes.Deleted);
    }

    public async Task RollbackChangesAsync(CancellationToken cancellationToken = default)
    {
        await checkout.RollbackChangesAsync(cancellationToken);
        foreach (var file in _kept.Files)
        {
            var path = HostPath(file.Path);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            await File.WriteAllBytesAsync(path, file.Content, cancellationToken);
            if (file.IsExecutable && !OperatingSystem.IsWindows())
                File.SetUnixFileMode(path, File.GetUnixFileMode(path) | UnixFileMode.UserExecute);
        }

        foreach (var path in _kept.Deleted) File.Delete(HostPath(path));
    }

    public async Task PersistAcceptedChangesAsync(string message, CancellationToken cancellationToken = default)
    {
        await KeepChangesAsync(cancellationToken);
        if (_kept.Files.Count + _kept.Deleted.Count == 0) return;

        using var repository = new Repository(Folder);
        var head = repository.Head.Tip;
        var tree = TreeDefinition.From(head);
        foreach (var file in _kept.Files)
            tree.Add(
                file.Path, repository.ObjectDatabase.CreateBlob(file.Path),
                file.IsExecutable ? Mode.ExecutableFile : Mode.NonExecutableFile);
        foreach (var path in _kept.Deleted) tree.Remove(path);

        _branchName ??= FreeBranchName(repository);
        var branch = repository.Branches[_branchName];
        var signature = BuildSignature(repository);
        var commit = repository.ObjectDatabase.CreateCommit(
            signature, signature, message, repository.ObjectDatabase.CreateTree(tree), [branch?.Tip ?? head], true);
        if (branch == null) repository.CreateBranch(_branchName, commit);
        else repository.Refs.UpdateTarget(branch.Reference, commit.Id);
        context.Project.Logger?.Information("Committed the accepted test to the branch {BranchName}.", _branchName);
    }

    public async Task RestoreAsync(CancellationToken cancellationToken = default)
    {
        if (_inUse == null) return;

        await checkout.RollbackChangesAsync(cancellationToken);
        _inUse.Dispose();
        _inUse = null;
        if (_branchName == null) return;

        var patchPath = Path.Combine(context.Project.OutputPath!, $"{_branchName.Replace('/', '-')}.patch");
        using (var repository = new Repository(Folder))
        {
            var patch = repository.Diff.Compare<Patch>(repository.Head.Tip.Tree, repository.Branches[_branchName].Tip.Tree);
            await File.WriteAllTextAsync(patchPath, patch.Content, cancellationToken);
        }

        context.Project.Logger?.Information(
            "The accepted tests are in the branch {BranchName} of {Checkout}, and in {Patch}. The checkout itself is unchanged.",
            _branchName, Folder, patchPath);
    }

    private WorkspaceChanges ReadChanges()
    {
        using var repository = new Repository(Folder);
        return WorkspaceChanges.Read(Folder, repository.Head.Tip.Sha);
    }

    private string HostPath(string path)
    {
        return Path.Combine(Folder, Path.Combine(path.Split('/')));
    }

    private static string FreeBranchName(Repository repository)
    {
        var name = $"testmap/generation/{DateTime.UtcNow:yyyyMMdd-HHmmss}";
        var free = name;
        for (var number = 2; repository.Branches[free] != null; number++) free = $"{name}-{number}";
        return free;
    }

    private static Signature BuildSignature(Repository repository)
    {
        var name = repository.Config.Get<string>("user.name")?.Value;
        var email = repository.Config.Get<string>("user.email")?.Value;

        if (string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(email))
            return new Signature("TestMap", "testmap@example.local", DateTimeOffset.UtcNow);

        return new Signature(name, email, DateTimeOffset.UtcNow);
    }

    private sealed record KeptChanges(IReadOnlyList<KeptFile> Files, IReadOnlyList<string> Deleted);

    private sealed record KeptFile(string Path, byte[] Content, bool IsExecutable);
}
