using LibGit2Sharp;
using TestMap.App;
using TestMap.Models;
using TestMap.Models.Configuration;
using TestMap.Services.RepoOperations;
using TestMap.Services.TestGeneration.Workspace;

namespace TestMap.UnitTests.TestGeneration.Workspace;

public sealed class GenerationWorkspaceServiceTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "testmap-generation-" + Guid.NewGuid().ToString("N"));
    private readonly ProjectContext _context;
    private readonly string _commit;

    public GenerationWorkspaceServiceTests()
    {
        var checkout = Path.Combine(_root, "checkout");
        Repository.Init(checkout);
        using var repository = new Repository(checkout);
        File.WriteAllText(Path.Combine(checkout, "Tests.cs"), "one\n");
        File.WriteAllText(Path.Combine(checkout, "Old.cs"), "old\n");
        File.WriteAllText(Path.Combine(checkout, ".gitignore"), "bin/\n");
        Commands.Stage(repository, "*");
        var signature = new Signature("TestMap", "testmap@example.invalid", DateTimeOffset.UtcNow);
        _commit = repository.Commit("first", signature, signature).Sha;

        var output = Directory.CreateDirectory(Path.Combine(_root, "output")).FullName;
        _context = new ProjectContext(
            new ProjectModel(directoryPath: checkout, outputDirPath: output, config: new TestMapConfig())
                { OutputPath = output });
    }

    [Fact]
    public async Task AcceptedTestsGoToABranchAndTheCheckoutStaysAsItWas()
    {
        var before = Describe();
        var workspace = Workspace();
        await workspace.EnsureWorkspaceReadyAsync();

        Write("Tests.cs", "one\ntwo\n");
        await workspace.PersistAcceptedChangesAsync("Add two");
        Assert.Equal(_commit, Head());

        // A failed attempt takes back its own changes, and not the test before it.
        Write("Tests.cs", "broken");
        Write("New/Broken.cs", "broken");
        await workspace.RollbackChangesAsync();
        Assert.Equal("one\ntwo\n", Read("Tests.cs"));
        Assert.False(Directory.Exists(Path.Combine(_context.Project.DirectoryPath, "New")));

        Write("New/More.cs", "more\n");
        File.Delete(Path.Combine(_context.Project.DirectoryPath, "Old.cs"));
        Write("coverage/report.xml", "a result of the run");
        await workspace.PersistAcceptedChangesAsync("Add more");

        Write("Tests.cs", "broken again");
        await workspace.RestoreAsync();

        Assert.Equal(before, Describe());
        using var repository = new Repository(_context.Project.DirectoryPath);
        var branch = Assert.Single(repository.Branches, x => x.FriendlyName.StartsWith("testmap/generation/"));
        Assert.Equal(["Add more", "Add two", "first"], repository.Commits
            .QueryBy(new CommitFilter { IncludeReachableFrom = branch, SortBy = CommitSortStrategies.Topological })
            .Select(x => x.MessageShort));
        Assert.Equal([".gitignore", "New", "Tests.cs"], branch.Tip.Tree.Select(x => x.Path));
        Assert.Equal("one\ntwo\n", ((Blob)branch.Tip["Tests.cs"].Target).GetContentText());
        var patch = await File.ReadAllTextAsync(Assert.Single(Directory.GetFiles(_context.Project.OutputPath!)));
        Assert.Contains("+two", patch);
        Assert.Contains("+more", patch);
        Assert.Contains("-old", patch);
    }

    [Fact]
    public async Task WhatWasAddedForTheTestsIsOnlyKeptWithATest()
    {
        var before = Describe();
        var workspace = Workspace();
        await workspace.EnsureWorkspaceReadyAsync();
        Write("New.Tests/New.Tests.csproj", "<Project />");
        await workspace.KeepChangesAsync();

        Write("New.Tests/Broken.cs", "broken");
        await workspace.RollbackChangesAsync();
        Assert.Equal("<Project />", Read("New.Tests/New.Tests.csproj"));
        Assert.False(File.Exists(Path.Combine(_context.Project.DirectoryPath, "New.Tests", "Broken.cs")));

        await workspace.RestoreAsync();
        Assert.Equal(before, Describe());
        Assert.Empty(Directory.GetFiles(_context.Project.OutputPath!));
    }

    [Fact]
    public async Task AChangedCheckoutIsRefusedAndNotTouched()
    {
        Write("Tests.cs", "a change of the user's");

        var problem = await Assert.ThrowsAsync<InvalidOperationException>(() => Workspace().EnsureWorkspaceReadyAsync());

        Assert.Contains("Tests.cs", problem.Message);
        await new CloneRepoService(_context).CloneRepoAsync();
        Assert.Equal("a change of the user's", Read("Tests.cs"));
    }

    [Fact]
    public async Task TheNextRunTakesBackWhatAStoppedOneLeft()
    {
        var before = Describe();
        // A file that nobody holds is what a killed run leaves.
        await File.WriteAllTextAsync(ExperimentWorkspaceMarker.PathFor(_context.Project.DirectoryPath), "pid=1");
        Write("Tests.cs", "half an attempt");

        await new CloneRepoService(_context).CloneRepoAsync();

        Assert.Equal(before, Describe());
        await Workspace().EnsureWorkspaceReadyAsync();
    }

    private GenerationWorkspaceService Workspace() => new(_context, new RollbackWorkspaceService(_context));

    private void Write(string path, string text)
    {
        var file = Path.Combine(_context.Project.DirectoryPath, path);
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.WriteAllText(file, text);
    }

    private string Read(string path) => File.ReadAllText(Path.Combine(_context.Project.DirectoryPath, path));

    private string Head()
    {
        using var repository = new Repository(_context.Project.DirectoryPath);
        return repository.Head.Tip.Sha;
    }

    /// <summary>The branch, its commit, every file with its text, and what stands beside the checkout.</summary>
    private string Describe()
    {
        using var repository = new Repository(_context.Project.DirectoryPath);
        var folder = _context.Project.DirectoryPath;
        var files = Directory.EnumerateFileSystemEntries(folder, "*", SearchOption.AllDirectories)
            .Where(x => !Path.GetRelativePath(folder, x).StartsWith(".git" + Path.DirectorySeparatorChar))
            .Order()
            .Select(x => File.Exists(x) ? $"{x}={File.ReadAllText(x)}" : x);
        return string.Join("\n", [
            repository.Head.CanonicalName, repository.Head.Tip.Sha, $"{repository.RetrieveStatus().IsDirty}",
            .. files, .. Directory.EnumerateFileSystemEntries(_root).Order()
        ]);
    }

    public void Dispose()
    {
        foreach (var file in Directory.EnumerateFiles(_root, "*", SearchOption.AllDirectories))
            File.SetAttributes(file, FileAttributes.Normal);
        Directory.Delete(_root, true);
    }
}
