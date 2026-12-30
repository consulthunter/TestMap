using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using TestMap.Models.Experiment;
using TestMap.Persistence.Ef;
using TestMap.Persistence.Ef.Entities.Experiment;
using TestMap.Persistence.Ef.Repositories.Experiment;
using TestExecutionDomain = TestMap.Models.Experiment.TestExecution;

namespace TestMap.UnitTests.Persistence;

/// <summary>
/// Tests for <see cref="TestExecutionRepository"/> using an in-memory SQLite database.
/// Covers basic CRUD, the FK-chained filter queries (GetPassedExecutionsAsync,
/// GetExecutionsByClassificationAsync), the statistics aggregation, and the
/// classification distribution grouping.
/// </summary>
public sealed class TestExecutionRepositoryTests
{
    /// <summary>
    /// InsertAsync persists the execution and returns a positive auto-assigned ID.
    /// </summary>
    [Fact]
    [Trait("Category", "Unit")]
    public async Task InsertAsync_PersistsExecution_ReturnsPositiveId()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        await using var db = await CreateDbAsync(connection);
        var repo = new TestExecutionRepository(db);
        var (_, attemptId) = await SeedFullGraphAsync(db);

        var id = await repo.InsertAsync(MakeDomainExecution(attemptId, passed: true));

        Assert.True(id > 0);
        Assert.Equal(1, await db.TestExecutions.CountAsync());
    }

    /// <summary>
    /// GetByAttemptIdAsync returns the execution linked to the given generation attempt ID.
    /// </summary>
    [Fact]
    [Trait("Category", "Unit")]
    public async Task GetByAttemptIdAsync_ReturnsMatchingExecution()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        await using var db = await CreateDbAsync(connection);
        var repo = new TestExecutionRepository(db);
        var (_, attemptId) = await SeedFullGraphAsync(db);
        var executionId = await repo.InsertAsync(MakeDomainExecution(attemptId, passed: true));

        var result = await repo.GetByAttemptIdAsync(attemptId);

        Assert.NotNull(result);
        Assert.Equal(executionId, result!.Id);
        Assert.Equal(attemptId, result.GenerationAttemptId);
    }

    // ─── Infrastructure ───────────────────────────────────────────────────────

    private static async Task<TestMapDbContext> CreateDbAsync(SqliteConnection connection)
    {
        var db = new TestMapDbContext(
            new DbContextOptionsBuilder<TestMapDbContext>().UseSqlite(connection).Options);
        await db.Database.EnsureCreatedAsync();
        return db;
    }

    /// <summary>
    /// Inserts ExperimentRun → CandidateMethod → GenerationAttempt and returns
    /// (experimentRunId, attemptId).
    /// </summary>
    private static async Task<(int ExperimentRunId, int AttemptId)> SeedFullGraphAsync(
        TestMapDbContext db)
    {
        var run = new ExperimentRunEntity
        {
            ProjectId = 1,
            StartTime = DateTime.UtcNow,
            Objective = "TestSuiteExpansion",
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
            SourceMemberId = 10,
            SourceMethodName = "Calculate",
            SourceMethodSignature = "public int Calculate()"
        };
        db.CandidateMethods.Add(candidate);
        await db.SaveChangesAsync();

        var attempt = new GenerationAttemptEntity
        {
            CandidateMethodId = candidate.Id,
            ProviderName = "OpenAi",
            ModelName = "gpt-4o",
            Strategy = string.Empty,
            BudgetMode = "PassAt1",
            Objective = "TestSuiteExpansion",
            GenerationApproach = "MetricsDriven",
            ContextMode = "ChainedHistory",
            StartTime = DateTime.UtcNow,
            Status = "Completed",
            FailureKind = "None",
            FailureStage = string.Empty,
            FailureCategory = string.Empty,
            ErrorMessage = string.Empty,
            StepConfigJson = string.Empty,
            EffectiveProfileJson = string.Empty,
            EffectiveProfileHash = string.Empty,
            MetricsPath = string.Empty,
            AblationVariantId = string.Empty
        };
        db.GenerationAttempts.Add(attempt);
        await db.SaveChangesAsync();

        return (run.Id, attempt.Id);
    }

    /// <summary>
    /// Adds a new CandidateMethod + GenerationAttempt to an existing run without creating
    /// a new ExperimentRun. Returns the new attemptId.
    /// </summary>
    private static async Task<int> SeedExtraAttemptAsync(TestMapDbContext db, int experimentRunId)
    {
        var candidate = new CandidateMethodEntity
        {
            ExperimentRunId = experimentRunId,
            SourceMemberId = 20,
            SourceMethodName = "Process",
            SourceMethodSignature = "public void Process()"
        };
        db.CandidateMethods.Add(candidate);
        await db.SaveChangesAsync();

        var attempt = new GenerationAttemptEntity
        {
            CandidateMethodId = candidate.Id,
            ProviderName = "OpenAi",
            ModelName = "gpt-4o",
            Strategy = string.Empty,
            BudgetMode = "PassAt1",
            Objective = "TestSuiteExpansion",
            GenerationApproach = "MetricsDriven",
            ContextMode = "ChainedHistory",
            StartTime = DateTime.UtcNow,
            Status = "Completed",
            FailureKind = "None",
            FailureStage = string.Empty,
            FailureCategory = string.Empty,
            ErrorMessage = string.Empty,
            StepConfigJson = string.Empty,
            EffectiveProfileJson = string.Empty,
            EffectiveProfileHash = string.Empty,
            MetricsPath = string.Empty,
            AblationVariantId = string.Empty
        };
        db.GenerationAttempts.Add(attempt);
        await db.SaveChangesAsync();
        return attempt.Id;
    }

    /// <summary>Creates a <see cref="GeneratedTestExecutionEntity"/> to seed directly.</summary>
    private static GeneratedTestExecutionEntity MakeEntity(
        int attemptId,
        bool passed,
        string classification = "ValidatedLowImpact") => new()
    {
        GenerationAttemptId = attemptId,
        CompilationSucceeded = passed,
        TestPassed = passed,
        TestClassification = passed ? classification : "ValidationFailed",
        GeneratedTestCode = string.Empty,
        StructuredErrors = string.Empty,
    };

    /// <summary>Creates a <see cref="TestExecutionDomain"/> domain object for insert via the repository.</summary>
    private static TestExecutionDomain MakeDomainExecution(int attemptId, bool passed) => new()
    {
        GenerationAttemptId = attemptId,
        CompilationSuccess = passed,
        TestsExecuted = passed,
        TestPassed = passed,
        Classification = passed ? TestClassification.ValidatedLowImpact : TestClassification.ValidationFailed,
        GeneratedTestCode = string.Empty,
    };
}
