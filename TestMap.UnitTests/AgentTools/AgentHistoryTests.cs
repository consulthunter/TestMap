using LibGit2Sharp;
using System.Formats.Tar;
using TestMap.Services.AgentTools;
using TestMap.Services.TestExecution.Images;
using TestMap.UnitTests.TestExecution.Images;

namespace TestMap.UnitTests.AgentTools;

/// <summary>What goes into an agent's container from the checkout, and what comes back.</summary>
public sealed class AgentHistoryTests : IDisposable
{
    private readonly TemporaryGitRepository _repository = new();
    private readonly string _folder = Directory.CreateTempSubdirectory("testmap-agent-").FullName;

    public void Dispose()
    {
        _repository.Dispose();
        foreach (var file in Directory.GetFiles(_folder, "*", SearchOption.AllDirectories)) File.SetAttributes(file, FileAttributes.Normal);
        Directory.Delete(_folder, true);
    }

    [Fact]
    [Trait("Category", "Unit")]
    public async Task History_EndsAtTheCommit()
    {
        _repository.Write("a.cs", "1");
        var first = _repository.Commit("a.cs");
        _repository.Write("a.cs", "2");
        var pinned = _repository.Commit("a.cs");
        _repository.Write("a.cs", "the change that the agent is asked for");
        var later = _repository.Commit("a.cs");
        using (var checkout = new Repository(_repository.Directory))
        {
            checkout.Tags.Add("v1", first);
            checkout.Tags.Add("v3", later);
            Commands.Checkout(checkout, pinned);
        }

        await using var archive = new MemoryStream();
        await AgentHistory.WriteAsync(_repository.Directory, archive, CancellationToken.None);
        archive.Position = 0;
        await TarFile.ExtractToDirectoryAsync(archive, _folder, false);

        using var history = new Repository(_folder);
        Assert.Equal(pinned, history.Head.Tip.Sha);
        Assert.Equal(
            new[] { first, pinned }.ToHashSet(),
            history.Commits.QueryBy(new CommitFilter { IncludeReachableFrom = history.Refs }).Select(x => x.Sha).ToHashSet());
        Assert.Equal(["v1"], history.Tags.Select(x => x.FriendlyName));
        Assert.Null(history.Lookup(later));
        Assert.Empty(history.Network.Remotes);
    }

    [Fact]
    [Trait("Category", "Unit")]
    public void Changes_GoIntoTheCheckout_ButNotIntoGitOrThroughALink()
    {
        _repository.Write("tests/Old.cs", "old");
        _repository.Write("tests/Gone.cs", "gone");
        var commit = _repository.Commit("tests/Old.cs", "tests/Gone.cs");
        var outside = Directory.CreateDirectory(Path.Combine(_folder, "outside")).FullName;
        if (!OperatingSystem.IsWindows()) Directory.CreateSymbolicLink(Path.Combine(_repository.Directory, "link"), outside);
        var attempt = Directory.CreateDirectory(Path.Combine(_folder, "attempt")).FullName;
        using (var writer = new TarWriter(File.Create(Path.Combine(attempt, AgentChanges.ArchiveName))))
        {
            Add("tests/Old.cs", "new");
            Add("tests/new/Ünïcode Tests.cs", "x");
            Add(".git/hooks/post-checkout", "x");
            Add("sub/.GIT/config", "x");
            if (!OperatingSystem.IsWindows()) Add("link/Out.cs", "x");
            writer.WriteEntry(new PaxTarEntry(TarEntryType.SymbolicLink, "tests/Link.cs") { LinkName = "/etc/passwd" });

            void Add(string name, string text) => writer.WriteEntry(
                new PaxTarEntry(TarEntryType.RegularFile, name) { DataStream = new MemoryStream(System.Text.Encoding.UTF8.GetBytes(text)) });
        }

        File.WriteAllText(Path.Combine(attempt, AgentChanges.DeletedName), "tests/Gone.cs\0.git/HEAD\0");

        var leftOut = AgentChanges.Apply(attempt, _repository.Directory);

        Assert.Equal(OperatingSystem.IsWindows() ? 4 : 5, leftOut.Count);
        Assert.Empty(Directory.GetFiles(outside));
        Assert.Equal("new", File.ReadAllText(Path.Combine(_repository.Directory, "tests", "Old.cs")));
        Assert.True(File.Exists(Path.Combine(_repository.Directory, ".git", "HEAD")));
        var changes = WorkspaceChanges.Read(_repository.Directory, commit);
        Assert.Equal(["tests/Old.cs", "tests/new/Ünïcode Tests.cs"], changes.Files.Select(x => x.Path));
        Assert.Equal(["tests/Gone.cs"], changes.Deleted);
    }

    /// <summary>An agent that works in the checkout itself leaves no such files.</summary>
    [Fact]
    [Trait("Category", "Unit")]
    public void Changes_OfAnAgentInTheCheckout_AreThereAlready()
    {
        Assert.Empty(AgentChanges.Apply(_folder, _repository.Directory));
    }

    [Fact]
    [Trait("Category", "Unit")]
    public void NewTestInAnIgnoredFolder_CountsAsAChange_UntilTheCheckoutIsPutBack()
    {
        _repository.Write(".gitignore", "local/\n");
        var commit = _repository.Commit(".gitignore");
        _repository.Write("local/NewTests.cs", "new");
        _repository.Write("local/notes.txt", "new");
        Assert.True(WorkspaceChanges.Read(_repository.Directory, commit).IsEmpty);

        AgentChanges.KeepIgnored(_repository.Directory, ["local/NewTests.cs", "local/notes.txt", "missing.cs"]);

        Assert.Equal(["local/NewTests.cs"], WorkspaceChanges.Read(_repository.Directory, commit).Files.Select(x => x.Path));
        using var repository = new Repository(_repository.Directory);
        repository.Reset(ResetMode.Hard, commit);
        Assert.False(File.Exists(Path.Combine(_repository.Directory, "local", "NewTests.cs")));
    }
}
