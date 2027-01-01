using System.Globalization;
using TestMap.Models.Targets;

namespace TestMap.Services.RepoOperations;

public interface IRevisionWorkspaceLock
{
    /// <summary>Takes a folder, or stops with the name of the run that has it.</summary>
    Task<IAsyncDisposable> AcquireAsync(string workspacePath, CancellationToken cancellationToken = default);
}

/// <summary>
/// Keeps two runs out of one folder, through a file beside it that the first one keeps open. The operating system closes the
/// file when a process ends for any reason, so what a crashed run leaves behind stops nobody.
/// </summary>
/// <param name="usedBy">What the second run reads about the first, such as the command.</param>
public sealed class RevisionWorkspaceLock(string usedBy = "TestMap") : IRevisionWorkspaceLock
{
    public static string PathFor(string workspacePath)
    {
        return workspacePath.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + ".lock";
    }

    public async Task<IAsyncDisposable> AcquireAsync(string workspacePath, CancellationToken cancellationToken = default)
    {
        var parent = Directory.GetParent(workspacePath)?.FullName ?? throw new InvalidDataException("Workspace has no parent directory.");
        var path = PathFor(workspacePath);
        // Nobody else can open the locked file, not even to read it. So the name of its owner is in a file of its own.
        var ownerPath = path + "-owner";
        FileStream stream;
        for (var attempt = 1;; attempt++)
            try
            {
                // A run that ends takes its empty folders with it, also the one that this run is about to use.
                Directory.CreateDirectory(parent);
                // Deleted before it is unlocked, so that a run never deletes the file of the next one.
                stream = new FileStream(
                    path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None, 1, FileOptions.DeleteOnClose);
                break;
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                if (File.Exists(path))
                    throw new RepositoryMaterializationException(
                        MaterializationStatus.WorkspaceBusy,
                        $"The folder '{workspacePath}' is in use by {await ReadOwnerAsync(ownerPath)}. Wait until that " +
                        "run has ended, or set another TempDirPath and OutputDirPath.",
                        exception);
                if (attempt == 3) throw;
            }

        try
        {
            await File.WriteAllTextAsync(ownerPath, string.Create(
                CultureInfo.InvariantCulture,
                $"{usedBy}, process {Environment.ProcessId} on {Environment.MachineName}, since {DateTime.UtcNow:yyyy-MM-dd HH:mm} UTC"),
                cancellationToken);
            return new Handle(ownerPath, stream);
        }
        catch
        {
            await stream.DisposeAsync();
            throw;
        }
    }

    private static async Task<string> ReadOwnerAsync(string path)
    {
        try
        {
            var owner = (await File.ReadAllTextAsync(path)).Trim();
            return owner.Length > 0 ? owner : "another run";
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return "another run";
        }
    }

    private sealed class Handle(string ownerPath, FileStream stream) : IAsyncDisposable
    {
        public async ValueTask DisposeAsync()
        {
            try
            {
                File.Delete(ownerPath);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                // The next run writes it anew.
            }

            await stream.DisposeAsync();
        }
    }
}
