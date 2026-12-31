using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using TestMap.Models.Testing;
using TestMap.Persistence.Ef.Entities.Experiment;
using TestMap.Persistence.Ef.Repositories;
using TestMap.Rules;
using TestMap.Services.StaticAnalysis;
using TestMap.Services.TestExecution.Collection;
using TestMap.Services.TestExecution.Images;

namespace TestMap.UnitTests.TestExecution.Images;

/// <summary>
/// A repository is collected once, and each study works on a copy. The code analysis is a stand-in here:
/// <see cref="_analyzed"/> counts how often it would have run.
/// </summary>
public sealed partial class BuildTestServiceImageTests
{
    /// <summary>The point of it all: another study builds nothing, runs nothing and analyzes nothing.</summary>
    [Theory]
    [Trait("Category", "Unit")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task SecondStudy_WithItsOwnOutputFolder_CollectsNothingAndLeavesTheSavedDatabaseAsItIs(bool collectedByCollectTests)
    {
        var first = collectedByCollectTests ? await CollectTestsAsync() : await StartExperimentAsync();
        var measuredWith = collectedByCollectTests ? null : await Service.DescribeMeasurementAsync();
        var saved = Assert.Single(await SavedDatabasesAsync());
        var file = Databases.DatabaseOf(saved);
        var checksum = await CollectedDatabaseFolder.HashAsync(file);
        Assert.Equal(checksum, saved.Sha256);
        var report = await _db.MutationTestingReports.AsNoTracking().Select(x => x.ReportPath).SingleAsync();
        await AddExperimentAsync();
        await RunMethodAsync();
        await RestartAsync(2);

        var second = await StartExperimentAsync();

        Assert.Equal((first.RunId, 1), (second.RunId, _analyzed));
        Assert.All(_docker.Calls, x => Assert.Contains(x[2], Reading));
        Assert.Single(await _db.TestRuns.AsNoTracking().ToListAsync());
        Assert.False(await _db.ExperimentRuns.AnyAsync());
        Assert.True(await _db.Objects.AnyAsync());
        Assert.True(Service.LatestRestoreSucceeded && Service.LatestBuildSucceeded && Service.LatestTestsExecuted);
        Assert.Equal((first.Success, first.Coverage, first.MutationScore),
            (Service.LatestSuccess, Service.LatestCoverage, Service.LatestMutationScore));
        if (measuredWith != null) Assert.Equal(measuredWith, await Service.DescribeMeasurementAsync());
        Assert.True(File.Exists(Path.Combine(_root, "study-2", report!)));

        // The attempts run in the image that the results come from, and write only to the copy.
        await AddExperimentAsync();
        _repository.Write("src/A.Tests/NewTests.cs", "new");
        await RunMethodAsync(mutation: true);
        Assert.Contains(_docker.Commands, x => x.StartsWith("create ", StringComparison.Ordinal) && x.Contains(" sha256:id1 "));
        Assert.Equal(3, await _db.TestRuns.CountAsync() + 1);
        Assert.Equal(checksum, await CollectedDatabaseFolder.HashAsync(file));
        Assert.Equal([file], Directory.GetFiles(Path.GetDirectoryName(file)!));
        Assert.Equal(saved, Assert.Single(await SavedDatabasesAsync()));
        Assert.True(File.GetAttributes(file).HasFlag(FileAttributes.ReadOnly));
    }

    /// <summary>Whatever isn't the same leads to a new collection, and the saved database of before stays as it is.</summary>
    [Theory]
    [Trait("Category", "Unit")]
    [InlineData("commit", "It has no saved image that is in the list.")]
    [InlineData("image", "It has no saved image that is in the list.")]
    [InlineData("tools", "Stryker or a coverage tool (dotnet-stryker 1 then, dotnet-stryker 2 now)")]
    [InlineData("concurrency", "when it was collected: the setting StrykerConcurrency (4 then, 7 now).")]
    [InlineData("assertions", "the setting ProjectAssertions (none then, ")]
    [InlineData("call depth", "the setting MaxTestCodeDepth (")]
    [InlineData("frameworks", "the answer about ")]
    [InlineData("rules", "the rules (tests-0 then, ")]
    [InlineData("analysis", "the rules (analysis-0 then, ")]
    [InlineData("plan", "the steps that run (0 then, ")]
    [InlineData("layout", "the layout of the database (0 then, ")]
    [InlineData("libraries", "the packages that read the code (0 then, ")]
    [InlineData("list", "It has no saved image that is in the list.")]
    [InlineData("gone", "The file is gone or can't be read.")]
    [InlineData("damaged", "The file is gone or can't be read.")]
    [InlineData("changed", "the file has changed since it was saved")]
    public async Task SecondStudy_AfterAChange_CollectsAgainAndSaysWhy(string change, string reason)
    {
        _config.RuntimeConfig.Docker.StrykerConcurrency = 4;
        var first = await StartExperimentAsync();
        var saved = Assert.Single(await SavedDatabasesAsync());
        await ChangeAsync(change, saved);
        var file = new FileInfo(Databases.DatabaseOf(saved));
        var checksum = file.Exists ? await CollectedDatabaseFolder.HashAsync(file.FullName) : null;
        await RestartAsync(2);
        var before = Log().Split('\n').Length - 1;

        var second = await StartExperimentAsync();

        Assert.Null(second.FailureAnalysis);
        Assert.NotEqual(first.RunId, second.RunId);
        Assert.Equal(("mutation", 2), (Steps()[^1], _analyzed));
        Assert.Equal(change == "commit", _docker.Stages.Count > 0);
        Assert.Contains(reason, string.Join('\n', Log().Split('\n').Skip(before).Where(x => x.Contains("database") || x.Contains("Collecting"))));
        Assert.Single(await _db.TestRuns.AsNoTracking().ToListAsync());
        if (checksum != null) Assert.Equal(checksum, await CollectedDatabaseFolder.HashAsync(file.FullName));

        // The list was deleted, and nothing in Docker says how the image was checked. So there is nothing to add this one to.
        if (change == "list") return;
        await RestartAsync(3);
        Assert.Equal((second.RunId, 2), ((await StartExperimentAsync()).RunId, _analyzed));
    }

    /// <summary>What an experiment began with counts until it is over, except for what only its next attempts are read with.</summary>
    [Theory]
    [Trait("Category", "Unit")]
    [InlineData("concurrency")]
    [InlineData("assertions")]
    [InlineData("tools")]
    [InlineData("nothing")]
    [InlineData("libraries")]
    public async Task ExperimentStartedAgain_GoesOnOrStops(string change)
    {
        var first = await StartExperimentAsync();
        await AddExperimentAsync();
        await RunMethodAsync();
        var records = await RecordsAsync();
        if (change == "libraries")
        {
            await ChangeRecordAsync(CollectionRules.KeyId, x => x.Replace("libraries=", "libraries=0, "));
            records = await RecordsAsync();
        }
        else
        {
            await ChangeAsync(change, Assert.Single(await SavedDatabasesAsync()));
        }

        await RestartAsync();

        if (change is "nothing" or "libraries")
        {
            Assert.Equal((first.RunId, 1), ((await StartExperimentAsync()).RunId, _analyzed));
            Assert.All(_docker.Calls, x => Assert.Contains(x[2], Reading));
            Assert.Equal(change == "libraries", Log().Contains("The packages that read the code are other ones"));
        }
        else
        {
            var error = await Assert.ThrowsAsync<InvalidOperationException>(StartExperimentAsync);
            Assert.Contains("OutputDirPath", error.Message);
            Assert.Contains("Not the same as when it was collected", error.Message);
        }

        Assert.Equal(records, await RecordsAsync());
        Assert.Equal(2, await _db.TestRuns.CountAsync());
        Assert.Single(await _db.ExperimentRuns.ToListAsync());
        Assert.Single(await SavedDatabasesAsync());
    }

    [Fact]
    [Trait("Category", "Unit")]
    public async Task CollectTests_NeverUsesEarlierResultsAndLeavesAnExperimentAlone()
    {
        var first = await CollectTestsAsync();
        await RestartAsync();

        var second = await CollectTestsAsync();

        Assert.NotEqual(first.RunId, second.RunId);
        Assert.Equal(2, _analyzed);
        Assert.Equal(second.RunId, (await _db.TestRuns.AsNoTracking().SingleAsync()).RunId);
        Assert.Equal(2, (await SavedDatabasesAsync()).Count);

        // The newest one is what the next study gets.
        await RestartAsync(2);
        Assert.Equal(second.RunId, (await StartExperimentAsync()).RunId);

        await AddExperimentAsync();
        await RestartAsync(2);
        await Assert.ThrowsAsync<InvalidOperationException>(CollectTestsAsync);
        Assert.Single(await _db.ExperimentRuns.ToListAsync());
    }

    /// <summary>What generate-tests left is work of its own. It stays, and no other study gets it.</summary>
    [Fact]
    [Trait("Category", "Unit")]
    public async Task OutputFolderWithGeneratedTests_IsNeitherReplacedNorSaved()
    {
        await CollectTestsAsync();
        await RunMethodAsync();
        await RestartAsync();

        await CollectTestsAsync();

        Assert.Equal(3, await _db.TestRuns.CountAsync());
        Assert.Single(await SavedDatabasesAsync());
    }

    /// <summary>Its end is missing, so it is neither used nor kept, whatever is there already.</summary>
    [Theory]
    [Trait("Category", "Unit")]
    [InlineData("before the results")]
    [InlineData("before the analysis was looked at")]
    [InlineData("test results")]
    [InlineData("coverage")]
    [InlineData("mutation")]
    public async Task InterruptedCollection_IsCollectedAgain(string where)
    {
        var first = await StartExperimentAsync();
        await Images.RemoveDatabasesAsync((await SavedDatabasesAsync()).Select(x => x.Folder).ToList());
        switch (where)
        {
            case "before the results":
                await _db.EnvironmentRecords.Where(x => x.Question == CollectionRules.KeyId).ExecuteDeleteAsync();
                break;
            case "before the analysis was looked at":
                await _db.EnvironmentRecords.Where(x => x.Question == CollectionRules.AnalysisId).ExecuteDeleteAsync();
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
        }

        await Collected.KeepAsync();
        if (where != "before the analysis was looked at") Assert.Empty(await SavedDatabasesAsync());
        await _db.EnvironmentRecords.Where(x => x.Question == CollectionRules.AnalysisId && where.StartsWith("before the analysis"))
            .ExecuteDeleteAsync();
        await RestartAsync();
        var second = await StartExperimentAsync();

        Assert.Equal(2, _analyzed);
        // Only the analysis was missing, so the tests and the mutants don't run again.
        Assert.Equal(where == "before the analysis was looked at", first.RunId == second.RunId);
        Assert.Single(await _db.TestRuns.AsNoTracking().ToListAsync());
        Assert.NotEmpty(await SavedDatabasesAsync());
    }

    /// <summary>A repository whose code wasn't read completely isn't what others should start from.</summary>
    [Fact]
    [Trait("Category", "Unit")]
    public async Task CollectionWithoutAllCode_IsNotKept()
    {
        _problem = "A.csproj couldn't be analyzed.";

        var first = await StartExperimentAsync();

        Assert.Empty(await SavedDatabasesAsync());
        Assert.Contains(_problem, (await RecordsAsync())[CollectionRules.AnalysisId]);

        _problem = null;
        await RestartAsync();
        Assert.Equal((first.RunId, 2), ((await StartExperimentAsync()).RunId, _analyzed));
        Assert.Single(await SavedDatabasesAsync());
    }

    /// <summary>A disk that is full must not cost a study its results.</summary>
    [Fact]
    [Trait("Category", "Unit")]
    public async Task Collection_ThatCannotBeSaved_StillServesItsOwnStudy()
    {
        _config.RuntimeConfig.FilePaths.DatabasesDirPath = Path.Combine(_root, "a-file");
        await File.WriteAllTextAsync(Path.Combine(_root, "a-file"), "x");

        var run = await StartExperimentAsync();

        Assert.True(run.Success);
        Assert.Empty(await SavedDatabasesAsync());
        Assert.Contains("couldn't be kept for other experiments", Log());
        await RestartAsync();
        Assert.Equal((run.RunId, 1), ((await StartExperimentAsync()).RunId, _analyzed));
    }

    /// <summary>The copy is about the folder and the target of its own study.</summary>
    [Fact]
    [Trait("Category", "Unit")]
    public async Task Copy_NamesTheProjectOfItsStudy()
    {
        await StartExperimentAsync();
        _project.ContentHash = "another target file";

        await RestartAsync(2);
        await StartExperimentAsync();

        var stored = await _db.Projects.AsNoTracking().SingleAsync();
        Assert.Equal((_project.DbId, "another target file"), (stored.Id, stored.ContentHash));
        Assert.Equal(_project.DatabasePath, stored.DatabasePath);
        await RestartAsync(2);
        Assert.Single(await _db.Projects.AsNoTracking().ToListAsync());
    }

    private async Task ChangeAsync(string change, SavedDatabase saved)
    {
        var image = RepositoryImages()[0].Key;
        switch (change)
        {
            case "nothing":
                break;
            case "commit":
                _repository.Write("src/A.sln", "y");
                _project.Commit = _repository.Commit("src/A.sln");
                break;
            case "image":
                _docker.Images[image] = "sha256:other";
                break;
            case "tools":
                _docker.Tools = FakeDocker.ToolsWith(2, 1);
                break;
            case "concurrency":
                _config.RuntimeConfig.Docker.StrykerConcurrency = 7;
                break;
            case "assertions":
                _config.TestingConfig.ProjectAssertions["owner/name"] = new() { ["BeSuccess"] = AssertionKind.Value };
                break;
            case "call depth":
                _config.TestingConfig.GenerationConfig.TargetSelection.MaxTestCodeDepth++;
                break;
            case "frameworks":
                await ChangeSavedAsync(saved, "UPDATE environment_records SET value = value || 'x' WHERE question = " +
                                              $"'{EnvironmentRules.TestCommandId}'");
                break;
            case "rules":
                await ChangeSavedKeyAsync(saved, RuleVersions.Tests, "tests-0");
                break;
            case "analysis":
                await ChangeSavedKeyAsync(saved, RuleVersions.Analysis, "analysis-0");
                break;
            case "plan" or "layout" or "libraries":
                var key = (await RecordsAsync())[CollectionRules.KeyId];
                var part = key.Split("; ").Single(x => x.StartsWith(change + "=", StringComparison.Ordinal));
                await ChangeSavedKeyAsync(saved, part, change + "=0");
                break;
            case "list":
                File.Delete(Images.Path);
                break;
            case "gone":
                Assert.Null(Databases.Remove(saved));
                break;
            case "damaged":
                Writable(saved);
                await File.WriteAllTextAsync(Databases.DatabaseOf(saved), "not a database");
                break;
            case "changed":
                Writable(saved);
                await using (var file = File.Open(Databases.DatabaseOf(saved), FileMode.Append)) file.WriteByte(0);
                break;
            default:
                throw new ArgumentException(change);
        }
    }

    private Task ChangeSavedKeyAsync(SavedDatabase saved, string from, string to)
    {
        return ChangeSavedAsync(saved, $"UPDATE environment_records SET value = replace(value, '{from}', '{to}') " +
                                       $"WHERE question = '{CollectionRules.KeyId}'");
    }

    /// <summary>As if another build had collected it: also the checksum in the list is the one of the changed file.</summary>
    private async Task ChangeSavedAsync(SavedDatabase saved, string command)
    {
        Writable(saved);
        var file = Databases.DatabaseOf(saved);
        await using (var connection = new SqliteConnection($"Data Source={file};Pooling=False"))
        {
            await connection.OpenAsync();
            var update = connection.CreateCommand();
            update.CommandText = command;
            Assert.Equal(1, await update.ExecuteNonQueryAsync());
        }

        var image = Assert.Single(await Images.ReadAsync());
        await Images.RemoveDatabasesAsync([saved.Folder]);
        await Images.AddDatabaseAsync(image.Image, saved with { Sha256 = await CollectedDatabaseFolder.HashAsync(file) });
    }

    private void Writable(SavedDatabase saved)
    {
        File.SetAttributes(Databases.DatabaseOf(saved), FileAttributes.Normal);
    }

    private async Task AddExperimentAsync()
    {
        _db.ExperimentRuns.Add(new ExperimentRunEntity { Task = "extend", Status = "running" });
        await _db.SaveChangesAsync();
    }

    private SavedImageList Images => SavedImageList.For(_config.RuntimeConfig.FilePaths);
    private CollectedDatabaseFolder Databases => CollectedDatabaseFolder.For(_config.RuntimeConfig.FilePaths);

    private async Task<List<SavedDatabase>> SavedDatabasesAsync()
    {
        return (await Images.ReadAsync()).SelectMany(x => x.Databases).ToList();
    }
}
