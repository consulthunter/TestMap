using TestMap.App;
using TestMap.Models;
using TestMap.Models.Targets;
using TestMap.Services.RepoOperations;

namespace TestMap.UnitTests.RepoOperations;

public sealed class RevisionWorkspaceLockTests
{
    [Fact]
    public async Task AcquireAsync_ContentionFailsAndReleaseAllowsNextOwner()
    {
        var workspace = Path.Combine(Path.GetTempPath(), "testmap-lock-" + Guid.NewGuid().ToString("N"), "workspace");
        var service = new RevisionWorkspaceLock("collect-tests");
        var first = await service.AcquireAsync(workspace);
        try
        {
            var exception = await Assert.ThrowsAsync<RepositoryMaterializationException>(() => service.AcquireAsync(workspace));
            Assert.Equal(MaterializationStatus.WorkspaceBusy, exception.Status);
            Assert.Contains($"in use by collect-tests, process {Environment.ProcessId} on {Environment.MachineName}", exception.Message);
        }
        finally { await first.DisposeAsync(); }

        await using var second = await service.AcquireAsync(workspace);
    }

    [Fact]
    public async Task AcquireAsync_OrphanedUnlockedFile_IsSafelyReused()
    {
        var workspace = Path.Combine(Path.GetTempPath(), "testmap-lock-" + Guid.NewGuid().ToString("N"), "workspace");
        Directory.CreateDirectory(Path.GetDirectoryName(workspace)!);
        await File.WriteAllTextAsync(workspace + ".lock", "orphaned");
        await File.WriteAllTextAsync(workspace + ".lock-owner", "experiment, process 1 on another machine");
        await using (var handle = await new RevisionWorkspaceLock().AcquireAsync(workspace))
            Assert.True(File.Exists(workspace + ".lock"));
        Assert.Empty(Directory.GetFiles(Path.GetDirectoryName(workspace)!));
    }

    [Fact]
    public async Task HoldAsync_KeepsTheCheckoutForTheRunAndTakesItsEmptyFoldersWithIt()
    {
        var root = Path.Combine(Path.GetTempPath(), "testmap-lock-" + Guid.NewGuid().ToString("N"));
        var workspace = Path.Combine(root, "owner", "repo", "commit");
        var context = new ProjectContext(new ProjectModel(directoryPath: workspace, tempDirPath: root));
        await using (await new CheckoutHold(context, new RevisionWorkspaceLock("experiment")).HoldAsync())
        {
            Assert.True(context.HoldsCheckout);
            var second = new CheckoutHold(
                new ProjectContext(new ProjectModel(directoryPath: workspace, tempDirPath: root)), new RevisionWorkspaceLock());
            var problem = await Assert.ThrowsAsync<RepositoryMaterializationException>(() => second.HoldAsync());
            Assert.Contains("in use by experiment", problem.Message);
        }

        Assert.False(context.HoldsCheckout);
        Assert.Empty(Directory.GetFileSystemEntries(root));
        Directory.Delete(root);
    }
}
