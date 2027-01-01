using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using TestMap.App;
using TestMap.Models;
using TestMap.Models.AgentTools;
using TestMap.Models.Configuration.Testing.Generation;
using TestMap.Models.Experiment;
using TestMap.Models.Targets;
using TestMap.Persistence.Ef;
using TestMap.Persistence.Ef.Entities.Experiment;
using TestMap.Persistence.Ef.Repositories.AgentTools;
using TestMap.Persistence.Ef.Repositories.Experiment;
using TestMap.Rules;
using TestMap.Services.AgentTools;
using TestMap.Services.Experiment.Execution;
using TestMap.Services.Measurement;
using TestMap.Services.StaticAnalysis.Assertions;
using TestMap.Services.Tasks;
using TestMap.Services.TestGeneration;
using TestMap.Services.TestGeneration.Patches;
using TestMap.Services.TestGeneration.Workspace;
using TestMap.UnitTests.TestGeneration.Patches;

namespace TestMap.UnitTests.Experiment.Execution;

/// <summary>What becomes of a patch in an experiment and in <c>generate-tests</c>, whoever wrote it.</summary>
public sealed class TrialTests
{
    private static readonly PatchProblem DoesNotCompile = new(
        TestFailureKind.Compilation, "roslyn-pre-build", "LocalSyntax", "; expected", "CS1002");

    [Fact]
    [Trait("Category", "Unit")]
    public async Task TheSamePatch_CountsTheSame_FromAModelAndFromAnAgent()
    {
        await using var database = await Database.CreateAsync();
        var byModel = new ModelTrialSetup(database);
        var byAgent = AgentTrial(database);

        var heardByModel = await RunAsync(byModel.Trial, new ModelPatch { Attempt = new(1), TestCode = "x", TestMethodName = "New" });
        var heardByAgent = await RunAsync(
            byAgent, new AgentPatch { Attempt = new(1), Status = ToolRunStatus.Completed, ChangedFiles = ["tests/A.cs"] });
        var attempt = byModel.Trial.Attempts[0];
        attempt.CompletedAt = DateTime.UtcNow;
        await new GenerationAttemptRepository(database.Context).EndAsync(attempt);

        Assert.Equal(heardByModel, heardByAgent);
        var saved = await database.Context.Attempts.AsNoTracking().OrderBy(x => x.Id).ToListAsync();
        Assert.Equal(
            (saved[0].Passed, saved[0].Outcome, saved[0].CoverageAfter, saved[0].MutationScoreAfter, saved[0].BaselineTestRunId),
            (saved[1].Passed, saved[1].Outcome, saved[1].CoverageAfter, saved[1].MutationScoreAfter, saved[1].BaselineTestRunId));
        Assert.Equal(nameof(GeneratedTestClassification.ValidatedEvidencePositive), saved[0].Outcome);
    }

    [Fact]
    [Trait("Category", "Unit")]
    public async Task ARepair_KnowsItsParent_AndEveryAttemptEndsInACleanCheckout()
    {
        await using var database = await Database.CreateAsync();
        var setup = new ModelTrialSetup(database);

        await RunAsync(setup.Trial, new ModelPatch { Attempt = new(1), TestCode = "x", TestMethodName = "New", Problem = DoesNotCompile });
        await RunAsync(setup.Trial, new ModelPatch { Attempt = new(2, 1), TestCode = "y", TestMethodName = "New" });

        var (first, second) = (setup.Trial.Attempts[0], setup.Trial.Attempts[1]);
        Assert.Equal((false, null, null), (first.IsRepairAttempt, first.ParentAttemptId, first.ParentAttemptNumber));
        Assert.Equal((true, first.Id, 1), (second.IsRepairAttempt, second.ParentAttemptId, second.ParentAttemptNumber));
        Assert.Equal(["start 1", "restore 1", "start 2", "restore 2"], setup.Checkout.Events);
        // Only the second got as far as a build.
        Assert.Single(setup.Measurement.Measured);
    }

    /// <summary>It isn't measured, and its row still says what coverage was before it.</summary>
    [Fact]
    [Trait("Category", "Unit")]
    public async Task APatchThatIsTurnedDown_KeepsTheValuesBeforeIt()
    {
        await using var database = await Database.CreateAsync();
        var setup = new ModelTrialSetup(database);

        var heard = await RunAsync(
            setup.Trial, new ModelPatch { Attempt = new(1), TestCode = "x", TestMethodName = "New", Problem = DoesNotCompile });

        var execution = setup.Trial.Attempts[0].TestExecution!;
        Assert.Equal((0.5, null, 40.0), (execution.CoverageBefore, execution.CoverageAfter, execution.BaselineMutationScore));
        Assert.Equal((false, TestClassification.ValidationFailed), (execution.CompilationSuccess, execution.Classification));
        Assert.Equal((RepairReason.NotBuilt, "CS1002"), (heard.Reason, heard.Errors));
    }

    [Theory]
    [Trait("Category", "Unit")]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ScoresAreOnlyTold_WhenTheSettingSaysSo(bool showScores)
    {
        await using var database = await Database.CreateAsync();

        var heard = await RunAsync(
            new ModelTrialSetup(database, showScores: showScores).Trial,
            new ModelPatch { Attempt = new(1), TestCode = "x", TestMethodName = "New" });

        Assert.Equal(showScores ? new PatchScores(0.5, 0.75, 40, 40, true) : null, heard.Scores);
    }

    /// <summary>A commit or another revision in the checkout isn't a patch, and whatever was measured doesn't count.</summary>
    [Fact]
    [Trait("Category", "Unit")]
    public async Task WhatBreaksTheCheckout_IsNoPass()
    {
        await using var database = await Database.CreateAsync();
        var checkout = new UnwatchedCheckout { Status = WorkspaceIntegrityStatus.RevisionMismatch };
        var setup = new ModelTrialSetup(database, checkout);
        var agents = AgentTrial(database, checkout);

        var heardByModel = await RunAsync(setup.Trial, new ModelPatch { Attempt = new(1), TestCode = "x", TestMethodName = "New" });
        var heardByAgent = await RunAsync(
            agents, new AgentPatch { Attempt = new(1), Status = ToolRunStatus.Completed, ChangedFiles = ["tests/A.cs"] });

        Assert.Equal(heardByModel, heardByAgent);
        Assert.Equal((false, TestFailureKind.Infrastructure, "the details"), (heardByModel.Passed, heardByModel.FailureKind, heardByModel.Summary));
        var attempt = setup.Trial.Attempts[0];
        Assert.Equal(("RevisionMismatch", "workspace-integrity"), (attempt.WorkspaceIntegrityStatus, attempt.TestExecution!.FailureStage));
        Assert.Equal(TestClassification.ValidationFailed, attempt.TestExecution.Classification);
        Assert.False(agents.AnySucceeded);
        var saved = await database.Context.Attempts.AsNoTracking().SingleAsync(x => x.Kind == AttemptKind.Agent);
        Assert.Equal("the details", saved.ErrorMessage);
    }

    /// <summary><c>generate-tests</c> keeps the first patch that is good enough, and doesn't ask who wrote it.</summary>
    [Fact]
    [Trait("Category", "Unit")]
    public async Task GenerateTests_KeepsWhatIsGoodEnough_AndTakesTheRestBack()
    {
        var task = new AddTestsTask();
        var workspace = new Workspace();
        var trial = new GenerateTestsTrial(
            new ProjectContext(new ProjectModel()), new PassingMeasurement(), workspace, task,
            TestCandidate.In(Path.GetTempPath()), 44, new TestAcceptanceConfig(), true);

        var turnedDown = await RunAsync(trial, new ModelPatch { Attempt = new(1), TestCode = "x", Problem = DoesNotCompile });
        Assert.Equal((false, false), (turnedDown.Enough, trial.Kept));
        var kept = await RunAsync(trial, new AgentPatch { Attempt = new(2), Status = ToolRunStatus.Completed });

        Assert.Equal((true, true, 2), (kept.Enough, trial.Kept, trial.Attempts));
        Assert.Equal(["take back", "keep: Add generated test for Start"], workspace.Events);
    }

    private static async Task<PatchFeedback> RunAsync<TPatch>(IPatchTrial<TPatch> trial, TPatch patch) where TPatch : WrittenPatch
    {
        await trial.StartAsync(patch.Attempt, default);
        return await trial.TryAsync(patch, default);
    }

    private static AgentTrial AgentTrial(Database database, UnwatchedCheckout? checkout = null)
    {
        return new AgentTrial(
            new PassingMeasurement(), new ToolAttemptRepository(database.Context), checkout ?? new UnwatchedCheckout(),
            new AddTestsTask(), TestCandidate.In(Path.GetTempPath()),
            attempt => new ToolAttempt
            {
                ExperimentRunId = database.RunId, CandidateMethodId = database.CandidateId, AttemptNumber = attempt.Number,
                TargetedBaselineId = 44, ToolId = "codex"
            },
            _ => string.Empty,
            (_, _) => Task.CompletedTask);
    }

    private sealed class ModelTrialSetup
    {
        public ModelTrialSetup(Database database, UnwatchedCheckout? checkout = null, bool showScores = false)
        {
            Checkout = checkout ?? new UnwatchedCheckout();
            Trial = new ModelTrial(
                Measurement, new Before(), new GenerationAttemptRepository(database.Context),
                new AssertionStrengthAnalyzer(AssertionPatternCatalog.ForProject(new ProjectModel())), Checkout,
                new AddTestsTask(), TestCandidate.In(Path.GetTempPath()), database.RunId, 44, showScores,
                attempt => new GenerationAttempt
                {
                    CandidateMethodId = database.CandidateId, AttemptNumber = attempt.Number, StartedAt = DateTime.UtcNow
                });
        }

        public PassingMeasurement Measurement { get; } = new();
        public UnwatchedCheckout Checkout { get; }
        public ModelTrial Trial { get; }
    }

    private sealed class Before : IAttemptMetricComparisonService
    {
        public Task<AttemptMetricComparison> CompareAsync(
            int targetMemberId, int? baselineTestRunId, int? postTestRunId, CancellationToken cancellationToken = default)
        {
            return Task.FromResult(new AttemptMetricComparison(
                0.5, null, null, "MissingAfter", 40, null, null, "MissingAfter", "NotComparable"));
        }

        public Task<IReadOnlyList<TestOutcome>?> GetTestOutcomesAsync(
            int? testRunId, CancellationToken cancellationToken = default)
        {
            throw new NotSupportedException();
        }
    }

    private sealed class Workspace : IGenerationWorkspaceService
    {
        public List<string> Events { get; } = [];

        public Task EnsureWorkspaceReadyAsync(CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task KeepChangesAsync(CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task RestoreAsync(CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task RollbackChangesAsync(CancellationToken cancellationToken = default)
        {
            Events.Add("take back");
            return Task.CompletedTask;
        }

        public Task PersistAcceptedChangesAsync(string message, CancellationToken cancellationToken = default)
        {
            Events.Add($"keep: {message}");
            return Task.CompletedTask;
        }
    }

    private sealed class Database(SqliteConnection connection, TestMapDbContext context) : IAsyncDisposable
    {
        public TestMapDbContext Context { get; } = context;
        public int RunId { get; private init; }
        public int CandidateId { get; private init; }

        public static async Task<Database> CreateAsync()
        {
            var connection = new SqliteConnection(TestDatabase.WithoutParents);
            await connection.OpenAsync();
            var context = new TestMapDbContext(new DbContextOptionsBuilder<TestMapDbContext>().UseSqlite(connection).Options);
            await context.Database.EnsureCreatedAsync();
            var run = new ExperimentRunEntity
            {
                StartTime = DateTime.UtcNow, Task = "add-tests", CandidateSelectionStrategy = "Existing", Configuration = "{}",
                ResultsFilePath = string.Empty, Status = "Running"
            };
            context.ExperimentRuns.Add(run);
            await context.SaveChangesAsync();
            var candidate = new CandidateMethodEntity
            {
                ExperimentRunId = run.Id,
                CandidateInventory = new CandidateInventoryEntity
                {
                    SourceMemberId = 1, SourceMethodName = "Start", SourceMethodSignature = "void Start()"
                }
            };
            context.CandidateMethods.Add(candidate);
            await context.SaveChangesAsync();
            return new Database(connection, context) { RunId = run.Id, CandidateId = candidate.Id };
        }

        public async ValueTask DisposeAsync()
        {
            await Context.DisposeAsync();
            await connection.DisposeAsync();
        }
    }
}
