using System.Text.Json;
using Serilog;
using Serilog.Core;
using Serilog.Events;
using TestMap.App;
using TestMap.Execution.Steps;
using TestMap.Models;
using TestMap.Models.Configuration;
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
    private readonly TestMapConfig _config = new();
    private readonly RepositoryImageRequest _request;
    private readonly RepositoryImageService _service;
    private readonly ProjectModel _project;

    public RepositoryImageServiceTests()
    {
        _repository.Write("src/A.sln", "x");
        var commit = _repository.Commit("src/A.sln");
        _config.RuntimeConfig.FilePaths.OutputDirPath = _output;
        _config.RuntimeConfig.FilePaths.TargetFilePath = Path.Combine(_output, "targets", "a.yaml");
        _project = new ProjectModel("https://github.com/Owner/Name", "Owner", "Name", directoryPath: _repository.Directory, config: _config)
        {
            OutputPath = _output
        };
        _service = new RepositoryImageService(new ProjectContext(_project), _docker);
        _request = new RepositoryImageRequest
        {
            DockerContext = "desktop-linux",
            Name = RepositoryImageName.Create("Owner", "Name", commit, "0123456789ab"),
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
    public async Task Prepare_WithTheSameTestsEachTime_KeepsTheImage()
    {
        // A failing test is no reason to drop an image.
        _docker.Runs = [["a", "b"], ["b", "a"], ["a", "b!"]];

        Assert.True((await _service.PrepareAsync(_request)).IsSaved);

        Assert.Equal(["sdk", "restored", "built", "ready"], _docker.Stages);
        Assert.Equal([_request.Name], _docker.Images.Keys);
        var report = Report();
        Assert.True(report.GetProperty("kept").GetBoolean());
        Assert.Equal("sha256:id1", report.GetProperty("imageId").GetString());
        Assert.Equal([2, 2, 2], report.GetProperty("runs").EnumerateArray().Select(x => x.GetProperty("tests").GetInt32()));
        // The results of each run stay, and the first run is the baseline.
        Assert.Equal(3, Directory.GetFiles(_output, "*.trx", SearchOption.AllDirectories).Length);
        Assert.True(File.Exists(Path.Combine(_repository.Directory, "coverage", "run1.trx")));
        Assert.False(File.Exists(Path.Combine(_repository.Directory, "coverage", "run2.trx")));
    }

    [Fact]
    [Trait("Category", "Unit")]
    public async Task Prepare_WhenARunNeedsASecondCollector_CountsEachTestOnce()
    {
        _docker.RunsTestsTwice = true;
        _docker.Runs = [["A(1)", "B"], ["A(2)", "B"], ["A(3)", "B!"]];

        await _service.PrepareAsync(_request);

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
        await _service.RunMutationAsync(_request, await _service.PrepareAsync(_request), 2);

        var runs = _docker.Commands.Where(x => x.StartsWith("run ", StringComparison.Ordinal)).ToList();
        Assert.Equal(4, runs.Count);
        Assert.All(runs, run => Assert.Contains(" --network none ", run));
        // An image that is gone must not be looked for on Docker Hub.
        Assert.All(runs, run => Assert.StartsWith("run -d --pull never ", run));
        Assert.Contains("--framework=net8.0 --configuration=Release --filter=Category!=Slow", runs[0]);
        // By the id. The name can go to another image while this runs.
        Assert.All(runs, run => Assert.Contains(" sha256:id1 python3 -m testmap_runner ", run));
        Assert.Contains(" dotnet-stryker ", runs[3]);
        Assert.EndsWith("--solutions A.sln --stryker-concurrency 2", runs[3]);
        Assert.Equal(4, _docker.Commands.Count(x => x.StartsWith("rm -f testmap4-name-baseline_1-", StringComparison.Ordinal)));
        Assert.All(_docker.Calls.SelectMany(x => x), argument => Assert.DoesNotMatch(
            @"^(?:-v|--volume.*|--mount.*|--build-arg.*|--secret.*|--env.*|-e|--privileged|push|--push)$", argument));
        Assert.All(_docker.Calls, x => Assert.Equal(["--context", "desktop-linux"], x.Take(2)));
    }

    [Fact]
    [Trait("Category", "Unit")]
    public async Task Prepare_WithOtherTestsInOneRun_KeepsNothingAndSaysWhy()
    {
        _docker.Runs = [["a", "b"], ["a", "b"], ["a"]];

        var error = await Assert.ThrowsAsync<RepositoryImageException>(() => _service.PrepareAsync(_request));

        Assert.Equal(ImagePhase.Check, error.Phase);
        Assert.StartsWith("Run 3 found other test methods than run 1: 1 missing", error.Message);
        Assert.Empty(_docker.Images);
        Assert.False(File.Exists(ListPath));
        Assert.False(Report().GetProperty("kept").GetBoolean());
        Assert.Equal("check", Report().GetProperty("phase").GetString());
        Assert.Equal(3, Report().GetProperty("runs").GetArrayLength());
    }

    [Fact]
    [Trait("Category", "Unit")]
    public async Task Prepare_WithRandomArguments_KeepsTheImageAndShowsTheCases()
    {
        _docker.Runs = [["A(1)", "A(2)", "A(3)", "B(7)", "C"], ["A(4)", "B(8)", "C"], ["A(1)", "A(2)", "A(3)", "B(9)", "C"]];
        var log = new List<LogEvent>();
        SetLogger(log);

        await _service.PrepareAsync(_request);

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
    public async Task Prepare_WithTheSameNames_WarnsOfNothing()
    {
        _docker.Runs = [["A(1)", "C"], ["A(1)", "C"], ["C", "A(1)"]];
        var log = new List<LogEvent>();
        SetLogger(log);

        await _service.PrepareAsync(_request);

        Assert.DoesNotContain(log, x => x.Level >= LogEventLevel.Warning);
        Assert.Equal("names", Report().GetProperty("comparedBy").GetString());
        Assert.Empty(Report().GetProperty("changedMethods").EnumerateArray());
    }

    [Fact]
    [Trait("Category", "Unit")]
    public async Task Prepare_RemovesOnlyContainersWithItsOwnLabels()
    {
        _docker.Leftovers = "abc\ndef\n";

        await _service.PrepareAsync(_request);

        Assert.Equal(
            ["ps --all --quiet --filter label=testmap.version=4", "rm -f abc", "rm -f def"], _docker.Commands.Take(3));
    }

    [Fact]
    [Trait("Category", "Unit")]
    public async Task Prepare_WithoutAnyResults_KeepsNothing()
    {
        _docker.Runs = [["a"], null, ["a"]];

        var error = await Assert.ThrowsAsync<RepositoryImageException>(() => _service.PrepareAsync(_request));

        Assert.Equal("Run 2 without a network found no tests.", error.Message);
        Assert.Contains("Could not find the file", File.ReadAllText(_request.LogPath));
    }

    [Theory]
    [Trait("Category", "Unit")]
    [InlineData("sdk", ImagePhase.Sdk, "The .NET versions for the repository couldn't be installed. error NU1: x")]
    [InlineData("restored", ImagePhase.Restore, "The packages of the repository couldn't be restored. error NU1: x")]
    [InlineData("built", ImagePhase.Build, "The repository doesn't build. error NU1: x")]
    [InlineData("ready", ImagePhase.Tools, "Stryker and the runner couldn't be added. error NU1: x")]
    public async Task Prepare_WhenAStageFails_NamesThePhaseAndRunsNothing(string stage, string phase, string message)
    {
        _docker.FailingStage = stage;

        var error = await Assert.ThrowsAsync<RepositoryImageException>(() => _service.PrepareAsync(_request));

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
    public async Task Prepare_WithoutTheSharedImage_BuildsNothing()
    {
        _docker.HasTools = false;

        var error = await Assert.ThrowsAsync<RepositoryImageException>(() => _service.PrepareAsync(_request));

        Assert.Equal(ImagePhase.Tools, error.Phase);
        Assert.Empty(_docker.Stages);
    }

    /// <summary>A problem with Docker isn't the repository's fault, and the report has to say so.</summary>
    [Fact]
    [Trait("Category", "Unit")]
    public async Task Prepare_WhenAContainerDoesNotStart_BlamesDocker()
    {
        _docker.StartsContainers = false;

        await Assert.ThrowsAsync<ProcessExecutionException>(() => _service.PrepareAsync(_request));

        Assert.StartsWith("TestMap or Docker failed", Report().GetProperty("reason").GetString());
        Assert.Empty(_docker.Images);
    }

    [Fact]
    [Trait("Category", "Unit")]
    public async Task Prepare_WithANewImage_WritesItIntoTheListBesideTheTargets()
    {
        _docker.Runs = [["A(1)", "A(2)", "B"], ["A(1)", "A(2)", "B"], ["A(1)", "A(2)", "B"]];

        await _service.PrepareAsync(_request);

        var saved = Assert.Single(SavedImageList.Read(File.ReadAllText(ListPath)));
        Assert.Equal(("owner/name", _request.Commit, _request.Name), (saved.Repository, saved.Commit, saved.Image));
        Assert.Equal(("sha256:id1", "sha256:tools", "stryker 1"), (saved.ImageId, saved.ToolsImageId, saved.Tools));
        // The layers of Microsoft's image don't count.
        Assert.Equal((25, 3, 2), (saved.SizeBytes, saved.Tests, saved.TestMethods));
        Assert.Equal(["8.0.428"], saved.Sdks);
        Assert.Equal(RuleVersions.All, saved.Rules);
        Assert.True(Report().GetProperty("saved").GetBoolean());
        Assert.False(Report().GetProperty("reused").GetBoolean());
    }

    [Fact]
    [Trait("Category", "Unit")]
    public async Task Prepare_WithAFlakyTest_KeepsTheImageAndListsTheTest()
    {
        _docker.Runs = [["A", "B", "C!"], ["A!", "B", "C!"], ["A", "B", "C!"]];
        var log = new List<LogEvent>();
        SetLogger(log);

        await _service.PrepareAsync(_request);

        var flaky = Assert.Single(Report().GetProperty("flakyTests").EnumerateArray());
        Assert.Equal("a.dll N.C A", flaky.GetProperty("test").GetString());
        Assert.Equal(["Passed", "Failed", "Passed"], flaky.GetProperty("outcomes").EnumerateArray().Select(x => x.GetString()));
        var saved = Assert.Single(SavedImageList.Read(File.ReadAllText(ListPath)));
        Assert.Equal((3, "a.dll N.C A"), (saved.CheckRuns, Assert.Single(saved.Flaky)));
        Assert.Contains("a.dll N.C A", Assert.Single(log, x => x.Level == LogEventLevel.Warning).RenderMessage());

        // The list stays as the three runs made it, also when the image is used again.
        _docker.Runs = [["A!", "B", "C!"], null, null];
        await _service.PrepareAsync(_request);
        Assert.False(Report().TryGetProperty("flakyTests", out _));
        Assert.Single(Assert.Single(SavedImageList.Read(File.ReadAllText(ListPath))).Flaky);
    }

    /// <summary>The point of it all: the second run builds nothing, and runs the tests once for its baseline.</summary>
    [Fact]
    [Trait("Category", "Unit")]
    public async Task Prepare_WithASavedImage_BuildsNothingAndRunsTheTestsOnce()
    {
        _docker.Runs = [["A(1)", "B"], ["A(2)", "B"], ["A(3)", "B"]];
        await _service.PrepareAsync(_request);
        ForgetWhatRan();
        // Another case, but the same methods.
        _docker.Runs = [["A(9)", "B!"], null, null];

        Assert.True((await _service.PrepareAsync(_request)).IsSaved);

        Assert.Empty(_docker.Stages);
        Assert.Contains(" sha256:id1 python3", Assert.Single(_docker.Commands, x => x.StartsWith("run ", StringComparison.Ordinal)));
        Assert.True(File.Exists(Path.Combine(_repository.Directory, "coverage", "run1.trx")));
        Assert.True(Report().GetProperty("reused").GetBoolean());
        Assert.StartsWith("The image was saved on 2", Report().GetProperty("reason").GetString());
        Assert.Equal([_request.Name], _docker.Images.Keys);
    }

    [Fact]
    [Trait("Category", "Unit")]
    public async Task Prepare_WithoutTheSharedImage_StillUsesASavedOne()
    {
        await _service.PrepareAsync(_request);
        _docker.HasTools = false;

        Assert.True((await _service.PrepareAsync(_request)).IsSaved);
    }

    [Fact]
    [Trait("Category", "Unit")]
    public async Task Prepare_WhenASavedImageGivesOtherTests_FailsTheRepository()
    {
        await _service.PrepareAsync(_request);
        _docker.Runs = [["a", "b"], null, null];

        var error = await Assert.ThrowsAsync<RepositoryImageException>(() => _service.PrepareAsync(_request));

        Assert.Equal(ImagePhase.Check, error.Phase);
        Assert.EndsWith("2 test methods, and 1 then.", error.Message);
    }

    [Theory]
    [Trait("Category", "Unit")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Prepare_WithAnImageThatTheListDoesNotDescribe_ChecksItAgainWithoutBuilding(bool isListed)
    {
        await _service.PrepareAsync(_request);
        ForgetWhatRan();
        // The list is gone, or the image under the name is another one.
        _docker.ToolsOf["sha256:other"] = "stryker 1";
        if (isListed) _docker.Images[_request.Name] = "sha256:other";
        else File.Delete(ListPath);

        Assert.True((await _service.PrepareAsync(_request)).IsSaved);

        Assert.Empty(_docker.Stages);
        Assert.Equal(3, _docker.Commands.Count(x => x.StartsWith("run ", StringComparison.Ordinal)));
        var saved = Assert.Single(SavedImageList.Read(File.ReadAllText(ListPath)));
        Assert.Equal(_docker.Images[_request.Name], saved.ImageId);
        // From the label of the image itself, since the list doesn't know.
        Assert.Equal("stryker 1", saved.Tools);
    }

    /// <summary>Without the label nobody knows which Stryker an image has, and unknown isn't the same as equal.</summary>
    [Fact]
    [Trait("Category", "Unit")]
    public async Task Prepare_WhenTheSharedImageDoesNotSayItsTools_StopsBeforeAnythingIsBuiltOrUsed()
    {
        _docker.Tools = string.Empty;
        var first = await Assert.ThrowsAsync<RepositoryImageException>(() => _service.PrepareAsync(_request));
        Assert.Empty(_docker.Stages);

        _docker.Tools = "stryker 1";
        await _service.PrepareAsync(_request);
        ForgetWhatRan();
        _docker.Tools = string.Empty;
        var second = await Assert.ThrowsAsync<RepositoryImageException>(() => _service.PrepareAsync(_request));

        Assert.All([first, second], x => Assert.Equal(ImagePhase.Tools, x.Phase));
        Assert.All([first, second], x => Assert.Contains("Run setup", x.Message));
        Assert.DoesNotContain(_docker.Commands, x => x.StartsWith("run ", StringComparison.Ordinal));
    }

    /// <summary>Such entries exist: they were written while the shared image had no label.</summary>
    [Theory]
    [Trait("Category", "Unit")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Prepare_WhenNothingSaysTheToolsOfTheSavedImage_StopsUnlessARebuildIsAllowed(bool hasTools)
    {
        await _service.PrepareAsync(_request);
        ForgetWhatRan();
        _docker.ToolsOf.Clear();
        File.WriteAllText(ListPath, File.ReadAllText(ListPath).Replace("tools: stryker 1", "tools: ''"));
        _docker.HasTools = hasTools;

        var error = await Assert.ThrowsAsync<RepositoryImageException>(() => _service.PrepareAsync(_request));

        Assert.Equal(ImagePhase.Changed, error.Phase);
        Assert.StartsWith("Nothing says which tools the saved image has", error.Message);
        Assert.DoesNotContain(_docker.Commands, x => x.StartsWith("run ", StringComparison.Ordinal));
        if (!hasTools) return;

        _config.RuntimeConfig.Docker.RepositoryImages.RebuildChanged = true;
        Assert.True((await _service.PrepareAsync(_request)).IsSaved);
        Assert.Equal("stryker 1", Assert.Single(SavedImageList.Read(File.ReadAllText(ListPath))).Tools);
    }

    [Fact]
    [Trait("Category", "Unit")]
    public async Task Prepare_WithABrokenList_BuildsNothing()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(ListPath)!);
        File.WriteAllText(ListPath, "schema_version: 1\nimages:\n-\n");

        await Assert.ThrowsAsync<InvalidDataException>(() => _service.PrepareAsync(_request));

        Assert.Empty(_docker.Stages);
    }

    [Theory]
    [Trait("Category", "Unit")]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Prepare_WhenTheRecipeOrTheToolsChanged_StopsUnlessARebuildIsAllowed(bool newTools)
    {
        await _service.PrepareAsync(_request);
        ForgetWhatRan();
        var request = newTools ? _request : WithName(_request.Name[..^12] + "ffffffffffff");
        if (newTools) _docker.Tools = "stryker 2";

        var error = await Assert.ThrowsAsync<RepositoryImageException>(() => _service.PrepareAsync(request));

        Assert.Equal(ImagePhase.Changed, error.Phase);
        Assert.Contains(newTools ? "(stryker 1) than the shared image has now (stryker 2)" : _request.Name, error.Message);
        Assert.Contains("RebuildChanged", error.Message);
        // Without a choice, prune keeps the only image of a commit.
        Assert.Contains("`images prune --repository Owner/Name`", error.Message);
        Assert.Empty(_docker.Stages);

        _config.RuntimeConfig.Docker.RepositoryImages.RebuildChanged = true;
        Assert.True((await _service.PrepareAsync(request)).IsSaved);
        Assert.Equal(4, _docker.Stages.Count);
        Assert.Equal(newTools ? 1 : 2, SavedImageList.Read(File.ReadAllText(ListPath)).Count);
        Assert.Contains(_request.Name, _docker.Images.Keys);
    }

    [Fact]
    [Trait("Category", "Unit")]
    public async Task Prepare_AtTheLimit_UsesTheImageAndDoesNotSaveIt()
    {
        _config.RuntimeConfig.Docker.RepositoryImages.SizeLimitGb = 1;
        await _service.PrepareAsync(_request);
        var second = WithName(_request.Name.Replace("owner/name", "owner/second"));
        _docker.History = "999999980\tRUN build\n0\tENV DOTNET_ROOT=/usr/share/dotnet\n";
        var log = new List<LogEvent>();
        SetLogger(log);

        var prepared = await _service.PrepareAsync(second);
        Assert.False(prepared.IsSaved);

        // It never gets the name of a saved image, and Stryker finds it all the same.
        Assert.Equal([_request.Name, second.Name + "-unchecked"], _docker.Images.Keys.Order(StringComparer.Ordinal));
        await _service.RunMutationAsync(second, prepared, 0);
        Assert.Contains(" sha256:id2 python3 ", _docker.Commands.Last(x => x.StartsWith("run ", StringComparison.Ordinal)));
        Assert.Equal((true, false), (Report().GetProperty("kept").GetBoolean(), Report().GetProperty("saved").GetBoolean()));
        Assert.Single(SavedImageList.Read(File.ReadAllText(ListPath)));
        Assert.Single(log, x => x.Level == LogEventLevel.Warning);
        await _service.RemoveAsync(second);
        Assert.Equal([_request.Name], _docker.Images.Keys);
    }

    /// <summary>The list belongs to one folder of targets, and Docker to all of them.</summary>
    [Fact]
    [Trait("Category", "Unit")]
    public async Task Prepare_AtTheLimit_KeepsAnImageThatWasThereBefore()
    {
        await _service.PrepareAsync(_request);
        _config.RuntimeConfig.Docker.RepositoryImages.SizeLimitGb = 1;
        _config.RuntimeConfig.FilePaths.TargetFilePath = Path.Combine(_output, "others", "b.yaml");
        _docker.History = "2000000000\tRUN build\n0\tENV DOTNET_ROOT=/usr/share/dotnet\n";

        Assert.True((await _service.PrepareAsync(_request)).IsSaved);
        await _service.RemoveAsync(_request);

        Assert.Equal([_request.Name], _docker.Images.Keys);
        Assert.Single(SavedImageList.Read(File.ReadAllText(Path.Combine(_output, "others", SavedImageList.FileName))));
    }

    [Fact]
    [Trait("Category", "Unit")]
    public async Task Prepare_AtTheLimit_LeavesTheNameToTheImageThatItWouldHaveReplaced()
    {
        await _service.PrepareAsync(_request);
        var before = _docker.Images[_request.Name];
        _docker.Tools = "stryker 2";
        _docker.History = "2000000000\tRUN build\n0\tENV DOTNET_ROOT=/usr/share/dotnet\n";
        _config.RuntimeConfig.Docker.RepositoryImages.RebuildChanged = true;
        _config.RuntimeConfig.Docker.RepositoryImages.SizeLimitGb = 1;

        Assert.False((await _service.PrepareAsync(_request)).IsSaved);
        await _service.RemoveAsync(_request);

        Assert.Equal(before, Assert.Single(_docker.Images).Value);
    }

    [Fact]
    [Trait("Category", "Unit")]
    public async Task TheLimit_CountsTheImagesOfEveryListButNothingElse()
    {
        _config.RuntimeConfig.Docker.RepositoryImages.SizeLimitGb = 1;
        _docker.History = "400000000\tRUN build\n0\tENV DOTNET_ROOT=/usr/share/dotnet\n";
        _docker.Images["someone/elses:1"] = "sha256:x";
        _docker.Images["<none>:<none>"] = "sha256:y";
        _docker.Images[_request.Name.Replace("owner/name", "owner/a")] = "sha256:a";
        Assert.True((await _service.PrepareAsync(_request)).IsSaved);

        _docker.Images[_request.Name.Replace("owner/name", "owner/b")] = "sha256:b";

        Assert.False((await _service.PrepareAsync(WithName(_request.Name.Replace("owner/name", "owner/c")))).IsSaved);
    }

    [Fact]
    [Trait("Category", "Unit")]
    public async Task CollectTestsAndExperiments_AskForTheRepositorysImage()
    {
        var service = new RecordingBuildTestService();

        await new BuildTestInOwnImageStep(service).ExecuteAsync();
        await new BuildTestForExperimentStep(service).ExecuteAsync();
        await new BuildTestStep(service).ExecuteAsync();

        Assert.Equal([true, true, false], service.Requests.Select(x => x.UseRepositoryImage));
        // collect-tests always measures again.
        Assert.Equal([false, true, false], service.Requests.Select(x => x.IsForExperiment));
        Assert.All(service.Requests, x => Assert.True(x.IsBaseline));
        Assert.Contains(typeof(BuildTestInOwnImageStep), StepsOf(typeof(CollectTestsRun)));
        Assert.Contains(typeof(BuildTestForExperimentStep), StepsOf(typeof(ExperimentRun)));
        Assert.Contains(typeof(BuildTestStep), StepsOf(typeof(GenerateTestsRun)));
    }

    private string ListPath => Path.Combine(_output, "targets", SavedImageList.FileName);

    private void ForgetWhatRan()
    {
        _docker.Calls.Clear();
        _docker.Stages.Clear();
    }

    private RepositoryImageRequest WithName(string name)
    {
        return new RepositoryImageRequest
        {
            DockerContext = _request.DockerContext, Name = name, Commit = _request.Commit, ToolsImage = _request.ToolsImage,
            Solutions = _request.Solutions, Environment = _request.Environment, RunId = _request.RunId,
            Container = _request.Container, LogPath = _request.LogPath
        };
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
