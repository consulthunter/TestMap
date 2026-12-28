using LibGit2Sharp;

namespace TestMap.UnitTests.TestExecution.Images;

/// <summary>A git repository in a temporary folder.</summary>
internal sealed class TemporaryGitRepository : IDisposable
{
    public TemporaryGitRepository()
    {
        Directory = System.IO.Directory.CreateTempSubdirectory("testmap-image-git-").FullName;
        Repository.Init(Directory);
    }

    public string Directory { get; }

    public void Write(string path, string content)
    {
        var full = Path.Combine(Directory, path);
        System.IO.Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        File.WriteAllText(full, content);
    }

    public string Commit(params string[] paths)
    {
        using var repository = new Repository(Directory);
        foreach (var path in paths) Commands.Stage(repository, path);
        var person = new Signature("t", "t@example.com", new DateTimeOffset(2026, 1, 2, 3, 4, 5, TimeSpan.Zero));
        return repository.Commit("c", person, person).Sha;
    }

    public void Dispose()
    {
        // Git marks its objects as read-only, which Windows doesn't delete.
        foreach (var file in System.IO.Directory.GetFiles(Directory, "*", SearchOption.AllDirectories))
            File.SetAttributes(file, FileAttributes.Normal);
        System.IO.Directory.Delete(Directory, true);
    }
}
