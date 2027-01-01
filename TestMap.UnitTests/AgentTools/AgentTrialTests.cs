using System.Text.Json;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using TestMap.App;
using TestMap.Models.AgentTools;
using TestMap.Models;
using TestMap.Models.Configuration;
using TestMap.Models.Configuration.Experiment;
using TestMap.Models.Experiment;
using TestMap.Persistence.Ef;
using TestMap.Persistence.Ef.Entities.Experiment;
using TestMap.Persistence.Ef.Repositories.AgentTools;
using TestMap.Services.AgentTools;
using TestMap.Services.ModelCalls;
using TestMap.Services.Configuration;
using TestMap.Models.Configuration.Testing.Generation;
using TestMap.Services.Experiment.Execution;
using TestMap.Services.Tasks;
using TestMap.Services.TestGeneration.Patches;
using TestMap.UnitTests.TestGeneration.Patches;
using TestMap.Services.TestGeneration.TargetSelection;
using TestMap.UnitTests.Tasks;
using TestMap.Models.Targets;
using TestMap.Services.Targets;

namespace TestMap.UnitTests.AgentTools;

/// <summary>
/// What an experiment saves about the patch of an agent, from the run of the agent to the row in the database. The agent and
/// the measurement are stand-ins.
/// </summary>
public sealed class AgentTrialTests
{
    private static async Task<AgentTrial> RunAsync(
        TestMapDbContext db,
        IAgentToolRunner runner,
        int runId,
        int workItemId,
        int candidateId,
        ExperimentToolConfig? tool = null)
    {
        tool ??= new ExperimentToolConfig { Id = "codex" };
        var logs = Directory.CreateTempSubdirectory("testmap-agent-trial-");
        try
        {
            var candidate = TestCandidate.In(logs.FullName);
            var task = new AddTestsTask();
            var trial = new AgentTrial(
                new PassingMeasurement(),
                new ToolAttemptRepository(db),
                new UnwatchedCheckout(),
                task,
                candidate,
                attempt => new ToolAttempt
                {
                    ExperimentRunId = runId, MatrixWorkItemId = workItemId, CandidateMethodId = candidateId,
                    AttemptNumber = attempt.Number, TargetedBaselineId = 44, ToolId = tool.Id,
                    RunStatus = ToolRunStatus.Running
                },
                attempt => Path.Combine(logs.FullName, $"{attempt.Id}"),
                (_, _) => Task.CompletedTask);
            var writer = new AgentPatchWriter(
                runner,
                new AgentToolEnvironmentResolver(),
                new AgentPatchOptions
                {
                    Tool = tool, Providers = TestCandidate.Providers(), Generation = new GenerationConfig(),
                    WorkspacePath = logs.FullName
                });
            await writer.WriteAsync(new PatchTask(task.Name, candidate, candidate.Method, task.MayChange), trial);
            return trial;
        }
        finally
        {
            logs.Delete(true);
        }
    }

    private static async Task<TestMapDbContext> CreateDbAsync(SqliteConnection connection)
    {
        var db = new TestMapDbContext(
            new DbContextOptionsBuilder<TestMapDbContext>().UseSqlite(connection).Options);
        await db.Database.EnsureCreatedAsync();
        return db;
    }

    private static async Task<(int RunId, int WorkItemId, int CandidateId)> SeedGraphAsync(
        TestMapDbContext db)
    {
        var run = new ExperimentRunEntity
        {
            StartTime = DateTime.UtcNow,
            Task = "add-tests",
            CandidateSelectionStrategy = "Existing",
            Configuration = "{}",
            ResultsFilePath = string.Empty,
            Status = "Running"
        };
        db.ExperimentRuns.Add(run);
        await db.SaveChangesAsync();

        var candidate = new CandidateMethodEntity
        {
            ExperimentRunId = run.Id,
            CandidateInventory = new CandidateInventoryEntity
            {
                SourceMemberId = 1,
                SourceMethodName = "Foo",
                SourceMethodSignature = "public void Foo()"
            }
        };
        db.CandidateMethods.Add(candidate);
        await db.SaveChangesAsync();

        var workItem = new ExperimentMatrixWorkItemEntity
        {
            ExperimentRunId = run.Id,
            CandidateMethodId = candidate.Id,
            MemberId = 1,
            StableKey = "key",
            Status = "Pending",
            CreatedAt = DateTime.UtcNow
        };
        db.ExperimentMatrixWorkItems.Add(workItem);
        await db.SaveChangesAsync();

        return (run.Id, workItem.Id, candidate.Id);
    }

    /// <summary>
    /// ExecuteAsync with a successful mock run (changed files) persists a Completed attempt
    /// and returns Success = true.
    /// </summary>
    [Fact]
    [Trait("Category", "Unit")]
    public async Task SuccessfulRunWithChanges_PersistsCompletedAttempt()
    {
        // Arrange
        await using var connection = new SqliteConnection(TestDatabase.WithoutParents);
        await connection.OpenAsync();
        await using var db = await CreateDbAsync(connection);
        var (runId, workItemId, candidateId) = await SeedGraphAsync(db);

        var runner = new TestAgentToolRunner
        {
            ChangedFiles = ["SomeTests.cs"],
            PatchDiff = "diff content"
        };

        // Act
        var result = await RunAsync(db, runner, runId, workItemId, candidateId);

        // Assert
        Assert.True(result.AnySucceeded);
        db.ChangeTracker.Clear();
        var attempt = await db.Attempts.SingleAsync();
        Assert.Equal(ToolRunStatus.Completed.ToString(), attempt.Status);
        Assert.Equal(44, attempt.BaselineTestRunId);
        Assert.Equal(1, attempt.ChangedFilesCount);
        Assert.Equal(1, attempt.TestFilesChanged);
        Assert.True(attempt.Passed);
        Assert.Equal(ToolObservedOutcome.ValidatedEvidencePositive.ToString(), attempt.Outcome);
    }

    /// <summary>
    /// ExecuteAsync with a run that produces no changed files persists a CompletedNoChange attempt.
    /// </summary>
    [Fact]
    [Trait("Category", "Unit")]
    public async Task NoChangedFiles_PersistsCompletedNoChangeAttempt()
    {
        // Arrange
        await using var connection = new SqliteConnection(TestDatabase.WithoutParents);
        await connection.OpenAsync();
        await using var db = await CreateDbAsync(connection);
        var (runId, workItemId, candidateId) = await SeedGraphAsync(db);

        var runner = new TestAgentToolRunner { ChangedFiles = [] };

        // Act
        var result = await RunAsync(db, runner, runId, workItemId, candidateId);

        // Assert
        Assert.True(result.AnySucceeded);
        db.ChangeTracker.Clear();
        var attempt = await db.Attempts.SingleAsync();
        Assert.Equal(ToolRunStatus.CompletedNoChange.ToString(), attempt.Status);
        Assert.Equal(ToolObservedOutcome.NoChange.ToString(), attempt.Outcome);
    }

    [Fact]
    [Trait("Category", "Unit")]
    public async Task OnlyAgentMetadataChanged_PersistsCompletedNoChangeAttempt()
    {
        await using var connection = new SqliteConnection(TestDatabase.WithoutParents);
        await connection.OpenAsync();
        await using var db = await CreateDbAsync(connection);
        var (runId, workItemId, candidateId) = await SeedGraphAsync(db);

        var runner = new TestAgentToolRunner
        {
            ChangedFiles =
            [
                ".testmap/prompt.md",
                ".testmap/task-card.json",
                ".codex/session.json"
            ]
        };

        var result = await RunAsync(db, runner, runId, workItemId, candidateId);

        Assert.True(result.AnySucceeded);
        db.ChangeTracker.Clear();
        var attempt = await db.Attempts.SingleAsync();
        Assert.Equal(ToolRunStatus.CompletedNoChange.ToString(), attempt.Status);
        Assert.Equal(0, attempt.ChangedFilesCount);
        Assert.Equal(0, attempt.TestFilesChanged);
        Assert.Equal(0, attempt.ProductionFilesChanged);
        Assert.Equal(ToolObservedOutcome.NoChange.ToString(), attempt.Outcome);
    }

    [Fact]
    [Trait("Category", "Unit")]
    public async Task MixedRepositoryAndMetadataChanges_CountsOnlyRepositoryFiles()
    {
        await using var connection = new SqliteConnection(TestDatabase.WithoutParents);
        await connection.OpenAsync();
        await using var db = await CreateDbAsync(connection);
        var (runId, workItemId, candidateId) = await SeedGraphAsync(db);

        var runner = new TestAgentToolRunner
        {
            ChangedFiles =
            [
                ".testmap/evidence-summary.md",
                ".claude/settings.local.json",
                "Tests/AddedTests.cs"
            ]
        };

        var result = await RunAsync(db, runner, runId, workItemId, candidateId);

        Assert.True(result.AnySucceeded);
        db.ChangeTracker.Clear();
        var attempt = await db.Attempts.SingleAsync();
        Assert.Equal(ToolRunStatus.Completed.ToString(), attempt.Status);
        Assert.Equal(1, attempt.ChangedFilesCount);
        Assert.Equal(1, attempt.TestFilesChanged);
        Assert.Equal(0, attempt.ProductionFilesChanged);
    }

    /// <summary>
    /// ExecuteAsync when the runner throws persists a ToolCrashed attempt and returns
    /// Success = false with the error message.
    /// </summary>
    [Fact]
    [Trait("Category", "Unit")]
    public async Task RunnerThrows_PersistsToolCrashedAttempt()
    {
        // Arrange
        await using var connection = new SqliteConnection(TestDatabase.WithoutParents);
        await connection.OpenAsync();
        await using var db = await CreateDbAsync(connection);
        var (runId, workItemId, candidateId) = await SeedGraphAsync(db);

        var runner = new ThrowingTestRunner("Docker daemon not reachable");

        // Act
        var result = await RunAsync(db, runner, runId, workItemId, candidateId);

        // Assert
        Assert.False(result.AnySucceeded);
        Assert.Contains("Docker daemon", result.LastError);
        db.ChangeTracker.Clear();
        var attempt = await db.Attempts.SingleAsync();
        Assert.Equal(ToolRunStatus.ToolCrashed.ToString(), attempt.Status);
        Assert.Contains("Docker daemon", attempt.ErrorMessage);
    }

    /// <summary>
    /// ExecuteAsync with a timed-out runner result persists a TimedOut attempt.
    /// </summary>
    [Fact]
    [Trait("Category", "Unit")]
    public async Task Timeout_PersistsTimedOutAttempt()
    {
        // Arrange
        await using var connection = new SqliteConnection(TestDatabase.WithoutParents);
        await connection.OpenAsync();
        await using var db = await CreateDbAsync(connection);
        var (runId, workItemId, candidateId) = await SeedGraphAsync(db);

        var runner = new TestAgentToolRunner { TimedOut = true };

        // Act
        var result = await RunAsync(db, runner, runId, workItemId, candidateId);

        // Assert
        db.ChangeTracker.Clear();
        var attempt = await db.Attempts.SingleAsync();
        Assert.Equal(ToolRunStatus.TimedOut.ToString(), attempt.Status);
        Assert.Equal(124, attempt.ExitCode);
        Assert.Null(attempt.Compiled);
        Assert.Null(attempt.Passed);
        Assert.Equal(ToolObservedOutcome.TimedOut.ToString(), attempt.Outcome);
        Assert.False(result.AnySucceeded);
    }

    [Fact]
    [Trait("Category", "Unit")]
    public async Task NonZeroExit_PersistsToolCrashedAttempt()
    {
        // Arrange
        await using var connection = new SqliteConnection(TestDatabase.WithoutParents);
        await connection.OpenAsync();
        await using var db = await CreateDbAsync(connection);
        var (runId, workItemId, candidateId) = await SeedGraphAsync(db);

        var runner = new TestAgentToolRunner { ExitCode = 2, ChangedFiles = ["SomeTests.cs"] };

        // Act
        var result = await RunAsync(db, runner, runId, workItemId, candidateId);

        // Assert
        Assert.False(result.AnySucceeded);
        db.ChangeTracker.Clear();
        var attempt = await db.Attempts.SingleAsync();
        Assert.Equal(ToolRunStatus.ToolCrashed.ToString(), attempt.Status);
        Assert.Null(attempt.Compiled);
        Assert.Null(attempt.Passed);
        Assert.Equal(ToolObservedOutcome.ToolFailed.ToString(), attempt.Outcome);
        Assert.Equal(1, attempt.ChangedFilesCount);
    }

    [Fact]
    [Trait("Category", "Unit")]
    public async Task UsageJsonl_PersistsTokenUsage()
    {
        await using var connection = new SqliteConnection(TestDatabase.WithoutParents);
        await connection.OpenAsync();
        await using var db = await CreateDbAsync(connection);
        var (runId, workItemId, candidateId) = await SeedGraphAsync(db);

        var runner = new TestAgentToolRunner
        {
            ChangedFiles = ["SomeTests.cs"],
            JsonlFileName = "codex.events.jsonl",
            JsonlContent = "{\"type\":\"item.completed\",\"item\":{\"type\":\"agent_message\",\"text\":\"Done.\"}}\n" +
                           "{\"type\":\"turn.completed\",\"usage\":{\"input_tokens\":100,\"cached_input_tokens\":80,\"output_tokens\":25}}"
        };

        var result = await RunAsync(db, runner, runId, workItemId, candidateId);

        Assert.True(result.AnySucceeded);
        db.ChangeTracker.Clear();
        var attempt = await db.Attempts.SingleAsync();
        Assert.Equal(TokenUsageVocabulary.CompleteReported, attempt.UsageStatus);
        Assert.Equal(TokenUsageVocabulary.Policy, attempt.UsagePolicyVersion);
        Assert.Equal("codex.events.jsonl:turn.completed", attempt.UsageSource);
        Assert.Equal(100, attempt.InputTokens);
        Assert.Equal(25, attempt.OutputTokens);
        Assert.Equal("test-image", attempt.ImageName);
        Assert.Null(attempt.ReportedModel);
        var steps = await db.AttemptSteps.Where(x => x.AttemptId == attempt.Id).OrderBy(x => x.StepOrder).ToListAsync();
        Assert.Equal(["prompt", "message"], steps.Select(x => x.StepName));
        Assert.StartsWith("You are running inside a TestMap agentic", steps[0].Prompt);
        Assert.Equal("Done.", steps[1].Response);
        Assert.All(steps, x => Assert.Null(x.StartedAt));
    }

    /// <summary>What the agent says about itself doesn't matter when its calls were counted, also when that gave no sum.</summary>
    [Theory]
    [Trait("Category", "Unit")]
    [InlineData(true, TokenUsageVocabulary.CompleteReported)]
    [InlineData(false, TokenUsageVocabulary.Missing)]
    public async Task CountedCalls_ComeBeforeTheAgentsOwnNumbers(bool everyAnswerSaidIt, string status)
    {
        await using var connection = new SqliteConnection(TestDatabase.WithoutParents);
        await connection.OpenAsync();
        await using var db = await CreateDbAsync(connection);
        var (runId, workItemId, candidateId) = await SeedGraphAsync(db);
        var runner = new TestAgentToolRunner
        {
            ChangedFiles = ["SomeTests.cs"],
            JsonlFileName = "codex.events.jsonl",
            JsonlContent = "{\"type\":\"turn.completed\",\"usage\":{\"input_tokens\":100,\"output_tokens\":25}}",
            ModelAnswers = 3,
            Usage = everyAnswerSaidIt ? new ModelUsage(900, 70) : null
        };

        await RunAsync(db, runner, runId, workItemId, candidateId);

        db.ChangeTracker.Clear();
        var attempt = await db.Attempts.SingleAsync();
        Assert.Equal(
            (status, everyAnswerSaidIt ? 900 : null, everyAnswerSaidIt ? 70 : null,
                everyAnswerSaidIt ? TokenUsageVocabulary.ModelAnswers : null),
            (attempt.UsageStatus, attempt.InputTokens, attempt.OutputTokens,
                string.IsNullOrEmpty(attempt.UsageSource) ? null : attempt.UsageSource));
    }

    [Fact]
    [Trait("Category", "Unit")]
    public async Task PartialUsage_PreservesComponentWithoutAvailability()
    {
        await using var connection = new SqliteConnection(TestDatabase.WithoutParents);
        await connection.OpenAsync();
        await using var db = await CreateDbAsync(connection);
        var (runId, workItemId, candidateId) = await SeedGraphAsync(db);
        var runner = new TestAgentToolRunner
        {
            ChangedFiles = ["SomeTests.cs"],
            JsonlFileName = "codex.events.jsonl",
            JsonlContent = "{\"type\":\"turn.completed\",\"usage\":{\"input_tokens\":100}}"
        };

        var result = await RunAsync(db, runner, runId, workItemId, candidateId);

        Assert.True(result.AnySucceeded);
        db.ChangeTracker.Clear();
        var attempt = await db.Attempts.SingleAsync();
        Assert.Equal(TokenUsageVocabulary.Partial, attempt.UsageStatus);
        Assert.Equal(100, attempt.InputTokens);
        Assert.Null(attempt.OutputTokens);
    }

    [Fact]
    [Trait("Category", "Unit")]
    public async Task MalformedJsonl_HasNoUsage()
    {
        await using var connection = new SqliteConnection(TestDatabase.WithoutParents);
        await connection.OpenAsync();
        await using var db = await CreateDbAsync(connection);
        var (runId, workItemId, candidateId) = await SeedGraphAsync(db);

        var runner = new TestAgentToolRunner
        {
            ChangedFiles = ["SomeTests.cs"],
            JsonlFileName = "openhands.events.jsonl",
            JsonlContent = "OpenHands plain text banner\nstill not json\n"
        };

        var result = await RunAsync(db, runner, runId, workItemId, candidateId, new ExperimentToolConfig { Id = "openhands" });

        Assert.True(result.AnySucceeded);
        db.ChangeTracker.Clear();
        var attempt = await db.Attempts.SingleAsync();
        Assert.Equal(TokenUsageVocabulary.Missing, attempt.UsageStatus);
        Assert.Null(attempt.InputTokens);
    }

    // ─── Test helpers ─────────────────────────────────────────────────────────

    private sealed class TestAgentToolRunner : IAgentToolRunner
    {
        public bool TimedOut { get; init; }
        public int ExitCode { get; init; }
        public IReadOnlyList<string> ChangedFiles { get; init; } = [];
        public string PatchDiff { get; init; } = string.Empty;
        public string JsonlFileName { get; init; } = string.Empty;
        public string JsonlContent { get; init; } = string.Empty;
        public int? ModelAnswers { get; init; }
        public ModelUsage? Usage { get; init; }

        public Task<string> FindWorkspaceFolderAsync(ExperimentToolConfig tool, CancellationToken ct) => Task.FromResult("/repository");

        public Task<ToolAvailabilityResult> CheckAvailabilityAsync(
            ExperimentToolConfig tool, CancellationToken ct) =>
            Task.FromResult(new ToolAvailabilityResult { ToolId = tool.Id, IsAvailable = true });

        public Task<ToolRunPreparationResult> PrepareAsync(ToolRunRequest request, CancellationToken ct) =>
            Task.FromResult(new ToolRunPreparationResult { Success = true, ImageName = "test-image" });

        public async Task<ToolRunResult> RunAsync(ToolRunRequest request, CancellationToken ct)
        {
            if (!string.IsNullOrWhiteSpace(JsonlFileName))
            {
                Directory.CreateDirectory(request.ArtifactPath);
                await File.WriteAllTextAsync(
                    Path.Combine(request.ArtifactPath, JsonlFileName),
                    JsonlContent,
                    ct);
            }

            return new ToolRunResult
            {
                ExitCode = TimedOut ? 124 : ExitCode,
                Elapsed = TimeSpan.FromSeconds(5),
                TimedOut = TimedOut,
                ToolVersion = "test-runner",
                ModelAnswers = ModelAnswers,
                Usage = Usage
            };
        }

        public Task<ToolRunCollectionResult> CollectAsync(ToolRunRequest request, CancellationToken ct) =>
            Task.FromResult(new ToolRunCollectionResult
            {
                PatchDiff = PatchDiff,
                ChangedFiles = ChangedFiles,
                GitStatusBefore = "nothing to commit",
                GitStatusAfter = ChangedFiles.Count > 0 ? "M some/file.cs" : "nothing to commit"
            });
    }

    /// <summary>Runner that throws on RunAsync to exercise the crash path.</summary>
    private sealed class ThrowingTestRunner : IAgentToolRunner
    {
        private readonly string _message;
        public ThrowingTestRunner(string message) => _message = message;

        public Task<string> FindWorkspaceFolderAsync(ExperimentToolConfig tool, CancellationToken ct) => Task.FromResult("/repository");

        public Task<ToolAvailabilityResult> CheckAvailabilityAsync(
            ExperimentToolConfig tool, CancellationToken ct) =>
            Task.FromResult(new ToolAvailabilityResult { ToolId = tool.Id, IsAvailable = true });

        public Task<ToolRunPreparationResult> PrepareAsync(ToolRunRequest request, CancellationToken ct) =>
            Task.FromResult(new ToolRunPreparationResult { Success = true });

        public Task<ToolRunResult> RunAsync(ToolRunRequest request, CancellationToken ct) =>
            throw new InvalidOperationException(_message);

        public Task<ToolRunCollectionResult> CollectAsync(ToolRunRequest request, CancellationToken ct) =>
            Task.FromResult(new ToolRunCollectionResult());
    }
}
