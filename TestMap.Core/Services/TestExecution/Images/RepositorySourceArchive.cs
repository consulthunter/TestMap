using System.Formats.Tar;
using System.Text;
using System.Text.RegularExpressions;
using LibGit2Sharp;

namespace TestMap.Services.TestExecution.Images;

/// <summary>
/// Writes the source of one commit into a tar file, for the image. It reads git's own objects and never the
/// checkout, so a file that isn't in the commit, such as a <c>.env</c> or a result, can't get in.
/// </summary>
internal static partial class RepositorySourceArchive
{
    private const UnixFileMode Plain =
        UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.GroupRead | UnixFileMode.OtherRead;

    private const UnixFileMode Executable =
        Plain | UnixFileMode.UserExecute | UnixFileMode.GroupExecute | UnixFileMode.OtherExecute;

    private const long LargestProjectFile = 1024 * 1024;

    /// <summary>TestMap empties these two before a run, because its own results go there.</summary>
    private static readonly string[] ResultFolders = ["coverage", "mutation"];

    private static readonly string[] ProjectFiles = [".csproj", ".props", ".targets"];

    /// <summary>
    /// What a version tool reads. The config, the hooks and the logs stay out: a config can hold a password.
    /// </summary>
    private static readonly string[] GitFiles = ["HEAD", "packed-refs", "index", "shallow"];

    private static readonly string[] GitFolders = ["refs", "objects"];

    /// <param name="requiredFiles">Files that have to be in the commit, such as the solutions.</param>
    /// <returns>Whether <c>.git</c> went in too.</returns>
    public static bool Write(
        string repositoryDirectory,
        string commitId,
        IReadOnlyList<string> requiredFiles,
        string archivePath)
    {
        using var repository = new Repository(repositoryDirectory);
        var commit = repository.Lookup<Commit>(commitId) ??
                     throw new RepositoryImageException(ImagePhase.Source, "The commit isn't in the repository's checkout.");
        if (requiredFiles.Any(x => commit[x]?.TargetType != TreeEntryTargetType.Blob))
            throw new RepositoryImageException(ImagePhase.Source, "A solution isn't in the commit under this path.");

        using var file = File.Create(archivePath);
        // The same commit has to give the same bytes, or Docker restores and builds again. The Pax format doesn't: .NET
        // writes the number of its process into it.
        using var archive = new TarWriter(file, TarEntryFormat.Gnu);
        var time = commit.Committer.When;
        var needsGit = WriteTree(archive, commit.Tree, string.Empty, time);
        if (needsGit) WriteGit(archive, repository.Info.Path, time);
        return needsGit;
    }

    /// <summary>Whether <c>.git</c> will go in, without writing anything. False when the commit can't be read.</summary>
    public static bool NeedsGit(string repositoryDirectory, string commitId)
    {
        try
        {
            using var repository = new Repository(repositoryDirectory);
            return repository.Lookup<Commit>(commitId) is { } commit && NeedsGit(commit.Tree, string.Empty);
        }
        catch (LibGit2SharpException)
        {
            // Writing the source meets the same problem, and says so.
            return false;
        }
    }

    private static bool NeedsGit(Tree tree, string folder)
    {
        return tree.Any(entry =>
        {
            if (folder.Length == 0 && ResultFolders.Contains(entry.Name, StringComparer.Ordinal)) return false;
            switch (entry.Target)
            {
                case Tree child:
                    return NeedsGit(child, folder + entry.Name + "/");
                case Blob blob when entry.Mode != Mode.SymbolicLink && IsProjectFile(entry.Name) && blob.Size <= LargestProjectFile:
                    using (var content = new MemoryStream())
                    {
                        using (var stream = blob.GetContentStream(new FilteringOptions(folder + entry.Name))) stream.CopyTo(content);
                        return NeedsGit(entry.Name, content);
                    }
                default:
                    return false;
            }
        });
    }

    private static bool IsProjectFile(string name)
    {
        return ProjectFiles.Contains(Path.GetExtension(name), StringComparer.OrdinalIgnoreCase);
    }

    private static bool WriteTree(TarWriter archive, Tree tree, string folder, DateTimeOffset time)
    {
        var needsGit = false;
        foreach (var entry in tree)
        {
            var path = folder + entry.Name;
            if (entry.Name is "" or "." or ".." || entry.Name.Equals(".git", StringComparison.OrdinalIgnoreCase) ||
                entry.Name.IndexOfAny(['/', '\\', '\0']) >= 0)
                throw new RepositoryImageException(ImagePhase.Source, "The commit has a file name that isn't safe to unpack.");
            if (folder.Length == 0 && ResultFolders.Contains(entry.Name, StringComparer.Ordinal)) continue;

            switch (entry.Target)
            {
                case Tree child:
                    needsGit |= WriteTree(archive, child, path + "/", time);
                    break;
                case Blob blob when entry.Mode == Mode.SymbolicLink:
                    archive.WriteEntry(new GnuTarEntry(TarEntryType.SymbolicLink, path)
                    {
                        LinkName = blob.GetContentText(),
                        ModificationTime = time
                    });
                    break;
                case Blob blob:
                    // The filter gives the line ends that the checkout has, by the repository's .gitattributes.
                    using (var content = new MemoryStream())
                    {
                        using (var stream = blob.GetContentStream(new FilteringOptions(path))) stream.CopyTo(content);
                        content.Position = 0;
                        needsGit |= NeedsGit(entry.Name, content);
                        WriteFile(archive, path, content, entry.Mode == Mode.ExecutableFile ? Executable : Plain, time);
                    }

                    break;
                // A submodule is only a pointer. Its files aren't in the checkout either.
            }
        }

        return needsGit;
    }

    private static bool NeedsGit(string name, MemoryStream content)
    {
        if (content.Length > LargestProjectFile || !IsProjectFile(name)) return false;
        return GitVersionTool().IsMatch(Encoding.UTF8.GetString(content.GetBuffer(), 0, (int)content.Length));
    }

    private static void WriteGit(TarWriter archive, string gitDirectory, DateTimeOffset time)
    {
        if (File.Exists(Path.Combine(gitDirectory, "commondir")) ||
            File.Exists(Path.Combine(gitDirectory, "objects", "info", "alternates")))
            throw new RepositoryImageException(
                ImagePhase.Source,
                "The build takes its version from the git history, and part of that is in another folder.");

        foreach (var name in GitFiles.Where(x => File.Exists(Path.Combine(gitDirectory, x))))
            WriteGitFile(archive, gitDirectory, Path.Combine(gitDirectory, name), time);
        foreach (var path in GitFolders
                     .Select(x => Path.Combine(gitDirectory, x))
                     .Where(Directory.Exists)
                     .SelectMany(x => Directory.EnumerateFiles(x, "*", SearchOption.AllDirectories))
                     .Order(StringComparer.Ordinal))
            WriteGitFile(archive, gitDirectory, path, time);

        // Git needs the folder, also when every ref is in packed-refs.
        archive.WriteEntry(new GnuTarEntry(TarEntryType.Directory, ".git/refs/heads/")
        {
            Mode = Executable, ModificationTime = time
        });
        using var config = new MemoryStream("[core]\n\trepositoryformatversion = 0\n\tbare = false\n"u8.ToArray());
        WriteFile(archive, ".git/config", config, Plain, time);
    }

    private static void WriteGitFile(TarWriter archive, string gitDirectory, string path, DateTimeOffset time)
    {
        using var content = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        WriteFile(
            archive, ".git/" + Path.GetRelativePath(gitDirectory, path).Replace('\\', '/'), content, Plain, time);
    }

    private static void WriteFile(TarWriter archive, string path, Stream content, UnixFileMode mode, DateTimeOffset time)
    {
        archive.WriteEntry(new GnuTarEntry(TarEntryType.RegularFile, path)
        {
            DataStream = content, Mode = mode, ModificationTime = time
        });
    }

    [GeneratedRegex(@"""(?:Nerdbank\.GitVersioning|GitVersion[.A-Za-z]*|MinVer)""", RegexOptions.IgnoreCase)]
    private static partial Regex GitVersionTool();
}
