using System.Text.Json;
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

    public RepositoryImageServiceTests()
    {
        _repository.Write("src/A.sln", "x");
        var commit = _repository.Commit("src/A.sln");
        var project = new ProjectModel(directoryPath: _repository.Directory) { OutputPath = _output };
        _service = new RepositoryImageService(new ProjectContext(project), _docker);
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
    public async Task EveryContainer_HasNoNetworkAndNothingOfTheHost()
    {
        await _service.BuildAndCheckAsync(_request);
        await _service.RunMutationAsync(_request, 2);

        var runs = _docker.Commands.Where(x => x.StartsWith("run ", StringComparison.Ordinal)).ToList();
        Assert.Equal(4, runs.Count);
        Assert.All(runs, run => Assert.Contains(" --network none ", run));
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
        Assert.StartsWith("Run 3 found other tests than run 1: 1 missing", error.Message);
        Assert.DoesNotContain(_docker.Commands, x => x.StartsWith("tag ", StringComparison.Ordinal));
        Assert.Equal($"image rm {_request.Name}-unchecked", _docker.Commands[^1]);
        Assert.False(Report().GetProperty("kept").GetBoolean());
        Assert.Equal("check", Report().GetProperty("phase").GetString());
        Assert.Equal(3, Report().GetProperty("runs").GetArrayLength());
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

    private sealed class FakeDocker : IDockerCli
    {
        public List<IReadOnlyList<string>> Calls { get; } = [];
        public List<string> Stages { get; } = [];
        public string? FailingStage { get; set; }
        public bool HasTools { get; set; } = true;
        public bool StartsContainers { get; set; } = true;

        /// <summary>The tests that each run finds. One with an exclamation mark fails. Null leaves no results.</summary>
        public string[]?[] Runs { get; set; } = [["a"], ["a"], ["a"]];

        /// <summary>Every command without the context.</summary>
        public List<string> Commands => Calls.Select(x => string.Join(" ", x.Skip(2))).ToList();

        public async Task<ProcessExecutionResult> RunDockerAsync(IReadOnlyList<string> arguments, Stream? output = null)
        {
            Calls.Add(arguments);
            switch (arguments[2])
            {
                case "build":
                    Assert.True(File.Exists(Path.Combine(arguments[^1], "source.tar")));
                    Stages.Add(arguments[arguments.ToList().IndexOf("--target") + 1]);
                    return Stages[^1] == FailingStage ? Result(1, "", "#9 building\n  error NU1: x\n") : Result(0);
                case "image" when arguments[3] == "inspect":
                    return HasTools ? Result(0, "sha256:id\n") : Result(1);
                case "run":
                    return StartsContainers ? Result(0) : Result(125, "", "no space");
                case "wait":
                    return Result(0, "1\n");
                case "cp":
                    return await CopyAsync(arguments[3], output!);
                default:
                    return Result(0);
            }
        }

        private async Task<ProcessExecutionResult> CopyAsync(string source, Stream output)
        {
            if (source.EndsWith("/mutation", StringComparison.Ordinal))
            {
                await ContainerResultsTests.Archive(ContainerResultsTests.File("mutation/r.json", "{}")).CopyToAsync(output);
                return Result(0);
            }

            var number = source[source.IndexOf(':') - 1] - '0';
            if (Runs[number - 1] is not { } tests) return Result(1, "", "Could not find the file");
            var trx = ContainerResultsTests.Trx(tests
                .Select(x => (x[..1], "a.dll", x[..1], x.EndsWith('!') ? "Failed" : "Passed"))
                .ToArray());
            await ContainerResultsTests.Archive(ContainerResultsTests.File($"coverage/run{number}.trx", trx))
                .CopyToAsync(output);
            return Result(0);
        }

        private static ProcessExecutionResult Result(int exitCode, string output = "", string error = "")
        {
            return new ProcessExecutionResult(exitCode, output, error);
        }
    }
}
