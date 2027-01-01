using LibGit2Sharp;
using TestMap.Services.TestExecution.Images;

namespace TestMap.Services.AgentTools;

/// <summary>Puts what an agent changed in its container into the checkout, where a patch is measured.</summary>
internal static class AgentChanges
{
    /// <summary>The new content of every file that isn't deleted, from <c>agent-runner-lib.sh</c>.</summary>
    public const string ArchiveName = "changes.tar";

    /// <summary>With a zero byte after each name.</summary>
    public const string DeletedName = "deleted-files.txt";

    /// <returns>The paths that were left out, because they are in <c>.git</c> or behind a link.</returns>
    public static IReadOnlyList<string> Apply(string artifactPath, string checkout)
    {
        var leftOut = new List<string>();
        var archive = Path.Combine(artifactPath, ArchiveName);
        if (File.Exists(archive))
        {
            var unpacked = Directory.CreateTempSubdirectory("testmap4-changes-");
            try
            {
                using (var stream = File.OpenRead(archive))
                    if (ContainerResults.Unpack(stream, unpacked.FullName) is > 0 and var links)
                        leftOut.Add($"{links} links");
                foreach (var file in unpacked.EnumerateFiles("*", SearchOption.AllDirectories))
                {
                    var path = Path.GetRelativePath(unpacked.FullName, file.FullName);
                    if (Find(checkout, path) is not { } target)
                    {
                        leftOut.Add(path);
                        continue;
                    }

                    Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                    // Copied into the file that is there, so that it keeps its permissions.
                    using var from = file.OpenRead();
                    using var to = new FileStream(target, FileMode.Create, FileAccess.Write);
                    from.CopyTo(to);
                }
            }
            finally
            {
                unpacked.Delete(true);
            }
        }

        var deleted = Path.Combine(artifactPath, DeletedName);
        if (File.Exists(deleted))
            foreach (var path in File.ReadAllText(deleted).Split('\0', StringSplitOptions.RemoveEmptyEntries))
                if (Find(checkout, path) is { } target) File.Delete(target);
                else leftOut.Add(path);

        return leftOut;
    }

    /// <summary>
    /// Takes new source files that the repository's <c>.gitignore</c> covers into git's index, so that they count as a change.
    /// Putting the checkout back takes them away again.
    /// </summary>
    public static void KeepIgnored(string checkout, IReadOnlyList<string> changedFiles)
    {
        using var repository = new Repository(checkout);
        foreach (var path in changedFiles)
            if (path.EndsWith(".cs", StringComparison.OrdinalIgnoreCase) && Find(checkout, path) is { } file &&
                File.Exists(file) && repository.RetrieveStatus(path) == FileStatus.Ignored)
                Commands.Stage(repository, path, new StageOptions { IncludeIgnored = true });
    }

    /// <returns>The path in the checkout, or null when it leads somewhere else.</returns>
    private static string? Find(string checkout, string path)
    {
        var current = Path.GetFullPath(checkout);
        foreach (var part in path.Replace(Path.DirectorySeparatorChar, '/').Split('/'))
        {
            // Windows leaves out dots and spaces at the end, and has a second, short name for ".git".
            var name = part.TrimEnd('.', ' ');
            if (name.Length == 0 || name.Equals(".git", StringComparison.OrdinalIgnoreCase) ||
                name.StartsWith("git~", StringComparison.OrdinalIgnoreCase) || part.Contains(':')) return null;
            current = Path.Combine(current, part);
            if (new FileInfo(current).LinkTarget != null) return null;
        }

        return current;
    }
}
