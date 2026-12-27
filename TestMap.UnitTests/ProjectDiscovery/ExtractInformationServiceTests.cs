using Microsoft.CodeAnalysis;
using TestMap.App;
using TestMap.Models;
using TestMap.Models.Code;
using TestMap.Services.ProjectDiscovery;
using TestMap.Services.StaticAnalysis;

namespace TestMap.UnitTests.ProjectDiscovery;

/// <summary>
/// A solution that can't be loaded must not pass for a repository without that code (#38).
/// </summary>
public sealed class ExtractInformationServiceTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("testmap-extract-").FullName;
    private readonly FakeWorkspace _workspace = new();

    [Fact]
    [Trait("Category", "Unit")]
    public async Task ExtractInfoAsync_WhenOneSolutionCannotBeLoaded_StopsAndNamesIt()
    {
        AddSolution("Good.sln");
        AddSolution("Main.sln", new InvalidOperationException("A compatible .NET SDK was not found."));

        var exception = await Assert.ThrowsAsync<InvalidOperationException>(() => CreateService(out _).ExtractInfoAsync());

        Assert.Contains("Main.sln", exception.Message);
        Assert.Contains("A compatible .NET SDK was not found.", exception.Message);
        Assert.DoesNotContain("Good.sln", exception.Message);
    }

    /// <summary>Repositories keep broken solution files as test data.</summary>
    [Fact]
    [Trait("Category", "Unit")]
    public async Task ExtractInfoAsync_SkipsAFileThatIsNoSolution()
    {
        AddSolution("Good.sln");
        AddSolution("TestData.sln", new FormatException("Not a solution file."));

        await CreateService(out var project).ExtractInfoAsync();

        Assert.Equal("Good.sln", Path.GetFileName(Assert.Single(project.Solutions).FilePath));
    }

    [Fact]
    [Trait("Category", "Unit")]
    public async Task ExtractInfoAsync_WhenNoSolutionFileIsValid_Stops()
    {
        AddSolution("Broken.sln", new FormatException("Not a solution file."));

        var exception = await Assert.ThrowsAsync<InvalidOperationException>(() => CreateService(out _).ExtractInfoAsync());

        Assert.Contains("None of its 1 solution files is valid", exception.Message);
    }

    [Fact]
    [Trait("Category", "Unit")]
    public async Task ExtractInfoAsync_WithoutASolutionFile_GoesOnAsBefore()
    {
        await CreateService(out var project).ExtractInfoAsync();

        Assert.Empty(project.Solutions);
    }

    public void Dispose()
    {
        _workspace.Dispose();
        Directory.Delete(_root, recursive: true);
    }

    private void AddSolution(string name, Exception? failure = null)
    {
        var path = Path.Combine(_root, name);
        File.WriteAllText(path, string.Empty);
        if (failure != null) _workspace.Failures[path] = failure;
    }

    private ExtractInformationService CreateService(out ProjectModel project)
    {
        project = new ProjectModel(directoryPath: _root);
        return new ExtractInformationService(new ProjectContext(project), new NoBuildAnalysis(), _workspace);
    }

    private sealed class NoBuildAnalysis : IProjectBuildAnalysisService
    {
        public Task<ProjectBuildMetadataModel> AnalyzeAsync(Project project)
        {
            return Task.FromResult(new ProjectBuildMetadataModel());
        }
    }

    private sealed class FakeWorkspace : IStaticAnalysisWorkspace, IDisposable
    {
        private readonly AdhocWorkspace _workspace = new();

        public Dictionary<string, Exception> Failures { get; } = [];
        public IReadOnlyList<string> WorkspaceFailures => [];

        public void ClearWorkspaceFailures()
        {
        }

        public Task<Solution> OpenSolutionAsync(string solutionPath, CancellationToken cancellationToken = default)
        {
            return Failures.TryGetValue(solutionPath, out var failure)
                ? Task.FromException<Solution>(failure)
                : Task.FromResult(_workspace.CurrentSolution);
        }

        public Task<Project> OpenProjectAsync(string projectPath, CancellationToken cancellationToken = default)
        {
            throw new NotSupportedException();
        }

        public Task<Project> RefreshProjectAsync(string projectPath, CancellationToken cancellationToken = default)
        {
            throw new NotSupportedException();
        }

        public void Dispose()
        {
            _workspace.Dispose();
        }
    }
}
