using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using TestMap.Services.Measurement;
using TestMap.Models.AgentTools;
using TestMap.Models.Configuration;
using TestMap.Models.Configuration.AiProviders;
using TestMap.Models.Configuration.Experiment;
using TestMap.Models.Configuration.Testing.Generation;
using TestMap.Models.Experiment;
using TestMap.Models.Testing;
using TestMap.Persistence.Ef;
using TestMap.Persistence.Ef.Entities.Experiment;
using TestMap.Persistence.Ef.Repositories.Experiment;
using TestMap.Rules;
using TestMap.Services.Experiment.Execution;
using TestMap.Services.Tasks;
using TestMap.UnitTests.TestGeneration;

namespace TestMap.UnitTests.Tasks;

/// <summary>
/// Shows with <see cref="StrengthenTestTask"/> that the code that runs experiments needs no change for another task: it
/// chooses, saves, finds again, asks and judges by what the task says. What an agent is asked is in
/// <see cref="AgentTools.AgentToolEvaluationLaneTests"/>.
/// </summary>
[Trait("Category", "Unit")]
public sealed class SecondTaskTests : IAsyncLifetime
{
    private const string Repository = "owner/repo", Commit = "abc", Group = "series-a";
    private const int Method = 11, Test = 21;

    private readonly string _folder = Path.Combine(Path.GetTempPath(), $"testmap-task-{Guid.NewGuid():N}");
    private readonly SqliteConnection _connection = new("Data Source=:memory:");
    private readonly StrengthenTestTask _task = new();
    private readonly TaskCatalog _tasks;
    private TestMapDbContext _db = null!;

    public SecondTaskTests()
    {
        _tasks = new TaskCatalog(new AddTestsTask(), _task);
    }

    public async Task InitializeAsync()
    {
        await _connection.OpenAsync();
        _db = await MethodSelectionServiceContextMappingTests.CreateDatabaseAsync(_connection);
        await MethodSelectionServiceContextMappingTests.SeedSelectionProjectAsync(_db);
        _db.ExperimentRuns.AddRange(
            new ExperimentRunEntity { Id = 1, Task = _task.Name }, new ExperimentRunEntity { Id = 2, Task = _task.Name });
        await _db.SaveChangesAsync();
    }

    public async Task DisposeAsync()
    {
        await _db.DisposeAsync();
        await _connection.DisposeAsync();
        if (Directory.Exists(_folder)) Directory.Delete(_folder, true);
    }

    [Theory]
    [InlineData("Passed", true)]
    [InlineData("Failed", false)]
    public async Task Selection_ChoosesATestByTheRuleOfTheTask(string outcome, bool eligible)
    {
        var chosen = await SelectAsync(outcome);

        var row = await _db.CandidateInventory.AsNoTracking().SingleAsync();
        Assert.Equal((_task.Name, nameof(SubjectKind.Test)), (row.Task, row.SubjectKind));
        Assert.Equal((Test, Method), (row.ExistingTestMemberId!.Value, row.SourceMemberId!.Value));
        Assert.Equal(eligible ? "" : "The test doesn't pass.", row.IneligibilityReason);
        // Gaps don't matter for it, so nothing is said about them.
        Assert.Equal((null, null, null, ""), (row.HasCoverageGap, row.HasMutationGap, row.GapGroup, row.GapReason));
        Assert.Equal(eligible ? [Test] : Array.Empty<int?>(), chosen.Select(x => x.SubjectMemberId));
    }

    [Fact]
    public async Task SavedList_NamesTheTestAndFindsItAgain()
    {
        var chosen = await SelectAsync("Passed");
        var lists = new CandidateListService(_db, RootConfig(), _tasks);
        var config = Config(CandidateCohortMode.Create);

        var saved = await lists.CreateAsync(config, Repository, Commit, chosen, "run");

        Assert.Equal(_task.Name, saved.List.Selection.Task);
        Assert.Null(saved.List.Selection.Gaps);
        var listed = Assert.Single(saved.List.Candidates);
        Assert.Equal("DirectTarget_InvokesProductionMethod", listed.Id);
        Assert.EndsWith("TargetServiceTests.cs", listed.Path);
        var service = await MethodSelectionServiceContextMappingTests.CreateServiceAsync(_db, tasks: _tasks);
        var again = await service.SelectCandidateMethodsAsync(config, true, 2, saved.List.Candidates);
        Assert.Equal(Test, Assert.Single(again).SubjectMemberId);

        var other = Config(CandidateCohortMode.Reuse);
        other.Task = TaskNames.AddTests;
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => lists.ReadAsync(other, Repository, Commit));
        Assert.Contains("Task is 'strengthen-test' in the list and 'add-tests' in this run", error.Message);
    }

    /// <summary>Going on with an experiment finds the test, and the same test for another task is other work.</summary>
    [Fact]
    public async Task Resume_FindsTheTestByItsTask()
    {
        var candidate = Assert.Single(await SelectAsync("Passed"));
        candidate.ExperimentRunId = 1;
        var candidates = new CandidateMethodRepository(_db);
        candidate.Id = await candidates.InsertAsync(candidate);
        var resume = new ExperimentResumeService();
        var item = resume.CreateWorkItem(1, Group, Repository, Commit, _task.Name, candidate, MatrixItem());
        await new ExperimentMatrixWorkItemRepository(_db).UpsertAsync(item);

        var found = await candidates.GetForResumeGroupAsync(
            ExperimentResumeService.BuildResumeGroupKeyPrefixes(Group, Repository, Commit, _task.Name));

        var again = Assert.Single(found);
        Assert.Equal((SubjectKind.Test, Test, Method), (again.SubjectKind, again.SubjectMemberId!.Value, again.MemberId));
        Assert.Equal(
            item.StableKey, resume.BuildStableKey(Group, Repository, Commit, _task.Name, again, MatrixItem()));
        Assert.Contains($"|strengthen-test|test-member:{Test}|", item.StableKey);
        Assert.Empty(await candidates.GetForResumeGroupAsync(
            ExperimentResumeService.BuildResumeGroupKeyPrefixes(Group, Repository, Commit, TaskNames.AddTests)));
    }

    /// <summary>Better coverage is enough for adding tests, and not for this task. Agents and models get the same answer.</summary>
    [Theory]
    [InlineData(0.2, 0.0, GeneratedTestClassification.ValidatedEvidencePositive, GeneratedTestClassification.ValidatedLowImpact)]
    [InlineData(0.0, 5.0, GeneratedTestClassification.ValidatedEvidencePositive, GeneratedTestClassification.ValidatedEvidencePositive)]
    public void Judge_EachTaskHasItsOwnIdeaOfSuccess(
        double coverage, double mutationScore, GeneratedTestClassification addingTests, GeneratedTestClassification strengthening)
    {
        var run = new TestRunModel { Success = true, Results = [new TestResultModel { Outcome = "Passed" }] };
        var comparison = new AttemptMetricComparison(
            0.5, 0.5 + coverage, coverage, "Paired", 50, 50 + mutationScore, mutationScore, "Paired", "Complete");
        var measured = PatchMeasurementService.Judge(run, null, comparison);

        Assert.Equal(addingTests, new AddTestsTask().Judge(measured.Evidence).Outcome);
        Assert.Equal(strengthening, _task.Judge(measured.Evidence).Outcome);
    }

    [Fact]
    public void Settings_OnlyWhatTheTaskAllows()
    {
        var config = Config(CandidateCohortMode.Disabled);
        config.Approaches = [TestGenerationApproach.Naive];
        Assert.Same(_task, ExperimentConfigurationValidator.ValidateMatrixSettings(config, _tasks));

        config.Approaches = [TestGenerationApproach.Naive, TestGenerationApproach.MetricsDriven];
        var error = Assert.Throws<InvalidOperationException>(
            () => ExperimentConfigurationValidator.ValidateMatrixSettings(config, _tasks));

        Assert.Contains("'MetricsDriven' can't be used for the task 'strengthen-test'", error.Message);
        Assert.EndsWith(" strengthen-test-3", RuleVersions.For(_task));
    }

    private async Task<List<CandidateMethod>> SelectAsync(string outcome)
    {
        await MethodSelectionServiceContextMappingTests.SeedTestRunAsync(
            _db, 1, TestReportRole.RepositoryBaseline, outcome);
        var service = await MethodSelectionServiceContextMappingTests.CreateServiceAsync(_db, tasks: _tasks);
        return await service.SelectCandidateMethodsAsync(Config(CandidateCohortMode.Disabled), true, 1);
    }

    private TestMapConfig RootConfig()
    {
        var config = new TestMapConfig();
        config.RuntimeConfig.FilePaths.OutputDirPath = _folder;
        return config;
    }

    private ExperimentConfig Config(CandidateCohortMode mode)
    {
        return new ExperimentConfig
        {
            Task = _task.Name, CandidateLimit = 5, CandidateCohort = new CandidateCohortConfig { Id = "study", Mode = mode }
        };
    }

    private static GenerationExperimentMatrixItem MatrixItem()
    {
        return new GenerationExperimentMatrixItem
        {
            VariantId = "v1", Provider = AiProvider.OpenAi, Approach = TestGenerationApproach.Naive,
            ContextMode = GenerationContextMode.NoHistory, BudgetMode = GenerationBudgetMode.PassAt1,
            Steps = new GenerationStepConfig { VariantId = "baseline" }, Temperature = 0
        };
    }
}
