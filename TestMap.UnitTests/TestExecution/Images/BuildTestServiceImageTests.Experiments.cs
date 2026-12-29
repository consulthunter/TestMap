using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using TestMap.Models.Code;
using TestMap.Models.Testing;
using TestMap.Persistence.Ef.Entities.Code;
using TestMap.Rules;
using TestMap.Services.TestExecution;
using TestMap.Services.TestExecution.Images;

namespace TestMap.UnitTests.TestExecution.Images;

/// <summary>What <c>experiment</c> does with the image, and when it uses the results that are there.</summary>
public sealed partial class BuildTestServiceImageTests
{
    private static readonly string[] Reading = ["image", "ps"];

    /// <summary>The point of it all: a second start builds nothing and runs nothing.</summary>
    [Theory]
    [Trait("Category", "Unit")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ExperimentStartedAgain_RunsNothing(bool collectedByCollectTests)
    {
        await SeedWidgetAsync();
        var first = collectedByCollectTests ? await BuildAsync() : await StartExperimentAsync();
        var measuredWith = collectedByCollectTests ? null : await Service.DescribeMeasurementAsync();
        var records = await RecordsAsync();
        await RestartAsync();

        var second = await StartExperimentAsync();

        Assert.Equal(first.RunId, second.RunId);
        Assert.All(_docker.Calls, x => Assert.Contains(x[2], Reading));
        Assert.Single(await _db.TestRuns.AsNoTracking().ToListAsync());
        Assert.Equal(records, await RecordsAsync());
        Assert.True(Service.LatestRestoreSucceeded && Service.LatestBuildSucceeded && Service.LatestTestsExecuted);
        Assert.Equal((first.Success, first.Coverage, first.MutationScore),
            (Service.LatestSuccess, Service.LatestCoverage, Service.LatestMutationScore));
        if (measuredWith != null) Assert.Equal(measuredWith, await Service.DescribeMeasurementAsync());

        // The attempts run in the image that the results come from.
        await RunMethodAsync();
        Assert.Contains(_docker.Commands, x => x.StartsWith("run -d ", StringComparison.Ordinal) && x.Contains(" sha256:id1 "));
    }

    /// <summary>Whatever isn't the same is measured again, and a changed image never without being asked for.</summary>
    [Theory]
    [Trait("Category", "Unit")]
    [InlineData("concurrency")]
    [InlineData("answer")]
    [InlineData("image")]
    [InlineData("list")]
    [InlineData("later baseline")]
    [InlineData("interrupted baseline")]
    [InlineData("test results")]
    [InlineData("coverage")]
    [InlineData("mutation")]
    [InlineData("build")]
    public async Task ExperimentStartedAgain_AfterAChange_MeasuresAgain(string change)
    {
        await SeedWidgetAsync();
        var first = await StartExperimentAsync();
        Assert.Contains((await RecordsAsync()).Keys, x => x == CollectionRules.KeyId);
        switch (change)
        {
            case "concurrency":
                _config.RuntimeConfig.Docker.StrykerConcurrency = 7;
                break;
            case "answer":
                await ChangeRecordAsync(EnvironmentRules.TestCommandId, x => x + "x");
                break;
            case "image":
                var name = Assert.Single(_docker.Images.Keys);
                _docker.Images[name] = "sha256:other";
                _docker.ToolsOf["sha256:other"] = _docker.Tools;
                break;
            case "list":
                File.Delete(SavedImageList.For(_config.RuntimeConfig.FilePaths).Path);
                break;
            case "later baseline":
                _docker.HasMutationReport = false;
                await BuildAsync();
                _docker.HasMutationReport = true;
                break;
            case "interrupted baseline":
                await _db.EnvironmentRecords.Where(x => x.Question == CollectionRules.KeyId).ExecuteDeleteAsync();
                break;
            case "test results":
                await _db.TestResults.ExecuteDeleteAsync();
                break;
            case "coverage":
                await _db.CoverageReports.ExecuteUpdateAsync(x => x.SetProperty(y => y.HasUsableCoverage, false));
                break;
            case "mutation":
                await _db.MutationTestingReports.ExecuteDeleteAsync();
                break;
            case "build":
                await ChangeRecordAsync(CollectionRules.KeyId, x => x.Replace("; testmap=", "; testmap=0"));
                break;
        }

        await RestartAsync();
        var second = await StartExperimentAsync();

        Assert.Null(second.FailureAnalysis);
        Assert.NotEqual(first.RunId, second.RunId);
        Assert.Contains(_docker.Commands, x => x.Contains(" dotnet-stryker ", StringComparison.Ordinal));
        Assert.Empty(_docker.Stages);

        // And from then on, that one is used.
        await RestartAsync();
        Assert.Equal(second.RunId, (await StartExperimentAsync()).RunId);
    }

    [Theory]
    [Trait("Category", "Unit")]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ExperimentStartedAgain_WithOtherTools_StopsUnlessARebuildIsAllowed(bool mayRebuild)
    {
        await SeedWidgetAsync();
        var first = await StartExperimentAsync();
        _docker.Tools = "stryker 2";
        _config.RuntimeConfig.Docker.RepositoryImages.RebuildChanged = mayRebuild;
        await RestartAsync();

        var second = await StartExperimentAsync();

        Assert.NotEqual(first.RunId, second.RunId);
        Assert.Equal(mayRebuild ? null : "image_changed", second.FailureAnalysis?.Category);
        if (mayRebuild) Assert.Contains("image=sha256:id2;", await Service.DescribeMeasurementAsync());
        else Assert.Throws<InvalidOperationException>(Service.RequireImage);
    }

    [Fact]
    [Trait("Category", "Unit")]
    public async Task CollectTests_NeverUsesEarlierResults()
    {
        await SeedWidgetAsync();
        var first = await BuildAsync();
        await RestartAsync();

        Assert.NotEqual(first.RunId, (await BuildAsync()).RunId);
    }

    [Theory]
    [Trait("Category", "Unit")]
    [InlineData(false, true)]
    [InlineData(true, false)]
    public async Task Baseline_WithoutEveryResult_IsNotUsedAgain(bool hasCoverage, bool hasMutationReport)
    {
        await SeedWidgetAsync();
        (_docker.HasCoverage, _docker.HasMutationReport) = (hasCoverage, hasMutationReport);

        await StartExperimentAsync();

        Assert.DoesNotContain(CollectionRules.CollectionId, (await RecordsAsync()).Keys);
    }

    /// <summary>
    /// Docker's answer to a first question must not take the place of results that are there: a failed run would be the
    /// latest baseline from then on.
    /// </summary>
    [Fact]
    [Trait("Category", "Unit")]
    public async Task ExperimentStartedAgain_WithABrokenListOfImages_StoresNoFailure()
    {
        await SeedWidgetAsync();
        await StartExperimentAsync();
        var list = SavedImageList.For(_config.RuntimeConfig.FilePaths).Path;
        var content = await File.ReadAllTextAsync(list);
        await File.WriteAllTextAsync(list, "schema_version: 1\nimages:\n-\n");
        await RestartAsync();

        await Assert.ThrowsAsync<InvalidDataException>(StartExperimentAsync);

        await File.WriteAllTextAsync(list, content);
        await RestartAsync();
        await StartExperimentAsync();
        Assert.Single(await _db.TestRuns.AsNoTracking().ToListAsync());
    }

    [Fact]
    [Trait("Category", "Unit")]
    public async Task Attempt_RunsInANewContainerOfTheImageWithOnlyItsChanges()
    {
        await StartExperimentAsync();
        _docker.Calls.Clear();
        _repository.Write("src/A.Tests/NewTests.cs", "new");
        _repository.Write("src/A.Tests/bin/old.dll", "x");
        _docker.Runs = [["New"], null, null];

        var run = await RunMethodAsync();

        Assert.Equal(["New"], (await _db.TestResults.AsNoTracking().Where(x => x.TestRunId == run.DbId).ToListAsync())
            .Select(x => x.TestName));
        var commands = _docker.Commands.Where(x => !x.StartsWith("ps ", StringComparison.Ordinal)).ToList();
        Assert.Collection(
            commands,
            x => Assert.Matches(@"\Acreate --pull never --name \S+-tests (?:--label \S+ )+--network none sha256:id1 sleep infinity\z", x),
            x => Assert.StartsWith("inspect --format {{.Created}} ", x),
            x => Assert.Matches(@"\Acp - \S+-tests:/app/project\z", x),
            x => Assert.Matches(@"\Astart \S+-tests\z", x),
            x => Assert.Matches(
                @"\Aexec \S+-tests python3 -m testmap_runner dotnet-test-project --run-id attempt_\S+ --project /app/project/src/A\.Tests/A\.Tests\.csproj --framework=net8\.0 ", x),
            x => Assert.Matches(@"\Acp \S+-tests:/app/project/coverage -\z", x),
            x => Assert.Matches(@"\Arm -f \S+-tests\z", x));
        var copied = Assert.Single(_docker.CopiedIn);
        Assert.Equal(("src/A.Tests/NewTests.cs", "new"), (copied.Path, copied.Content));
        // Later than everything in the image, or the compiler would leave the file out.
        Assert.InRange(copied.Time, FakeDocker.Created, FakeDocker.Created.AddSeconds(1));
        Assert.All(_docker.Calls.SelectMany(x => x), x => Assert.DoesNotContain(_repository.Directory, x));
    }

    [Fact]
    [Trait("Category", "Unit")]
    public async Task Attempt_WithADeletedFileAndANewPackage_HasANetworkOnlyForTheRestore()
    {
        await StartExperimentAsync();
        _docker.Calls.Clear();
        _repository.Write("src/A.Tests/A.Tests.csproj", "<Project>changed</Project>");
        File.Delete(Path.Combine(_repository.Directory, "src", "A.sln"));

        await RunMethodAsync(mutation: true);

        var commands = _docker.Commands.Select(x => x.Split(' ')[0] switch
        {
            "exec" => "exec " + x.Split(' ')[2] + " " + x.Split(' ')[3],
            "create" => x.Contains("--network bridge ") ? "create with network" : "create",
            var command => command
        }).Where(x => x is not ("ps" or "inspect" or "cp" or "rm")).ToList();
        string[] part =
            ["create with network", "start", "exec rm -f", "exec dotnet restore", "network", "exec python3 -m"];
        Assert.Equal([.. part, .. part], commands);
        Assert.Contains(_docker.Commands, x => x.EndsWith(" rm -f -- src/A.sln", StringComparison.Ordinal));
        Assert.Contains(_docker.Commands, x => x.StartsWith("network disconnect bridge ", StringComparison.Ordinal));
    }

    /// <summary>Its command didn't come to an end, so what it left says nothing about the attempt.</summary>
    [Fact]
    [Trait("Category", "Unit")]
    public async Task Attempt_WhoseContainerIsGone_IsNoResult()
    {
        await StartExperimentAsync();
        _repository.Write("src/A.Tests/NewTests.cs", "new");
        (_docker.Exec, _docker.IsRunning) = (new ProcessExecutionResult(137, "", ""), false);

        var run = await RunMethodAsync();

        Assert.False(run.Success);
        Assert.Empty(await _db.TestResults.AsNoTracking().Where(x => x.TestRunId == run.DbId).ToListAsync());
        Assert.StartsWith("rm -f ", _docker.Commands[^1]);
    }

    [Fact]
    [Trait("Category", "Unit")]
    public async Task BuildCheckOfAnAttempt_ReturnsTheErrorsOfTheCompiler()
    {
        await StartExperimentAsync();
        _docker.Calls.Clear();
        _repository.Write("src/A.Tests/NewTests.cs", "new");
        _docker.Exec = new ProcessExecutionResult(
            1, "/app/project/src/A.Tests/NewTests.cs(1,1): error CS0116: A namespace [/app/project/src/A.Tests/A.Tests.csproj]", "");

        var result = await Service.ValidateBuildAsync(_project.Projects.Single().FilePath);

        Assert.False(result.IsSuccess);
        Assert.Contains("CS0116", result.StructuredErrors);
        Assert.Contains(_docker.Commands, x =>
            x.EndsWith(" python3 -m testmap_runner dotnet build /app/project/src/A.Tests/A.Tests.csproj --nologo", StringComparison.Ordinal));
    }

    /// <summary>Over the limit, the image has to last for the whole experiment, and then goes. No other one does.</summary>
    [Fact]
    [Trait("Category", "Unit")]
    public async Task Experiment_OverTheLimit_KeepsTheImageUntilItsEnd()
    {
        _config.RuntimeConfig.Docker.RepositoryImages.SizeLimitGb = 1;
        _docker.History = "2000000000\tRUN build\n";
        _docker.Images["testmap4/repo/owner/other:1-0123456789ab"] = "sha256:mine";

        await StartExperimentAsync();
        await RunMethodAsync();
        Assert.Equal(2, _docker.Images.Count);
        Assert.DoesNotContain(CollectionRules.CollectionId, (await RecordsAsync()).Keys);

        await Service.ReleaseImageAsync();
        await Service.ReleaseImageAsync();
        Assert.Equal("sha256:mine", Assert.Single(_docker.Images).Value);
        Assert.Throws<InvalidOperationException>(Service.RequireImage);
    }

    [Fact]
    [Trait("Category", "Unit")]
    public async Task Release_LeavesASavedImage()
    {
        await StartExperimentAsync();

        await Service.ReleaseImageAsync();

        Assert.Single(_docker.Images);
        Service.RequireImage();
    }

    /// <summary>Its attempts must not run in the shared image instead.</summary>
    [Fact]
    [Trait("Category", "Unit")]
    public async Task Experiment_WithoutAnImage_StopsBeforeItsAttempts()
    {
        _docker.FailingStage = "built";
        await StartExperimentAsync();

        Assert.Throws<InvalidOperationException>(Service.RequireImage);
        await Assert.ThrowsAsync<InvalidOperationException>(Service.DescribeMeasurementAsync);
        var run = await RunMethodAsync();
        Assert.False(run.Success);
        Assert.DoesNotContain(_docker.Commands, x => x.Split(' ')[0] is "run" or "create");
    }

    private BuildTestService Service => _provider.GetRequiredService<BuildTestService>();

    private Task<TestRunModel> StartExperimentAsync()
    {
        return Service.BuildTestAsync(BuildTestRunRequest.CreateBaseline(
            _project.Solutions.Select(x => x.FilePath), useRepositoryImage: true, isForExperiment: true));
    }

    private Task<TestRunModel> RunMethodAsync(bool mutation = false)
    {
        var tests = _project.Projects.Single().FilePath;
        return Service.BuildTestAsync(BuildTestRunRequest.CreateIteration(
            tests, "net8.0", null, mutationSourceProjectPath: mutation ? tests : null));
    }

    /// <summary>The next start of the program, with the same database and the same Docker.</summary>
    private async Task RestartAsync()
    {
        await _provider.DisposeAsync();
        _docker.Calls.Clear();
        _docker.Stages.Clear();
        CreateServices();
    }

    private async Task<Dictionary<string, string>> RecordsAsync()
    {
        return await _db.EnvironmentRecords.AsNoTracking().ToDictionaryAsync(x => x.Question, x => x.Value);
    }

    private async Task ChangeRecordAsync(string question, Func<string, string> change)
    {
        var record = await _db.EnvironmentRecords.SingleAsync(x => x.Question == question);
        record.Value = change(record.Value);
        await _db.SaveChangesAsync();
    }

    /// <summary>The code that the coverage of the stand-in is about.</summary>
    private async Task SeedWidgetAsync()
    {
        _docker.HasCoverage = true;
        var project = new CSharpProjectEntity { FilePath = "src/A/A.csproj", ContentHash = "p" };
        _db.CSharpProjects.Add(project);
        await _db.SaveChangesAsync();
        var file = new FileEntity { CSharpProjectId = project.Id, FilePath = "/x/src/Widget.cs", ContentHash = "f" };
        _db.Files.Add(file);
        await _db.SaveChangesAsync();
        _db.Objects.Add(new ObjectEntity
        {
            FileId = file.Id, Namespace = "N", Name = "Widget", Kind = "class", FullString = "class Widget",
            Location = new Location(0, 0, 50, 0), ContentHash = "o"
        });
        await _db.SaveChangesAsync();
    }
}
