using System.Formats.Tar;
using TestMap.Services.TestExecution.Images;

namespace TestMap.UnitTests.TestExecution.Images;

public sealed class WorkspaceChangesTests : IDisposable
{
    private readonly TemporaryGitRepository _repository = new();
    private readonly string _commit;

    public WorkspaceChangesTests()
    {
        _repository.Write("src/A.cs", "a");
        _repository.Write("src/B.cs", "b");
        _repository.Write("src/C.cs", "c");
        _repository.Write("coverage/tracked.txt", "t");
        _repository.Write(".gitignore", "*.user\nignored/\n");
        _commit = _repository.Commit("src/A.cs", "src/B.cs", "src/C.cs", "coverage/tracked.txt", ".gitignore");
    }

    public void Dispose()
    {
        _repository.Dispose();
    }

    [Fact]
    [Trait("Category", "Unit")]
    public void Read_OfAnUnchangedCheckout_IsEmpty()
    {
        // What builds and runs leave behind is no change of an attempt.
        _repository.Write("src/bin/Debug/A.dll", "x");
        _repository.Write("src/obj/project.assets.json", "x");
        _repository.Write("coverage/a.trx", "x");
        _repository.Write("mutation/r/report.json", "x");

        Assert.True(WorkspaceChanges.Read(_repository.Directory, _commit).IsEmpty);
    }

    [Fact]
    [Trait("Category", "Unit")]
    public void Read_FindsNewChangedAndDeletedFiles()
    {
        _repository.Write("src/A.cs", "a2");
        _repository.Write("src/new/D.cs", "d");
        _repository.Write("coverage/tracked.txt", "t2");
        File.Delete(Path.Combine(_repository.Directory, "src", "B.cs"));

        var changes = WorkspaceChanges.Read(_repository.Directory, _commit);

        Assert.Equal(["coverage/tracked.txt", "src/A.cs", "src/new/D.cs"], changes.Files.Select(x => x.Path));
        Assert.Equal(["src/B.cs"], changes.Deleted);
        Assert.Equal(["coverage/tracked.txt", "src/A.cs", "src/new/D.cs", "src/B.cs"], changes.Paths);
    }

    /// <summary>An agent can stage or commit nothing here, but it can stage.</summary>
    [Fact]
    [Trait("Category", "Unit")]
    public void Read_SeesStagedChangesToo()
    {
        _repository.Write("src/D.cs", "d");
        using (var repository = new LibGit2Sharp.Repository(_repository.Directory))
            LibGit2Sharp.Commands.Stage(repository, "src/D.cs");

        Assert.Equal(["src/D.cs"], WorkspaceChanges.Read(_repository.Directory, _commit).Files.Select(x => x.Path));
    }

    [Fact]
    [Trait("Category", "Unit")]
    public void Read_LeavesOutIgnoredFilesAndNamesTheSourceFiles()
    {
        _repository.Write("ignored/E.cs", "e");
        _repository.Write("src/A.user", "x");

        var changes = WorkspaceChanges.Read(_repository.Directory, _commit);

        Assert.True(changes.IsEmpty);
        Assert.Equal(["ignored/E.cs"], changes.Ignored);
    }

    [Fact]
    [Trait("Category", "Unit")]
    public void Read_LeavesOutLinks()
    {
        if (OperatingSystem.IsWindows()) return; // Making a link needs a right there.
        File.CreateSymbolicLink(Path.Combine(_repository.Directory, "src", "link.cs"), "/etc/passwd");

        var changes = WorkspaceChanges.Read(_repository.Directory, _commit);

        Assert.True(changes.IsEmpty);
        Assert.Equal(["src/link.cs"], changes.Links);
    }

    /// <summary>The image is of the pinned commit, so changes against another one would be the wrong ones.</summary>
    [Fact]
    [Trait("Category", "Unit")]
    public void Read_AtAnotherCommit_Throws()
    {
        _repository.Write("src/A.cs", "a2");
        _repository.Commit("src/A.cs");

        Assert.Throws<InvalidOperationException>(() => WorkspaceChanges.Read(_repository.Directory, _commit));
    }

    [Fact]
    [Trait("Category", "Unit")]
    public void Write_GivesEveryFileTheSameTime()
    {
        _repository.Write("src/A.cs", "a2");
        _repository.Write("src/D.cs", "d");
        File.SetLastWriteTimeUtc(Path.Combine(_repository.Directory, "src", "A.cs"), new DateTime(2001, 1, 1));
        var time = new DateTimeOffset(2030, 1, 2, 3, 4, 5, TimeSpan.Zero);
        using var stream = new MemoryStream();

        WorkspaceChanges.Read(_repository.Directory, _commit).Write(stream, time);

        stream.Position = 0;
        using var reader = new TarReader(stream);
        var found = new List<string>();
        while (reader.GetNextEntry() is { } entry)
        {
            Assert.Equal(time, entry.ModificationTime);
            Assert.False(entry.Mode.HasFlag(UnixFileMode.UserExecute));
            found.Add($"{entry.Name} {new StreamReader(entry.DataStream!).ReadToEnd()}");
        }

        Assert.Equal(["src/A.cs a2", "src/D.cs d"], found);
    }
}
