using System.Text.RegularExpressions;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using TestMap.App;
using TestMap.Models;
using TestMap.Models.AgentTools;
using TestMap.Models.Configuration;
using TestMap.Models.Configuration.AiProviders;
using TestMap.Models.Configuration.Testing.Generation;
using TestMap.Models.Experiment;
using TestMap.Models.Targets;
using TestMap.Models.Testing;
using TestMap.Persistence.Ef;
using TestMap.Persistence.Ef.Entities.Code;
using TestMap.Persistence.Ef.Entities.Testing;
using TestMap.Services;
using TestMap.Services.Configuration;
using TestMap.Services.Experiment.Execution;
using TestMap.Services.TestExecution;
using TestMap.Services.TestExecution.Images;
using TestMap.Services.TestGeneration;
using TestMap.Services.TestGeneration.Execution;
using TestMap.Services.TestGeneration.TargetSelection;
using TestMap.Services.TestGeneration.Tasks;
using TestMap.Services.TestGeneration.Workspace;
using TestMap.UnitTests.TestExecution.Images;

namespace TestMap.UnitTests.TestGeneration.Tasks;

/// <summary>
/// A whole experiment with a task that the code doesn't know: it works on a test, and has a rule of its own for success. All
/// services are the real ones, apart from what needs Docker or a model.
/// </summary>
public sealed class MadeUpTaskExperimentTests : IAsyncLifetime
{
    private const int TestMember = 11;
    private const string TestId = "M:T.X";

    private readonly TemporaryGitRepository _repository = new();
    private readonly string _root = Directory.CreateTempSubdirectory("testmap-task-").FullName;
    private readonly StandIn _standIn = new();
    private ProjectModel _project = null!;
    private ServiceProvider _provider = null!;
    private TestMapDbContext _db = null!;

    public async Task InitializeAsync()
    {
        _repository.Write("tests/T.cs", "class T { void X() { } }");
        var commit = _repository.Commit("tests/T.cs");
        var config = new TestMapConfig();
        config.RuntimeConfig.Docker.DefaultContext = "desktop-linux";
        config.RuntimeConfig.FilePaths.OutputDirPath = Path.Combine(_root, "Output");
        config.AiProviderConfig.OpenAi.Model = "model-a";
        config.AiProviderConfig.OpenAi.ApiKey = "none";
        _project = new ProjectModel(
            "https://github.com/owner/name", "owner", "name", directoryPath: _repository.Directory,
            logsDirPath: Path.Combine(_root, "Logs"), outputDirPath: Path.Combine(_root, "Output"),
            databasePath: Path.Combine(_root, "test.db"), config: config)
        {
            Commit = commit,
            MaterializedRevision = new MaterializedRevision(
                "t", "owner/name", commit, commit, null,
                new TargetPaths(_repository.Directory, Path.Combine(_root, "test.db"), _root, _root),
                new string('a', 64), new string('b', 64), DateTimeOffset.UtcNow, MaterializationStatus.Available)
        };
        _project.EnsureProjectLogDir();
        _project.EnsureProjectOutputDir();

        var services = new ServiceCollection();
        services.AddTestMapServices(new ConfigurationService(config), config, new ProjectContext(_project));
        // All that a new task needs.
        services.AddSingleton(MadeUpTask.Catalog);
        services.AddSingleton(new MadeUpTargets.Target(TestMember, TestId, Describe));
        services.AddScoped<ITaskTargets, MadeUpTargets>();
        // What needs Docker or a model.
        services.AddScoped<IDockerCli>(_ => new FakeDocker());
        services.AddScoped<ITargetedBaselineService>(_ => _standIn);
        services.AddScoped<ITestGenerationPipelineService>(_ => _standIn);
        services.AddScoped<IGeneratedTestExecutionService>(_ => _standIn);
        services.AddScoped<IWorkspaceIntegrityService>(_ => _standIn);
        _provider = services.BuildServiceProvider();
        _db = _provider.GetRequiredService<TestMapDbContext>();
        await _db.Database.EnsureCreatedAsync();
        await SeedAsync();
    }

    public async Task DisposeAsync()
    {
        (_project.Logger as IDisposable)?.Dispose();
        using (var connection = new SqliteConnection(_db.Database.GetConnectionString())) SqliteConnection.ClearPool(connection);
        await _provider.DisposeAsync();
        _repository.Dispose();
        Directory.Delete(_root, true);
    }

    /// <summary>Unchanged coverage is a success here, and lost coverage isn't, however much the mutation score gained.</summary>
    [Theory]
    [Trait("Category", "Unit")]
    [InlineData(0.0, 0.0, GeneratedTestClassification.ValidatedEvidencePositive)]
    [InlineData(-0.1, 20.0, GeneratedTestClassification.ValidatedLowImpact)]
    [InlineData(null, 20.0, GeneratedTestClassification.ValidatedImpactUnknown)]
    public async Task Experiment_WorksOnTheTestAndJudgesByTheRuleOfTheTask(
        double? coverage, double? mutation, GeneratedTestClassification expected)
    {
        _standIn.Coverage = coverage;
        _standIn.Mutation = mutation;

        var run = await Experiment().RunExperimentAsync(Config());

        Assert.Equal(("Completed", MadeUpTask.Name), (run.Status, run.Objective));
        var chosen = await _db.CandidateInventory.AsNoTracking().Include(x => x.TargetTests).SingleAsync();
        Assert.Equal(
            (MadeUpTask.Name, TaskTargetKind.Test.ToString(), TestId, (int?)null),
            (chosen.Objective, chosen.TargetKind.ToString(), chosen.TargetName, chosen.SourceMemberId));
        Assert.Equal(TestMember, Assert.Single(chosen.TargetTests).TestMemberId);
        var item = await _db.ExperimentMatrixWorkItems.AsNoTracking().SingleAsync();
        Assert.Equal((MadeUpTask.Name, "Completed", ""), (item.Objective, item.Status, item.ErrorMessage));
        Assert.Contains($"|{MadeUpTask.Name}|test:{TestId}|", item.StableKey, StringComparison.OrdinalIgnoreCase);
        var attempt = await _db.Attempts.AsNoTracking().SingleAsync();
        Assert.Equal(expected.ToString(), attempt.Outcome);

        var row = ReadOnlyRow(run.ResultsFilePath);
        Assert.Equal(
            (MadeUpTask.Name, "Test", TestId, "", expected.ToString()),
            (row["objective"], row["target_kind"], row["target_name"], row["source_member_id"],
                row["outcome_classification"]));
        Assert.Equal(
            expected == GeneratedTestClassification.ValidatedEvidencePositive,
            bool.Parse(row["validated_evidence_positive"]));

        // An agent's attempt with the same numbers counts as the same.
        var (_, agent) = ToolPostAttemptMeasurementService.Classify(
            new TestRunModel { Success = true },
            new AttemptMetricComparison(0.5, 0.5 + coverage, coverage, "", 50, 50 + mutation, mutation, "", ""),
            MadeUpTask.Catalog.Get(MadeUpTask.Name));
        Assert.Equal(expected.ToString(), agent.ToString());
    }

    [Fact]
    [Trait("Category", "Unit")]
    public async Task Experiment_ThatGoesOnWithAnotherTask_IsRefusedAndNamesBoth()
    {
        await Experiment().RunExperimentAsync(Config());
        var other = Config();
        other.Objective = "test-suite-expansion";

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => Experiment().RunExperimentAsync(other));

        Assert.Contains($"began with the task '{MadeUpTask.Name}'", error.Message);
        Assert.Contains("the config now has 'TestSuiteExpansion'", error.Message);
        Assert.Equal(1, await _db.ExperimentRuns.CountAsync());
        // The same task goes on, and finds everything done.
        await Experiment().RunExperimentAsync(Config());
        Assert.Equal(1, _standIn.Generated);
    }

    private ExperimentOrchestrationService Experiment()
    {
        return ActivatorUtilities.GetServiceOrCreateInstance<ExperimentOrchestrationService>(_provider);
    }

    private ExperimentConfig Config()
    {
        return new ExperimentConfig
        {
            Objective = "shorten-test", Approaches = [TestGenerationApproach.Naive], IncludeProviders = ["OpenAi"],
            ExperimentSeriesId = "series", Resume = { Enabled = true }, OutputPath = Path.Combine(_root, "results.csv")
        };
    }

    private static Dictionary<string, string> ReadOnlyRow(string file)
    {
        var lines = File.ReadAllLines(file);
        Assert.Equal(2, lines.Length);
        // A comma between quotes doesn't end a value.
        var values = Regex.Split(lines[1], ",(?=(?:[^\"]*\"[^\"]*\")*[^\"]*$)");
        return lines[0].Split(',').Zip(values).ToDictionary(x => x.First, x => x.Second.Trim('"'));
    }

    private CandidateMethodContext Describe(CandidateMethod target)
    {
        return new CandidateMethodContext
        {
            Method = target, MethodSignature = "void X()", ContainingClass = "T", TestNamespace = "", TestClassName = "T",
            TestFilePath = Path.Combine(_repository.Directory, "tests", "T.cs"),
            SourceFilePath = Path.Combine(_repository.Directory, "tests", "T.cs"),
            SourceLocation = new CandidateSourceLocation(), SourceProjectPath = "tests/T.csproj",
            TestProjectPath = "tests/T.csproj", TargetBuildFramework = "net10.0", SolutionFilePath = "", ExampleTest = "",
            TestClass = "", TestFileContents = "", TestSupportContext = "", TestFramework = "xunit", TestDependencies = "",
            CoverageGapSummary = ""
        };
    }

    private async Task SeedAsync()
    {
        _db.Add(new CSharpSolutionEntity { Id = 1, FilePath = "a.sln" });
        await _db.SaveChangesAsync();
        _db.Add(new CSharpProjectEntity { Id = 1, SolutionId = 1, FilePath = "tests/T.csproj", IsTestProject = true });
        await _db.SaveChangesAsync();
        _db.Add(new FileEntity { Id = 1, CSharpProjectId = 1, FilePath = "tests/T.cs" });
        await _db.SaveChangesAsync();
        _db.Add(new ObjectEntity { Id = 1, FileId = 1, Name = "T", Kind = "class", Signature = "T:T" });
        await _db.SaveChangesAsync();
        _db.Add(new MemberEntity { Id = TestMember, ObjectEntityId = 1, Name = "X", Kind = "method", Signature = TestId });
        _db.Add(new TestRunEntity { Id = StandIn.Baseline, RunId = "baseline" });
        await _db.SaveChangesAsync();
    }

    /// <summary>What needs Docker or a model.</summary>
    private sealed class StandIn :
        ITargetedBaselineService, ITestGenerationPipelineService, IGeneratedTestExecutionService, IWorkspaceIntegrityService
    {
        public const int Baseline = 1;
        public double? Coverage { get; set; } = 0;
        public double? Mutation { get; set; } = 0;
        public int Generated { get; private set; }

        public Task<TargetedBaselineResult> RunAsync(
            int experimentRunId, CandidateMethod candidate, CandidateMethodContext methodContext,
            CancellationToken cancellationToken = default)
        {
            return Task.FromResult(new TargetedBaselineResult { Ran = true, TestRunId = Baseline, Usable = true });
        }

        public Task<TestGenerationResult> GenerateTestAsync(
            TestGenerationRequest request, CancellationToken cancellationToken = default)
        {
            Generated++;
            Assert.Equal(MadeUpTask.Name, request.Objective);
            return Task.FromResult(new TestGenerationResult { Success = true, GeneratedTest = "x", TestMethodName = "X" });
        }

        public Task<TestGenerationResult> RepairTestAsync(
            TestRepairRequest request, CancellationToken cancellationToken = default)
        {
            throw new NotSupportedException();
        }

        public Task<GeneratedTestExecutionResult> ExecuteAsync(
            CandidateMethodContext context, string generatedTest, string testMethodName, TestActionExecutorMode mode,
            int? experimentRunId = null, int? baselineTestRunId = null, int? attemptId = null,
            CancellationToken cancellationToken = default)
        {
            return Task.FromResult(new GeneratedTestExecutionResult
            {
                CodeExtracted = true, MethodNameExtracted = true, ApplicationSucceeded = true, CompilationSucceeded = true,
                TestsExecuted = true, AllTestsPassed = true, CoverageImprovement = Coverage, MutationScoreImprovement = Mutation,
                BaselineTestRunId = baselineTestRunId
            });
        }

        public Task<WorkspaceIntegrityObservation> EvaluateAsync(
            IntegrityCheckpoint checkpoint, bool allowExpectedChanges = false, int? experimentRunId = null,
            string? producerLane = null, string? workItemStableKey = null, int? attemptNumber = null,
            CancellationToken cancellationToken = default)
        {
            return Task.FromResult(new WorkspaceIntegrityObservation(
                0, experimentRunId, new string('a', 64), producerLane, workItemStableKey, attemptNumber, checkpoint,
                new string('b', 40), new string('b', 40), true, false, WorkspaceIntegrityStatus.VerifiedClean, "clean",
                DateTimeOffset.UtcNow));
        }
    }
}
