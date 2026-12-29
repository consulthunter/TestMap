using System.Text.Json;
using Serilog;
using Serilog.Core;
using Serilog.Events;
using TestMap.App;
using TestMap.Execution.Steps;
using TestMap.Models;
using TestMap.Models.Testing;
using TestMap.Rules;
using TestMap.Runs;
using TestMap.Services.TestExecution;
using TestMap.Services.TestExecution.Images;

namespace TestMap.UnitTests.TestExecution.Images;

/// <summary>The whole way from the commit to a kept image, with a stand-in for Docker.</summary>
public sealed class RepositoryImageServiceTests : IDisposable
{
    private const string Tools = "testmap4/validation-sdk-all:latest";

    private readonly TemporaryGitRepository _repository = new();
    private readonly string _output = Directory.CreateTempSubdirectory("testmap-image-output-").FullName;
    private readonly FakeDocker _docker = new();
    private readonly RepositoryImageRequest _request;
    private readonly RepositoryImageService _service;
    private readonly ProjectModel _project;

    public RepositoryImageServiceTests()
    {
        _repository.Write("src/A.sln", "x");
        var commit = _repository.Commit("src/A.sln");
        _project = new ProjectModel(directoryPath: _repository.Directory) { OutputPath = _output };
        _service = new RepositoryImageService(new ProjectContext(_project), _docker);
        _request = new RepositoryImageRequest
        {
            DockerContext = "desktop-linux",
            Name = RepositoryImageName.Create("owner", "name", commit),
            Commit = commit,
            ToolsImage = Tools,
            Solutions = ["src/A.sln"],
            Environment = new RepositoryEnvironment
            {
                Answers = [new EnvironmentAnswer(EnvironmentRules.TargetFrameworkId, "net8.0", "", "", null, "")],
                Configuration = "Release",
                Filter = "Category!=Slow",
                ImageDotNet = new ImageDotNet(["8.0.428"], [], "")
            },
            RunId = "baseline_1",
            Container = new DockerContainerIdentity("testmap4-name-baseline_1", ["testmap.version=4"]),
            LogPath = Path.Combine(_output, "run.log")
        };
    }

    public void Dispose()
    {
        _repository.Dispose();
        Directory.Delete(_output, true);
    }

    [Fact]
    [Trait("Category", "Unit")]
    public async Task BuildAndCheck_WithTheSameTestsEachTime_KeepsTheImage()
    {
        // A failing test is no reason to drop an image.
        _docker.Runs = [["a", "b"], ["b", "a"], ["a", "b!"]];

        await _service.BuildAndCheckAsync(_request);

        Assert.Equal(["sdk", "restored", "built", "ready"], _docker.Stages);
        Assert.Contains($"tag {_request.Name}-unchecked {_request.Name}", _docker.Commands);
        Assert.Equal($"image rm {_request.Name}-unchecked", _docker.Commands[^1]);
        var report = Report();
        Assert.True(report.GetProperty("kept").GetBoolean());
        Assert.Equal("sha256:id", report.GetProperty("imageId").GetString());
        Assert.Equal([2, 2, 2], report.GetProperty("runs").EnumerateArray().Select(x => x.GetProperty("tests").GetInt32()));
        // The results of each run stay, and the first run is the baseline.
        Assert.Equal(3, Directory.GetFiles(_output, "*.trx", SearchOption.AllDirectories).Length);
        Assert.True(File.Exists(Path.Combine(_repository.Directory, "coverage", "run1.trx")));
        Assert.False(File.Exists(Path.Combine(_repository.Directory, "coverage", "run2.trx")));
    }

    [Fact]
    [Trait("Category", "Unit")]
    public async Task BuildAndCheck_WhenARunNeedsASecondCollector_CountsEachTestOnce()
    {
        _docker.RunsTestsTwice = true;
        _docker.Runs = [["A(1)", "B"], ["A(2)", "B"], ["A(3)", "B!"]];

        await _service.BuildAndCheckAsync(_request);

        var report = Report();
        Assert.Equal([1, 1, 1], Assert.Single(report.GetProperty("changedMethods").EnumerateArray())
            .GetProperty("cases").EnumerateArray().Select(x => x.GetInt32()));
        Assert.Equal(
            ["{\"Passed\":2}", "{\"Passed\":2}", "{\"Passed\":1,\"Failed\":1}"],
            report.GetProperty("runs").EnumerateArray().Select(x => JsonSerializer.Serialize(x.GetProperty("outcomes"))));
        // What the baseline saves is issue #90, and stays as it is.
        Assert.Equal(
            ["first1.trx", "run1.trx"],
            Directory.GetFiles(Path.Combine(_repository.Directory, "coverage"), "*.trx").Select(Path.GetFileName).Order());
    }

    [Fact]
    [Trait("Category", "Unit")]
    public async Task EveryContainer_HasNoNetworkAndNothingOfTheHost()
    {
        await _service.BuildAndCheckAsync(_request);
        await _service.RunMutationAsync(_request, 2);

        var runs = _docker.Commands.Where(x => x.StartsWith("run ", StringComparison.Ordinal)).ToList();
        Assert.Equal(4, runs.Count);
        Assert.All(runs, run => Assert.Contains(" --network none ", run));
        // An image that is gone must not be looked for on Docker Hub.
        Assert.All(runs, run => Assert.StartsWith("run -d --pull never ", run));
        Assert.Contains("--framework=net8.0 --configuration=Release --filter=Category!=Slow", runs[0]);
        Assert.Contains($" {_request.Name} python3 -m testmap_runner dotnet-stryker ", runs[3]);
        Assert.EndsWith("--solutions A.sln --stryker-concurrency 2", runs[3]);
        Assert.Equal(4, _docker.Commands.Count(x => x.StartsWith("rm -f testmap4-name-baseline_1-", StringComparison.Ordinal)));
        Assert.All(_docker.Calls.SelectMany(x => x), argument => Assert.DoesNotMatch(
            @"^(?:-v|--volume.*|--mount.*|--build-arg.*|--secret.*|--env.*|-e|--privileged|push|--push)$", argument));
        Assert.All(_docker.Calls, x => Assert.Equal(["--context", "desktop-linux"], x.Take(2)));
    }

    [Fact]
    [Trait("Category", "Unit")]
    public async Task BuildAndCheck_WithOtherTestsInOneRun_KeepsNothingAndSaysWhy()
    {
        _docker.Runs = [["a", "b"], ["a", "b"], ["a"]];

        var error = await Assert.ThrowsAsync<RepositoryImageException>(() => _service.BuildAndCheckAsync(_request));

        Assert.Equal(ImagePhase.Check, error.Phase);
        Assert.StartsWith("Run 3 found other test methods than run 1: 1 missing", error.Message);
        Assert.DoesNotContain(_docker.Commands, x => x.StartsWith("tag ", StringComparison.Ordinal));
        Assert.Equal($"image rm {_request.Name}-unchecked", _docker.Commands[^1]);
        Assert.False(Report().GetProperty("kept").GetBoolean());
        Assert.Equal("check", Report().GetProperty("phase").GetString());
        Assert.Equal(3, Report().GetProperty("runs").GetArrayLength());
    }

    [Fact]
    [Trait("Category", "Unit")]
    public async Task BuildAndCheck_WithRandomArguments_KeepsTheImageAndShowsTheCases()
    {
        _docker.Runs = [["A(1)", "A(2)", "A(3)", "B(7)", "C"], ["A(4)", "B(8)", "C"], ["A(1)", "A(2)", "A(3)", "B(9)", "C"]];
        var log = new List<LogEvent>();
        SetLogger(log);

        await _service.BuildAndCheckAsync(_request);

        var report = Report();
        Assert.True(report.GetProperty("kept").GetBoolean());
        Assert.Equal("methods", report.GetProperty("comparedBy").GetString());
        Assert.Equal(
            ["a.dll N.C.A 3,1,3", "a.dll N.C.B 1,1,1"],
            report.GetProperty("changedMethods").EnumerateArray().Select(x =>
                $"{x.GetProperty("method").GetString()} {string.Join(",", x.GetProperty("cases").EnumerateArray())}"));
        Assert.Equal([5, 3, 5], report.GetProperty("runs").EnumerateArray().Select(x => x.GetProperty("tests").GetInt32()));
        Assert.All(report.GetProperty("runs").EnumerateArray(), x => Assert.Equal(3, x.GetProperty("methods").GetInt32()));
        var warning = Assert.Single(log, x => x.Level == LogEventLevel.Warning);
        Assert.Contains("a.dll N.C.A (3, 1, 3)", warning.RenderMessage());
        Assert.Equal(3, Directory.GetFiles(_output, "*.trx", SearchOption.AllDirectories).Length);
    }

    [Fact]
    [Trait("Category", "Unit")]
    public async Task BuildAndCheck_WithTheSameNames_WarnsOfNothing()
    {
        _docker.Runs = [["A(1)", "C"], ["A(1)", "C"], ["C", "A(1)"]];
        var log = new List<LogEvent>();
        SetLogger(log);

        await _service.BuildAndCheckAsync(_request);

        Assert.DoesNotContain(log, x => x.Level >= LogEventLevel.Warning);
        Assert.Equal("names", Report().GetProperty("comparedBy").GetString());
        Assert.Empty(Report().GetProperty("changedMethods").EnumerateArray());
    }

    [Fact]
    [Trait("Category", "Unit")]
    public async Task BuildAndCheck_RemovesOnlyContainersWithItsOwnLabels()
    {
        _docker.Leftovers = "abc\ndef\n";

        await _service.BuildAndCheckAsync(_request);

        Assert.Equal(
            ["ps --all --quiet --filter label=testmap.version=4", "rm -f abc", "rm -f def"], _docker.Commands.Take(3));
    }

    [Fact]
    [Trait("Category", "Unit")]
    public async Task BuildAndCheck_WithoutAnyResults_KeepsNothing()
    {
        _docker.Runs = [["a"], null, ["a"]];

        var error = await Assert.ThrowsAsync<RepositoryImageException>(() => _service.BuildAndCheckAsync(_request));

        Assert.Equal("Run 2 without a network found no tests.", error.Message);
        Assert.Contains("Could not find the file", File.ReadAllText(_request.LogPath));
    }

    [Theory]
    [Trait("Category", "Unit")]
    [InlineData("sdk", ImagePhase.Sdk, "The .NET versions for the repository couldn't be installed. error NU1: x")]
    [InlineData("restored", ImagePhase.Restore, "The packages of the repository couldn't be restored. error NU1: x")]
    [InlineData("built", ImagePhase.Build, "The repository doesn't build. error NU1: x")]
    [InlineData("ready", ImagePhase.Tools, "Stryker and the runner couldn't be added. error NU1: x")]
    public async Task BuildAndCheck_WhenAStageFails_NamesThePhaseAndRunsNothing(string stage, string phase, string message)
    {
        _docker.FailingStage = stage;

        var error = await Assert.ThrowsAsync<RepositoryImageException>(() => _service.BuildAndCheckAsync(_request));

        Assert.Equal(phase, error.Phase);
        Assert.Equal(message, error.Message);
        var failure = error.ToFailureAnalysis();
        Assert.Equal(("image", $"image_{phase}", message), (failure.Stage, failure.Category, failure.Summary));
        Assert.Contains($"| `{failure.Category}` |", File.ReadAllText(Path.Combine(RepositoryRoot.Path, "Docs", "SETUP.md")));
        Assert.Equal(stage, _docker.Stages[^1]);
        Assert.DoesNotContain(_docker.Commands, x => x.StartsWith("run ", StringComparison.Ordinal));
        Assert.Contains("error NU1: x", File.ReadAllText(_request.LogPath));
    }

    [Fact]
    [Trait("Category", "Unit")]
    public async Task BuildAndCheck_WithoutTheSharedImage_BuildsNothing()
    {
        _docker.HasTools = false;

        var error = await Assert.ThrowsAsync<RepositoryImageException>(() => _service.BuildAndCheckAsync(_request));

        Assert.Equal(ImagePhase.Tools, error.Phase);
        Assert.Empty(_docker.Stages);
    }

    /// <summary>A problem with Docker isn't the repository's fault, and the report has to say so.</summary>
    [Fact]
    [Trait("Category", "Unit")]
    public async Task BuildAndCheck_WhenAContainerDoesNotStart_BlamesDocker()
    {
        _docker.StartsContainers = false;

        await Assert.ThrowsAsync<ProcessExecutionException>(() => _service.BuildAndCheckAsync(_request));

        Assert.StartsWith("TestMap or Docker failed", Report().GetProperty("reason").GetString());
        Assert.Equal($"image rm {_request.Name}-unchecked", _docker.Commands[^1]);
    }

    /// <summary>Only collect-tests uses an image of the repository's own. Experiments get one later.</summary>
    [Fact]
    [Trait("Category", "Unit")]
    public async Task OnlyTheStepOfCollectTests_AsksForTheRepositorysImage()
    {
        var service = new RecordingBuildTestService();

        await new BuildTestInOwnImageStep(service).ExecuteAsync();
        await new BuildTestStep(service).ExecuteAsync();

        Assert.Equal([true, false], service.Requests.Select(x => x.UseRepositoryImage));
        Assert.All(service.Requests, x => Assert.True(x.IsBaseline));
        Assert.Contains(typeof(BuildTestInOwnImageStep), StepsOf(typeof(CollectTestsRun)));
        Assert.DoesNotContain(typeof(BuildTestInOwnImageStep), StepsOf(typeof(ExperimentRun)));
        Assert.DoesNotContain(typeof(BuildTestInOwnImageStep), StepsOf(typeof(GenerateTestsRun)));
    }

    private static IEnumerable<Type> StepsOf(Type run)
    {
        return run.GetConstructors().Single().GetParameters().Select(x => x.ParameterType);
    }

    private void SetLogger(List<LogEvent> events)
    {
        // The project makes its logger itself, together with its log file.
        typeof(ProjectModel).GetProperty(nameof(ProjectModel.Logger))!.SetValue(
            _project, new LoggerConfiguration().WriteTo.Sink(new ListSink(events)).CreateLogger());
    }

    private sealed class ListSink(List<LogEvent> events) : ILogEventSink
    {
        public void Emit(LogEvent logEvent)
        {
            events.Add(logEvent);
        }
    }

    private JsonElement Report()
    {
        var path = Path.Combine(_output, "image", "baseline_1", "image-check.json");
        return JsonDocument.Parse(File.ReadAllText(path)).RootElement.Clone();
    }

    private sealed class RecordingBuildTestService : IBuildTestService
    {
        public List<BuildTestRunRequest> Requests { get; } = [];

        public Task<TestRunModel> BuildTestAsync(BuildTestRunRequest request)
        {
            Requests.Add(request);
            return Task.FromResult(new TestRunModel());
        }
    }
}
