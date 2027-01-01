using System.Text.Json;
using Serilog;
using Serilog.Core;
using Serilog.Events;
using TestMap.App;
using TestMap.Execution.Steps;
using TestMap.Models;
using TestMap.Models.Code;
using TestMap.Models.Configuration;
using TestMap.Models.Configuration.Runtime;
using TestMap.Models.Testing;
using TestMap.Rules;
using TestMap.Runs;
using TestMap.Services.TestExecution;
using TestMap.Services.TestExecution.Images;
using TestMap.Services.TestExecution.Machine;
using TestMap.Services.TestExecution.Plan;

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
        var context = new ProjectContext(_project);
        _service = new RepositoryImageService(context, _docker, new MachineService(context, _docker, new MachineGate()));
        var environment = new RepositoryEnvironment
        {
            Answers = [new EnvironmentAnswer(EnvironmentRules.TargetFrameworkId, "net8.0", "", "", null, "")],
            Configuration = "Release",
            Filter = "Category!=Slow",
            ImageDotNet = new ImageDotNet(["8.0.428"], [], ""),
            Choices = new PlanChoices(
                [new TestTarget("src/A.sln", ["src/A.Tests/A.Tests.csproj"])],
                new Dictionary<string, CoverageCollectorType>
                {
                    ["src/A.Tests/A.Tests.csproj"] = CoverageCollectorType.Coverlet
                },
                [new MutationTarget("src/A.sln", string.Empty, [])], [])
        };
        _request = new RepositoryImageRequest
        {
            DockerContext = "desktop-linux",
            Name = RepositoryImageName.Create("Owner", "Name", commit, "0123456789ab"),
            Commit = commit,
            ToolsImage = Tools,
            Environment = environment,
            Prepared = PlanWriter.ForRepository("baseline_1", "/app/project", environment, new StepLimitConfig(), 2),
            StepsDirectory = Path.Combine(_output, "steps"),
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

        Assert.True((await _service.PrepareAsync(_request)).Image.IsSaved);

        Assert.Equal(["sdk", "restored", "built"], _docker.Stages);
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
        var (image, tests) = await _service.PrepareAsync(_request);
        await _service.MergeCoverageAsync(_request, image, tests, null);
        await _service.RunMutationAsync(_request, image);

        var made = _docker.Commands.Where(x => x.StartsWith("create ", StringComparison.Ordinal)).ToList();
        Assert.Equal(5, made.Count);
        // An image that is gone must not be looked for on Docker Hub. And by the id: the name can go to another image
        // while this runs.
        Assert.All(made, x => Assert.Matches(
            @"\Acreate --pull never --init --name testmap4-name-baseline_1-\S+ --cpuset-cpus 2-8 --cpus \d --memory 19600m --label testmap\.version=4 --network none " +
            @"sha256:\S+ sleep infinity\z", x));
        Assert.Equal(
            ["sha256:id1", "sha256:id1", "sha256:id1", "sha256:layer1", "sha256:layer2"], made.Select(x => x.Split(' ')[^3]));
        Assert.Equal(
            ["tests", "tests", "tests", "merge", "mutation"],
            _docker.Commands.Where(x => x.Contains(" python3 /app/testmap/run.py ")).Select(x => x.Split(' ')[^1]));
        Assert.Equal(5, _docker.Commands.Count(x => x.StartsWith("rm -f testmap4-name-baseline_1-", StringComparison.Ordinal)));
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

    /// <summary>What the point of the layers is: the image stays the same, and only its own tool counts for each.</summary>
    [Fact]
    [Trait("Category", "Unit")]
    public async Task ALayer_IsBuiltAgainOnlyForItsOwnToolsOrAnotherImage()
    {
        var (image, tests) = await _service.PrepareAsync(_request);
        await MeasureAsync(_request, image);
        Assert.Equal(2, _docker.Layers.Count);
        Assert.All(_docker.Layers, x => Assert.StartsWith($"# Written by TestMap.\nFROM {_request.Name}\n", x));
        Assert.Equal(
            [_request.Name, _request.Name + "-coverage", _request.Name + "-mutation"],
            _docker.Images.Keys.Order(StringComparer.Ordinal));
        await MeasureAsync(_request, image);
        Assert.Equal(2, _docker.Layers.Count);
        ForgetWhatRan();

        // A new Stryker.
        _docker.Tools = FakeDocker.ToolsWith(2, 1);
        var (second, _) = await _service.PrepareAsync(_request);
        await MeasureAsync(_request, second);
        Assert.Empty(_docker.Stages);
        Assert.Contains("dotnet-stryker", Assert.Single(_docker.Layers));
        Assert.Equal(image.Id, second.Id);
        Assert.NotEqual(image.Tools, second.Tools);

        // The same name, and another image under it.
        ForgetWhatRan();
        _docker.Images[_request.Name] = "sha256:other";
        var (third, _) = await _service.PrepareAsync(_request);
        await MeasureAsync(_request, third);
        Assert.Equal(2, _docker.Layers.Count);

        async Task MeasureAsync(RepositoryImageRequest request, PreparedImage on)
        {
            await _service.MergeCoverageAsync(request, on, tests, null);
            await _service.RunMutationAsync(request, on);
        }
    }

    [Fact]
    [Trait("Category", "Unit")]
    public async Task ALayer_ThatCannotBeBuilt_NamesThePhase()
    {
        var (image, _) = await _service.PrepareAsync(_request);
        _docker.FailingStage = "mutation";

        var error = await Assert.ThrowsAsync<RepositoryImageException>(() => _service.RunMutationAsync(_request, image));

        Assert.Equal((ImagePhase.Tools, "The tools for the mutation layer couldn't be added. error NU1: x"), (error.Phase, error.Message));
        Assert.Contains("| `image_tools` |", File.ReadAllText(Path.Combine(RepositoryRoot.Path, "Docs", "SETUP.md")));
    }

    /// <summary>Its report can be read afterwards: the plan, and one record for every time that a step ran.</summary>
    [Fact]
    [Trait("Category", "Unit")]
    public async Task EveryStep_LeavesItsRecordBesideThePlan()
    {
        var (image, tests) = await _service.PrepareAsync(_request);
        await _service.MergeCoverageAsync(_request, image, tests, null);

        Assert.Equal(
            ["merge.json", "tests-run2.json", "tests-run3.json", "tests.json"],
            Directory.GetFiles(_request.StepsDirectory).Select(Path.GetFileName).Order(StringComparer.Ordinal));
    }

    [Theory]
    [Trait("Category", "Unit")]
    [InlineData("sdk", ImagePhase.Sdk, "The .NET versions for the repository couldn't be installed. error NU1: x")]
    [InlineData("restored", ImagePhase.Restore, "The packages of the repository couldn't be restored. error NU1: x")]
    [InlineData("built", ImagePhase.Build, "The repository doesn't build. error NU1: x")]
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
        Assert.DoesNotContain(_docker.Commands, x => x.StartsWith("create ", StringComparison.Ordinal));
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
        Assert.Equal("sha256:id1", saved.ImageId);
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

        Assert.True((await _service.PrepareAsync(_request)).Image.IsSaved);

        Assert.Empty(_docker.Stages);
        Assert.Contains(" sha256:id1 sleep ", Assert.Single(_docker.Commands, x => x.StartsWith("create ", StringComparison.Ordinal)));
        Assert.True(File.Exists(Path.Combine(_repository.Directory, "coverage", "run1.trx")));
        Assert.True(Report().GetProperty("reused").GetBoolean());
        Assert.StartsWith("The image was saved on 2", Report().GetProperty("reason").GetString());
        Assert.Equal([_request.Name], _docker.Images.Keys);
    }

    /// <summary>With its layers, it has everything. Without them, something has to say which tools go on top of it.</summary>
    [Theory]
    [Trait("Category", "Unit")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Prepare_WithoutTheSharedImage_UsesASavedOneThatHasItsLayers(bool hasLayers)
    {
        var (image, tests) = await _service.PrepareAsync(_request);
        if (hasLayers)
        {
            await _service.MergeCoverageAsync(_request, image, tests, null);
            await _service.RunMutationAsync(_request, image);
        }

        _docker.HasTools = false;
        if (!hasLayers)
        {
            await Assert.ThrowsAsync<RepositoryImageException>(() => _service.PrepareAsync(_request));
            return;
        }

        var (again, _) = await _service.PrepareAsync(_request);
        Assert.Equal(image, again);
        await _service.RunMutationAsync(_request, again);
        Assert.Equal(2, _docker.Layers.Count);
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
        if (isListed) _docker.Images[_request.Name] = "sha256:other";
        else File.Delete(ListPath);

        Assert.True((await _service.PrepareAsync(_request)).Image.IsSaved);

        Assert.Empty(_docker.Stages);
        Assert.Equal(3, _docker.Commands.Count(x => x.StartsWith("create ", StringComparison.Ordinal)));
        var saved = Assert.Single(SavedImageList.Read(File.ReadAllText(ListPath)));
        Assert.Equal(_docker.Images[_request.Name], saved.ImageId);
    }

    /// <summary>Without the label nobody knows which Stryker measured, and unknown isn't the same as equal.</summary>
    [Fact]
    [Trait("Category", "Unit")]
    public async Task Prepare_WhenTheSharedImageDoesNotSayItsTools_StopsBeforeAnythingIsBuiltOrUsed()
    {
        // An older one names only some of them.
        _docker.Tools = "dotnet-stryker 1";
        var first = await Assert.ThrowsAsync<RepositoryImageException>(() => _service.PrepareAsync(_request));
        Assert.Empty(_docker.Stages);

        _docker.Tools = FakeDocker.ToolsWith(1, 1);
        await _service.PrepareAsync(_request);
        ForgetWhatRan();
        _docker.Tools = string.Empty;
        var second = await Assert.ThrowsAsync<RepositoryImageException>(() => _service.PrepareAsync(_request));

        Assert.All([first, second], x => Assert.Equal(ImagePhase.Tools, x.Phase));
        Assert.All([first, second], x => Assert.Contains("Run setup", x.Message));
        Assert.DoesNotContain(_docker.Commands, x => x.StartsWith("create ", StringComparison.Ordinal));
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

    [Fact]
    [Trait("Category", "Unit")]
    public async Task Prepare_WhenTheRecipeChanged_StopsUnlessARebuildIsAllowed()
    {
        await _service.PrepareAsync(_request);
        ForgetWhatRan();
        var request = WithName(_request.Name[..^12] + "ffffffffffff");

        var error = await Assert.ThrowsAsync<RepositoryImageException>(() => _service.PrepareAsync(request));

        Assert.Equal(ImagePhase.Changed, error.Phase);
        Assert.Contains(_request.Name, error.Message);
        Assert.Contains("RebuildChanged", error.Message);
        // Without a choice, prune keeps the only image of a commit.
        Assert.Contains("`images prune --repository Owner/Name`", error.Message);
        Assert.Empty(_docker.Stages);

        _config.RuntimeConfig.Docker.RepositoryImages.RebuildChanged = true;
        Assert.True((await _service.PrepareAsync(request)).Image.IsSaved);
        Assert.Equal(3, _docker.Stages.Count);
        Assert.Equal(2, SavedImageList.Read(File.ReadAllText(ListPath)).Count);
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

        var (prepared, _) = await _service.PrepareAsync(second);
        Assert.False(prepared.IsSaved);

        // It never gets the name of a saved image, and Stryker finds it all the same.
        Assert.Equal([_request.Name, second.Name + "-unchecked"], _docker.Images.Keys.Order(StringComparer.Ordinal));
        await _service.RunMutationAsync(second, prepared);
        Assert.Contains($"FROM {second.Name}-unchecked\n", _docker.Layers[^1]);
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

        Assert.True((await _service.PrepareAsync(_request)).Image.IsSaved);
        await _service.RemoveAsync(_request);

        Assert.Equal([_request.Name], _docker.Images.Keys);
        Assert.Single(SavedImageList.Read(File.ReadAllText(Path.Combine(_output, "others", SavedImageList.FileName))));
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
        Assert.True((await _service.PrepareAsync(_request)).Image.IsSaved);

        _docker.Images[_request.Name.Replace("owner/name", "owner/b")] = "sha256:b";

        Assert.False((await _service.PrepareAsync(WithName(_request.Name.Replace("owner/name", "owner/c")))).Image.IsSaved);
    }

    [Fact]
    [Trait("Category", "Unit")]
    public async Task EveryCommand_AsksForTheRepositorysImage()
    {
        var service = new RecordingBuildTestService();

        await new BuildTestInOwnImageStep(service).ExecuteAsync();
        await new BuildTestForExperimentStep(service).ExecuteAsync();
        var project = new ProjectModel(directoryPath: "/src");
        var generation = new BuildTestForGenerationStep(service);
        await generation.ExecuteAsync(new ProjectContext(project));
        project.Projects.Add(new CSharpProjectModel(
            [], [], [], new ProjectBuildMetadataModel { IsTestProject = true }, filePath: "/src/a.Tests/a.Tests.csproj"));
        await generation.ExecuteAsync(new ProjectContext(project));

        // Without a test project there is no image. generate-tests can add one.
        Assert.Equal([true, true, false, true], service.Requests.Select(x => x.UseRepositoryImage));
        // collect-tests always measures again, and no attempt follows.
        Assert.Equal([false, true, false, true], service.Requests.Select(x => x.IsForExperiment));
        Assert.All(service.Requests, x => Assert.True(x.IsBaseline));
        Assert.Contains(typeof(BuildTestInOwnImageStep), StepsOf(typeof(CollectTestsRun)));
        Assert.Contains(typeof(BuildTestForExperimentStep), StepsOf(typeof(ExperimentRun)));
        Assert.Contains(typeof(BuildTestForGenerationStep), StepsOf(typeof(GenerateTestsRun)));
    }

    private string ListPath => Path.Combine(_output, "targets", SavedImageList.FileName);

    private void ForgetWhatRan()
    {
        _docker.Calls.Clear();
        _docker.Stages.Clear();
        _docker.Layers.Clear();
    }

    private RepositoryImageRequest WithName(string name)
    {
        return new RepositoryImageRequest
        {
            DockerContext = _request.DockerContext, Name = name, Commit = _request.Commit, ToolsImage = _request.ToolsImage,
            Environment = _request.Environment, Prepared = _request.Prepared, StepsDirectory = _request.StepsDirectory,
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
        public Task<DockerCompilationValidationResult> ValidateBuildAsync(
            string projectPath, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public List<BuildTestRunRequest> Requests { get; } = [];

        public Task<TestRunModel> BuildTestAsync(BuildTestRunRequest request)
        {
            Requests.Add(request);
            return Task.FromResult(new TestRunModel());
        }
    }
}
