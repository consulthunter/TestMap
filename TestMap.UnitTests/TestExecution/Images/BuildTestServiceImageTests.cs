using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using TestMap.App;
using TestMap.Models;
using TestMap.Models.Code;
using TestMap.Models.Configuration;
using TestMap.Persistence.Ef;
using TestMap.Persistence.Ef.Repositories;
using TestMap.Rules;
using TestMap.Services;
using TestMap.Services.Configuration;
using TestMap.Services.TestExecution;
using TestMap.Services.TestExecution.Images;

namespace TestMap.UnitTests.TestExecution.Images;

/// <summary>
/// The baseline and the attempts in a repository's own image, from the request to the rows in the database. The services
/// are the real ones, and only Docker is a stand-in.
/// </summary>
public sealed partial class BuildTestServiceImageTests : IAsyncLifetime
{
    private readonly TemporaryGitRepository _repository = new();
    private readonly string _root = Directory.CreateTempSubdirectory("testmap-image-baseline-").FullName;
    private readonly FakeDocker _docker = new();
    private ProjectModel _project = null!;
    private ServiceProvider _provider = null!;
    private TestMapDbContext _db = null!;
    private TestMapConfig _config = null!;

    public async Task InitializeAsync()
    {
        _repository.Write("src/A.sln", "x");
        _repository.Write("src/A.Tests/A.Tests.csproj", "<Project />");
        var config = _config = new TestMapConfig();
        config.RuntimeConfig.Docker.DefaultContext = "desktop-linux";
        config.RuntimeConfig.Docker.Images.ValidationSdkAll = "testmap4/validation-sdk-all:latest";
        config.RuntimeConfig.Project.KeepProjectFiles = false;
        config.RuntimeConfig.FilePaths.OutputDirPath = Path.Combine(_root, "Output");

        var solution = Path.Combine(_repository.Directory, "src", "A.sln");
        var tests = Path.Combine(_repository.Directory, "src", "A.Tests", "A.Tests.csproj");
        _project = new ProjectModel(
            "https://github.com/owner/name", "owner", "name", directoryPath: _repository.Directory,
            logsDirPath: Path.Combine(_root, "Logs"), outputDirPath: Path.Combine(_root, "Output"),
            databasePath: Path.Combine(_root, "test.db"), config: config)
        {
            Commit = _repository.Commit("src/A.sln", "src/A.Tests/A.Tests.csproj"),
            Solutions = [new CSharpSolutionModel([tests], filePath: solution)],
            Projects =
            [
                new CSharpProjectModel(
                    [], [], ["net8.0"],
                    new ProjectBuildMetadataModel { IsTestProject = true, BuildTargets = ["net8.0"] },
                    filePath: tests)
            ]
        };
        _project.EnsureProjectLogDir();
        _project.EnsureProjectOutputDir();

        CreateServices();
        await _db.Database.EnsureCreatedAsync();
        _project.DbId = await _provider.GetRequiredService<ProjectRepository>().InsertOrUpdateAsync(_project);
    }

    public async Task DisposeAsync()
    {
        (_project.Logger as IDisposable)?.Dispose();
        using (var connection = new SqliteConnection(_db.Database.GetConnectionString())) SqliteConnection.ClearPool(connection);
        await _provider.DisposeAsync();
        _repository.Dispose();
        Directory.Delete(_root, true);
    }

    private void CreateServices()
    {
        var services = new ServiceCollection();
        services.AddTestMapServices(new ConfigurationService(_config), _config, new ProjectContext(_project));
        services.AddScoped<IDockerCli>(_ => _docker);
        _provider = services.BuildServiceProvider();
        _db = _provider.GetRequiredService<TestMapDbContext>();
    }

    [Fact]
    [Trait("Category", "Unit")]
    public async Task Baseline_InAKeptImage_StoresTheFirstRunAndTheImage()
    {
        _docker.Runs = [["A", "B"], ["A", "B!"], ["A", "B"]];

        var run = await BuildAsync();

        Assert.Null(run.FailureAnalysis);
        var stored = await _db.TestRuns.AsNoTracking().SingleAsync();
        Assert.True(stored.Success);
        Assert.Equal(run.RunId, stored.RunId);
        // Only the first run is the baseline: two results, and the failure of the second run isn't one of them.
        Assert.Equal(["A Passed", "B Passed"], (await _db.TestResults.AsNoTracking().ToListAsync())
            .Select(x => $"{x.TestName} {x.Outcome}").Order());
        Assert.Matches(
            $@"\Atestmap4/repo/owner/name:{_project.Commit}-[0-9a-f]{{12}}\z",
            (await _db.EnvironmentRecords.AsNoTracking().SingleAsync(x => x.Question == ImageRules.ImageId)).Value);

        var service = _provider.GetRequiredService<BuildTestService>();
        Assert.True(service.LatestRestoreSucceeded && service.LatestBuildSucceeded && service.LatestTestsExecuted);
        Assert.NotEmpty(service.LatestMutationReportRaw);
        var runs = _docker.Commands.Where(x => x.StartsWith("run ", StringComparison.Ordinal)).ToList();
        Assert.Equal(4, runs.Count);
        Assert.Contains("dotnet-stryker", runs[3]);
        Assert.All(runs, x => Assert.DoesNotContain(_repository.Directory, x));
        Assert.False(Directory.Exists(Path.Combine(_repository.Directory, "coverage")));
    }

    /// <summary>Over the limit, the image is there for the mutation run and gone after it.</summary>
    [Fact]
    [Trait("Category", "Unit")]
    public async Task Baseline_OverTheLimit_RemovesTheImageAfterTheMutationRun()
    {
        _project.Config.RuntimeConfig.Docker.RepositoryImages.SizeLimitGb = 1;
        _docker.History = "2000000000\tRUN build\n";

        var run = await BuildAsync();

        Assert.Null(run.FailureAnalysis);
        Assert.Contains(_docker.Commands, x => x.Contains("dotnet-stryker", StringComparison.Ordinal));
        Assert.Empty(_docker.Images);
        Assert.Matches(@"\Aimage rm testmap4/repo/owner/name:.*-unchecked\z", _docker.Commands[^1]);
    }

    [Fact]
    [Trait("Category", "Unit")]
    public async Task Baseline_OfTheSameCommitAgain_BuildsNoImage()
    {
        await BuildAsync();
        _docker.Stages.Clear();

        var run = await BuildAsync();

        Assert.Null(run.FailureAnalysis);
        Assert.Empty(_docker.Stages);
        Assert.Single(_docker.Images);
    }

    [Theory]
    [Trait("Category", "Unit")]
    [InlineData(null, "image_check", true, true)]
    [InlineData("built", "image_build", true, false)]
    [InlineData("restored", "image_restore", false, false)]
    public async Task Baseline_WithoutAnImage_FailsWithThePhaseAndRunsNothingElse(
        string? failingStage, string category, bool restored, bool built)
    {
        _docker.FailingStage = failingStage;
        _docker.Runs = [["A", "B"], ["A"], ["A", "B"]];

        var run = await BuildAsync();

        Assert.Equal(category, run.FailureAnalysis?.Category);
        var stored = await _db.TestRuns.AsNoTracking().SingleAsync();
        Assert.False(stored.Success);
        Assert.Equal(category, stored.FailureAnalysis?.Category);
        Assert.Empty(await _db.TestResults.AsNoTracking().ToListAsync());
        var service = _provider.GetRequiredService<BuildTestService>();
        Assert.Equal((restored, built), (service.LatestRestoreSucceeded, service.LatestBuildSucceeded));
        Assert.True(File.Exists(run.LogPath));
        // No mutation run, and no container of the shared image in its place.
        Assert.DoesNotContain(_docker.Commands, x => x.Contains("dotnet-stryker", StringComparison.Ordinal));
        Assert.DoesNotContain(_docker.Commands, x =>
            x.StartsWith("run ", StringComparison.Ordinal) && x.Contains("validation-sdk-all", StringComparison.Ordinal));
    }

    private Task<TestMap.Models.Testing.TestRunModel> BuildAsync()
    {
        return _provider.GetRequiredService<IBuildTestService>().BuildTestAsync(
            BuildTestRunRequest.CreateBaseline(_project.Solutions.Select(x => x.FilePath), useRepositoryImage: true));
    }
}
