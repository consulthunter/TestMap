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
using TestMap.Services.TestExecution.Collection;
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
    private ProjectContext _context = null!;

    private string TestProject => Path.Combine(_repository.Directory, "src", "A.Tests", "A.Tests.csproj");
    private string SourceProject => Path.Combine(_repository.Directory, "src", "A", "A.csproj");

    public async Task InitializeAsync()
    {
        _repository.Write("src/A.sln", "x");
        _repository.Write("src/A.Tests/A.Tests.csproj", "<Project />");
        _repository.Write("src/A/A.csproj", "<Project />");
        var config = _config = new TestMapConfig();
        config.RuntimeConfig.Docker.DefaultContext = "desktop-linux";
        config.RuntimeConfig.Docker.Images.ValidationSdkAll = "testmap4/validation-sdk-all:latest";
        config.RuntimeConfig.Project.KeepProjectFiles = false;
        config.RuntimeConfig.FilePaths.OutputDirPath = Path.Combine(_root, "Output");

        var solution = Path.Combine(_repository.Directory, "src", "A.sln");
        var tests = TestProject;
        var source = SourceProject;
        _project = new ProjectModel(
            "https://github.com/owner/name", "owner", "name", directoryPath: _repository.Directory,
            logsDirPath: Path.Combine(_root, "Logs"), outputDirPath: Path.Combine(_root, "Output"),
            databasePath: Path.Combine(_root, "study-1", "analysis.db"), config: config)
        {
            Commit = _repository.Commit("src/A.sln", "src/A.Tests/A.Tests.csproj", "src/A/A.csproj"),
            Solutions = [new CSharpSolutionModel([tests, source], filePath: solution)],
            Projects =
            [
                new CSharpProjectModel(
                    [], [], ["net8.0"],
                    new ProjectBuildMetadataModel { IsTestProject = true, BuildTargets = ["net8.0"] },
                    filePath: tests),
                new CSharpProjectModel([], [], ["net8.0"], new ProjectBuildMetadataModel { BuildTargets = ["net8.0"] }, filePath: source)
            ]
        };
        _project.EnsureProjectLogDir();
        _project.EnsureProjectOutputDir();

        await CreateServicesAsync();
    }

    public async Task DisposeAsync()
    {
        (_project.Logger as IDisposable)?.Dispose();
        ReleaseDatabase();
        await _provider.DisposeAsync();
        _repository.Dispose();
        foreach (var file in Directory.GetFiles(_root, "*", SearchOption.AllDirectories))
            File.SetAttributes(file, FileAttributes.Normal);
        Directory.Delete(_root, true);
    }

    private void ReleaseDatabase()
    {
        using var connection = new SqliteConnection(_db.Database.GetConnectionString());
        SqliteConnection.ClearPool(connection);
    }

    /// <summary>As the program does it for each repository: its services, and a database with the layout.</summary>
    private async Task CreateServicesAsync()
    {
        var services = new ServiceCollection();
        _context = new ProjectContext(_project);
        services.AddTestMapServices(new ConfigurationService(_config), _config, _context);
        services.AddScoped<IDockerCli>(_ => _docker);
        _provider = services.BuildServiceProvider();
        _db = _provider.GetRequiredService<TestMapDbContext>();
        Directory.CreateDirectory(Path.GetDirectoryName(_project.DatabasePath!)!);
        await new TestMapDatabaseInitializer().InitializeAsync(_db);
        await SaveProjectAsync();
    }

    private async Task SaveProjectAsync()
    {
        _project.DbId = await _provider.GetRequiredService<ProjectRepository>().InsertOrUpdateAsync(_project);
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
        Assert.Equal(["tests", "tests", "tests", "merge", "mutation"], Steps());
        Assert.All(_docker.Commands, x => Assert.DoesNotContain(_repository.Directory, x));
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
        Assert.Equal("mutation", Steps()[^1]);
        Assert.Empty(_docker.Images);
        // Its layers go first.
        Assert.Equal(
            ["coverage", "mutation", "unchecked"],
            _docker.Commands.Where(x => x.StartsWith("image rm testmap4/repo/owner/name:", StringComparison.Ordinal))
                .Select(x => x[(x.LastIndexOf('-') + 1)..]));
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
        Assert.Single(RepositoryImages());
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
        Assert.DoesNotContain("mutation", Steps());
        Assert.DoesNotContain(_docker.Commands, x =>
            x.StartsWith("run ", StringComparison.Ordinal) && x.Contains("validation-sdk-all", StringComparison.Ordinal));
    }

    /// <summary><c>generate-tests</c> still runs in the shared image, with the same plan.</summary>
    [Fact]
    [Trait("Category", "Unit")]
    public async Task Baseline_InTheSharedImage_RunsTheSameSteps()
    {
        _docker.Runs = [["A", "B!"], null, null];

        var run = await BuildAsync(false);

        Assert.Null(run.FailureAnalysis);
        Assert.Equal(["build", "tests", "merge", "mutation"], Steps());
        Assert.Equal(["A Passed", "B Failed"], (await _db.TestResults.AsNoTracking().ToListAsync())
            .Select(x => $"{x.TestName} {x.Outcome}").Order());
        Assert.NotEmpty(_provider.GetRequiredService<BuildTestService>().LatestMutationReportRaw);
        Assert.Empty(_docker.Stages);
        Assert.Equal(
            ["build.json", "merge.json", "mutation.json", "plan.json", "run.py", "tests.json"],
            Directory.GetFiles(Path.Combine(_project.OutputPath!, "steps", run.RunId)).Select(Path.GetFileName)
                .Order(StringComparer.Ordinal));
    }

    /// <summary>A second test project that ran nothing: what the first gave is stored, and the run is no success.</summary>
    [Fact]
    [Trait("Category", "Unit")]
    public async Task Baseline_WithAPartThatRanNothing_IsNoSuccess()
    {
        var second = Path.Combine(_repository.Directory, "src", "B.Tests", "B.Tests.csproj");
        _repository.Write("src/B.Tests/B.Tests.csproj", "<Project />");
        _repository.Write("src/B.sln", "x");
        _project.Solutions.Add(new CSharpSolutionModel([second], filePath: Path.Combine(_repository.Directory, "src", "B.sln")));
        _project.Projects.Add(new CSharpProjectModel(
            [], [], ["net8.0"], new ProjectBuildMetadataModel { IsTestProject = true, BuildTargets = ["net8.0"] }, filePath: second));
        _docker.RunsNothing.UnionWith(["tests-2", "tests-other-2"]);

        var run = await BuildAsync(false);

        Assert.False(run.Success);
        Assert.Equal(
            ("tests_not_run", "No test ran in src/B.Tests/B.Tests.csproj."),
            (run.FailureAnalysis?.Category, run.FailureAnalysis?.Summary));
        Assert.Single(await _db.TestResults.AsNoTracking().ToListAsync());
    }

    [Fact]
    [Trait("Category", "Unit")]
    public async Task Baseline_WhoseBuildFails_TestsNothing()
    {
        _docker.Exec = new ProcessExecutionResult(1, "a.cs(1,1): error CS0116: x", "");

        var run = await BuildAsync(false);

        Assert.Equal("compilation_failure", run.FailureAnalysis?.Category);
        Assert.Equal(["build"], Steps());
    }

    [Fact]
    [Trait("Category", "Unit")]
    public async Task Baseline_WhoseTestsTakeTooLong_SaysSo()
    {
        _docker.TimedOut.Add("tests-1");
        _docker.Exec = new ProcessExecutionResult(0, "Time limit reached: tests-1 was stopped after 60 minutes.", "");

        var run = await BuildAsync(false);

        Assert.Equal("test_time_limit", run.FailureAnalysis?.Category);
        // They would take as long again with the other coverage tool, and there is nothing to merge.
        Assert.Equal(["build", "tests", "mutation"], Steps());
    }

    [Fact]
    [Trait("Category", "Unit")]
    public async Task Baseline_WhoseMutationRunTakesTooLong_KeepsTheRest()
    {
        _docker.TimedOut.Add("mutation-1");

        var run = await BuildAsync();

        Assert.Equal((true, null, null), (run.Success, run.MutationScore, run.FailureAnalysis));
        Assert.DoesNotContain(
            CollectionRules.CollectionId, (await _db.EnvironmentRecords.AsNoTracking().ToListAsync()).Select(x => x.Question));
    }

    /// <summary>The steps of the plan that ran, in their order.</summary>
    private List<string> Steps()
    {
        return _docker.Commands
            .Where(x => x.Contains("/app/testmap/run.py ", StringComparison.Ordinal))
            .Select(x => x[(x.IndexOf("run.py ", StringComparison.Ordinal) + 7)..]).ToList();
    }

    /// <summary>The images of repositories without the layers on top of them.</summary>
    private List<KeyValuePair<string, string>> RepositoryImages()
    {
        return _docker.Images.Where(x => RepositoryImageName.UnderLayer(x.Key) == null).ToList();
    }

    private Task<TestMap.Models.Testing.TestRunModel> BuildAsync(bool inOwnImage = true)
    {
        return _provider.GetRequiredService<IBuildTestService>().BuildTestAsync(
            BuildTestRunRequest.CreateBaseline(_project.Solutions.Select(x => x.FilePath), useRepositoryImage: inOwnImage));
    }
}
