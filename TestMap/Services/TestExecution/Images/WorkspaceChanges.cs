using System.Formats.Tar;
using LibGit2Sharp;
using TestMap.Services.AgentTools;
using TestMap.Services.TestExecution.Plan;

namespace TestMap.Services.TestExecution.Images;

/// <summary>
/// What an attempt changed in the checkout, compared with the commit that the repository's image was built from. Only
/// this goes into a container of that image.
/// </summary>
internal sealed class WorkspaceChanges
{
    private static readonly string[] BuildFolders = ["bin", "obj", "TestResults"];
    private static readonly string[] ResultFolders = [PlanWriter.CoverageFolder, "mutation"];

    private readonly string _directory;

    private WorkspaceChanges(string directory)
    {
        _directory = directory;
    }

    /// <summary>New and changed files, from the top of the repository, with forward slashes.</summary>
    public required IReadOnlyList<ChangedFile> Files { get; init; }

    /// <summary>Files of the commit that are gone.</summary>
    public required IReadOnlyList<string> Deleted { get; init; }

    /// <summary>Source files that git ignores, so nobody counts them as a change. They stay out.</summary>
    public required IReadOnlyList<string> Ignored { get; init; }

    /// <summary>Links, which could lead to a file of the host. They stay out too.</summary>
    public required IReadOnlyList<string> Links { get; init; }

    public bool IsEmpty => Files.Count == 0 && Deleted.Count == 0;

    public IEnumerable<string> Paths => Files.Select(x => x.Path).Concat(Deleted);

    public static WorkspaceChanges Read(string directory, string commit)
    {
        using var repository = new Repository(directory);
        if (!string.Equals(repository.Head.Tip?.Sha, commit, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException(
                "The checkout isn't at the commit of the repository's image, so its changes can't be told.");

        var files = new List<ChangedFile>();
        var deleted = new List<string>();
        var ignored = new List<string>();
        var links = new List<string>();
        var status = repository.RetrieveStatus(new StatusOptions
        {
            IncludeUntracked = true,
            RecurseUntrackedDirs = true,
            IncludeIgnored = true,
            RecurseIgnoredDirs = true,
            IncludeUnaltered = false,
            DetectRenamesInIndex = false,
            DetectRenamesInWorkDir = false
        });
        foreach (var entry in status)
        {
            var path = entry.FilePath.Replace('\\', '/');
            var parts = path.Split('/');
            if (parts[0].Equals(".git", StringComparison.OrdinalIgnoreCase)) continue;
            var isTracked = repository.Head.Tip![path] != null;
            if (!isTracked && (IsOutput(parts) || AgentToolChangedPathFilter.IsExcluded(path))) continue;
            if (entry.State.HasFlag(FileStatus.Ignored))
            {
                if (path.EndsWith(".cs", StringComparison.OrdinalIgnoreCase)) ignored.Add(path);
                continue;
            }

            var file = new FileInfo(Path.Combine(directory, Path.Combine(parts)));
            if (IsBehindLink(directory, parts)) links.Add(path);
            else if (file.Exists) files.Add(new ChangedFile(path, IsExecutable(repository, path, file)));
            else if (isTracked) deleted.Add(path);
        }

        return new WorkspaceChanges(directory)
        {
            Files = files.OrderBy(x => x.Path, StringComparer.Ordinal).ToList(),
            Deleted = deleted.Order(StringComparer.Ordinal).ToList(),
            Ignored = ignored,
            Links = links
        };
    }

    /// <summary>
    /// Writes the files as a tar file for <c>docker cp</c>.
    /// </summary>
    /// <param name="time">
    /// The time that every file gets. It has to be later than the build in the image, by the clock of that build. Otherwise
    /// the compiler takes a changed file for an old one, and the tests of the attempt silently don't run.
    /// </param>
    public void Write(Stream stream, DateTimeOffset time)
    {
        using var archive = new TarWriter(stream, TarEntryFormat.Gnu, true);
        foreach (var file in Files)
        {
            using var content = File.OpenRead(Path.Combine(_directory, Path.Combine(file.Path.Split('/'))));
            archive.WriteEntry(new GnuTarEntry(TarEntryType.RegularFile, file.Path)
            {
                DataStream = content,
                ModificationTime = time,
                Mode = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.GroupRead | UnixFileMode.OtherRead |
                       (file.IsExecutable
                           ? UnixFileMode.UserExecute | UnixFileMode.GroupExecute | UnixFileMode.OtherExecute
                           : UnixFileMode.None)
            });
        }
    }

    private static bool IsOutput(string[] parts)
    {
        return ResultFolders.Contains(parts[0], StringComparer.OrdinalIgnoreCase) ||
               parts.SkipLast(1).Any(x => BuildFolders.Contains(x, StringComparer.OrdinalIgnoreCase));
    }

    /// <summary>Whether the file or a folder above it is a link.</summary>
    private static bool IsBehindLink(string directory, string[] parts)
    {
        var path = directory;
        foreach (var part in parts)
        {
            path = Path.Combine(path, part);
            if (new FileInfo(path).LinkTarget != null) return true;
        }

        return false;
    }

    private static bool IsExecutable(Repository repository, string path, FileInfo file)
    {
        return OperatingSystem.IsWindows()
            ? repository.Head.Tip![path]?.Mode == Mode.ExecutableFile
            : file.UnixFileMode.HasFlag(UnixFileMode.UserExecute);
    }
}

internal sealed record ChangedFile(string Path, bool IsExecutable);
