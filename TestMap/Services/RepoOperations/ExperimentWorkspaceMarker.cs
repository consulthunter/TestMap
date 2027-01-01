using System.Text;
using LibGit2Sharp;
using TestMap.Models.Targets;

namespace TestMap.Services.RepoOperations;

/// <summary>
/// Marks a workspace as in use by a run that changes it for its attempts, <c>experiment</c> or
/// <c>generate-tests</c>, through a file beside it that the run keeps open. The operating system
/// closes the file when the process ends for any reason, so the file tells three cases apart at
/// the next start:
/// <list type="bullet">
/// <item>no file: any uncommitted change is a researcher's and must not be discarded;</item>
/// <item>a file another process holds: a run is going on there;</item>
/// <item>a file nobody holds: a run was interrupted and its leftovers can be discarded.</item>
/// </list>
/// </summary>
public sealed class ExperimentWorkspaceMarker : IDisposable
{
    private readonly string _workspacePath;
    private readonly string _markerPath;
    private readonly FileStream _stream;

    private ExperimentWorkspaceMarker(string workspacePath, string markerPath, FileStream stream)
    {
        _workspacePath = workspacePath;
        _markerPath = markerPath;
        _stream = stream;
    }

    public static string PathFor(string workspacePath)
    {
        return workspacePath.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + ".experiment";
    }

    /// <summary>Marks the workspace as in use until the marker is disposed or the process ends.</summary>
    public static ExperimentWorkspaceMarker Hold(string workspacePath)
    {
        var marker = Open(workspacePath, FileMode.OpenOrCreate);
        marker._stream.SetLength(0);
        marker._stream.Write(Encoding.UTF8.GetBytes(
            $"pid={Environment.ProcessId};started={DateTimeOffset.UtcNow:O}\n"));
        marker._stream.Flush();
        return marker;
    }

    /// <summary>
    /// Takes over the marker an interrupted experiment left behind, or returns null when there is
    /// none. Throws when another process still holds it.
    /// </summary>
    public static ExperimentWorkspaceMarker? TakeOverInterrupted(string workspacePath)
    {
        if (!File.Exists(PathFor(workspacePath))) return null;

        try
        {
            return Open(workspacePath, FileMode.Open);
        }
        catch (FileNotFoundException)
        {
            // Its experiment finished between the check and the open.
            return null;
        }
    }

    /// <summary>
    /// Releases the workspace. The marker file is removed only when the workspace is clean, so an
    /// experiment that stops with an attempt's changes still in place counts as interrupted.
    /// </summary>
    public void Dispose()
    {
        var clean = IsWorkspaceClean();
        _stream.Dispose();
        if (!clean) return;

        try
        {
            File.Delete(_markerPath);
        }
        catch (IOException)
        {
            // Another experiment took the workspace over first and now owns the file.
        }
    }

    private static ExperimentWorkspaceMarker Open(string workspacePath, FileMode mode)
    {
        var markerPath = PathFor(workspacePath);
        try
        {
            return new ExperimentWorkspaceMarker(
                workspacePath,
                markerPath,
                new FileStream(markerPath, mode, FileAccess.ReadWrite, FileShare.None));
        }
        catch (IOException exception) when (exception is not (FileNotFoundException or DirectoryNotFoundException))
        {
            throw new RepositoryMaterializationException(
                MaterializationStatus.WorkspaceBusy,
                "Another run is changing the files of the checkout.",
                exception);
        }
    }

    private bool IsWorkspaceClean()
    {
        try
        {
            // The workspace may have been deleted, which leaves nothing to clean up.
            if (!Directory.Exists(_workspacePath)) return true;

            using var repository = new Repository(_workspacePath);
            return !File.Exists(Path.Combine(repository.Info.Path, "index.lock")) &&
                   !repository.RetrieveStatus().IsDirty;
        }
        catch (Exception exception) when (exception is LibGit2SharpException or IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }
}
