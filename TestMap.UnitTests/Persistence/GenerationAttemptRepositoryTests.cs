using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using TestMap.Models.Configuration.AiProviders;
using TestMap.Models.Configuration.Testing.Generation;
using TestMap.Models.Experiment;
using TestMap.Persistence.Ef;
using TestMap.Persistence.Ef.Entities.Experiment;
using TestMap.Persistence.Ef.Repositories.Experiment;
using TestMap.Persistence.Ef.Mapping.Experiment;

namespace TestMap.UnitTests.Persistence;

/// <summary>
/// Tests for <see cref="GenerationAttemptRepository"/> using an in-memory SQLite database.
/// Covers insert, candidate-scoped queries, the successful-attempts filter (TestPassed),
/// provider success counts, and the update lifecycle.
/// </summary>
public sealed class GenerationAttemptRepositoryTests
{
    /// <summary>
    /// InsertAsync persists the attempt and returns a positive auto-assigned ID.
    /// </summary>
    [Fact]
    [Trait("Category", "Unit")]
    public async Task InsertAsync_PersistsAttempt_ReturnsPositiveId()
    {
        await using var connection = new SqliteConnection(TestDatabase.WithoutParents);
        await connection.OpenAsync();
        await using var db = await CreateDbAsync(connection);
        var repo = new GenerationAttemptRepository(db);
        var (_, candidateMethodId) = await SeedExperimentGraphAsync(db);

        var id = await repo.InsertAsync(MakeAttempt(candidateMethodId: candidateMethodId));

        Assert.True(id > 0);
        Assert.Equal(1, await db.GenerationAttempts.CountAsync());
    }

    /// <summary>
    /// GetByCandidateMethodIdAsync returns attempts for the given method ordered by
    /// StartTime ascending. One that stopped halfway has a row, but doesn't count.
    /// </summary>
    [Fact]
    [Trait("Category", "Unit")]
    public async Task GetByCandidateMethodIdAsync_ReturnsAttemptsOrderedByStartTime()
    {
        await using var connection = new SqliteConnection(TestDatabase.WithoutParents);
        await connection.OpenAsync();
        await using var db = await CreateDbAsync(connection);
        var repo = new GenerationAttemptRepository(db);
        var (_, candidateMethodId) = await SeedExperimentGraphAsync(db);
        var (_, otherMethodId) = await SeedExperimentGraphAsync(db);

        await repo.InsertAsync(MakeAttempt(candidateMethodId: candidateMethodId,
            startedAt: new DateTime(2026, 6, 1, 12, 0, 0, DateTimeKind.Utc)));
        await repo.InsertAsync(MakeAttempt(candidateMethodId: candidateMethodId,
            startedAt: new DateTime(2026, 6, 1, 8, 0, 0, DateTimeKind.Utc)));
        await repo.InsertAsync(MakeAttempt(candidateMethodId: otherMethodId));
        var stopped = MakeAttempt(candidateMethodId: candidateMethodId);
        stopped.CompletedAt = null;
        await repo.InsertAsync(stopped);

        var attempts = await repo.GetByCandidateMethodIdAsync(candidateMethodId: candidateMethodId);

        Assert.Equal(2, attempts.Count);
        Assert.True(attempts[0].StartedAt <= attempts[1].StartedAt);
    }

    /// <summary>
    /// UpdateAsync patches the tracked entity so subsequent reads reflect the new values.
    /// </summary>
    [Fact]
    [Trait("Category", "Unit")]
    public async Task UpdateAsync_ModifiesExistingAttempt()
    {
        await using var connection = new SqliteConnection(TestDatabase.WithoutParents);
        await connection.OpenAsync();
        await using var db = await CreateDbAsync(connection);
        var repo = new GenerationAttemptRepository(db);
        var (_, candidateMethodId) = await SeedExperimentGraphAsync(db);
        var attempt = MakeAttempt(candidateMethodId: candidateMethodId);
        attempt.Id = await repo.InsertAsync(attempt);

        attempt.Status = "Completed";
        attempt.TotalTokensUsed = 1234;
        attempt.ModifiedFilePath = "/repo/tests/WidgetTests.cs";
        attempt.ModifiedFileContents = "public class WidgetTests { }";
        attempt.CompletedAt = DateTime.UtcNow;
        await repo.UpdateAsync(attempt);

        var updated = (await db.GenerationAttempts.AsNoTracking().SingleAsync(x => x.Id == attempt.Id)).ToDomain();
        Assert.NotNull(updated);
        Assert.Equal("Completed", updated!.Status);
        Assert.Equal(1234, updated.TotalTokensUsed);
        Assert.Equal("/repo/tests/WidgetTests.cs", updated.ModifiedFilePath);
        Assert.Equal("public class WidgetTests { }", updated.ModifiedFileContents);
    }

    [Fact]
    [Trait("Category", "Unit")]
    public async Task InsertAndRead_PreservesCompleteTokenUsage()
    {
        await using var connection = new SqliteConnection(TestDatabase.WithoutParents);
        await connection.OpenAsync();
        await using var db = await CreateDbAsync(connection);
        var repo = new GenerationAttemptRepository(db);
        var (_, candidateMethodId) = await SeedExperimentGraphAsync(db);
        var attempt = MakeAttempt(candidateMethodId: candidateMethodId);
        attempt.InputTokens = 200;
        attempt.OutputTokens = 50;
        attempt.TotalTokensUsed = 250;
        attempt.UsageStatus = TokenUsageVocabulary.CompleteEstimated;
        attempt.UsageSource = TokenUsageVocabulary.Cl100kLocalEstimate;
        attempt.UsagePolicyVersion = TokenUsageVocabulary.PolicyV1;

        var id = await repo.InsertAsync(attempt);
        var restored = (await db.GenerationAttempts.AsNoTracking().SingleAsync(x => x.Id == id)).ToDomain();

        Assert.NotNull(restored);
        Assert.Equal(200, restored!.InputTokens);
        Assert.Equal(50, restored.OutputTokens);
        Assert.Equal(250, restored.TotalTokensUsed);
        Assert.Equal(TokenUsageVocabulary.CompleteEstimated, restored.UsageStatus);
        Assert.Equal(TokenUsageVocabulary.PolicyV1, restored.UsagePolicyVersion);
    }

    // ─── Infrastructure ───────────────────────────────────────────────────────

    private static async Task<TestMapDbContext> CreateDbAsync(SqliteConnection connection)
    {
        var db = new TestMapDbContext(
            new DbContextOptionsBuilder<TestMapDbContext>().UseSqlite(connection).Options);
        await db.Database.EnsureCreatedAsync();
        return db;
    }

    /// <summary>Creates a context on an already-initialised connection without running EnsureCreated.</summary>
    private static TestMapDbContext CreateDbContextOnly(SqliteConnection connection) =>
        new(new DbContextOptionsBuilder<TestMapDbContext>().UseSqlite(connection).Options);

    /// <summary>
    /// Creates an ExperimentRunEntity and a CandidateMethodEntity linked to it.
    /// Returns (experimentRunId, candidateMethodId).
    /// </summary>
    private static async Task<(int ExperimentRunId, int CandidateMethodId)> SeedExperimentGraphAsync(
        TestMapDbContext db)
    {
        var run = new ExperimentRunEntity
        {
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

        return (run.Id, candidate.Id);
    }

    private static async Task SeedPassedAttemptAsync(
        TestMapDbContext db,
        GenerationAttemptRepository repo,
        int candidateMethodId,
        AiProvider provider)
    {
        var attempt = MakeAttempt(candidateMethodId: candidateMethodId, provider: provider);
        var attemptId = await repo.InsertAsync(attempt);
        db.TestExecutions.Add(MakeExecution(attemptId, testPassed: true));
        await db.SaveChangesAsync();
    }

    private static GeneratedTestExecutionEntity MakeExecution(int attemptId, bool testPassed) => new()
    {
        GenerationAttemptId = attemptId,
        // CompilationSucceeded must be true for the ToDomain mapping to set TestPassed = true.
        // The domain mapping computes: TestPassed = CompilationSucceeded && InferTestsExecuted && entity.TestPassed
        CompilationSucceeded = testPassed,
        TestPassed = testPassed,
        TestClassification = testPassed ? "ValidatedLowImpact" : "ValidationFailed",
        GeneratedTestCode = string.Empty,
        StructuredErrors = string.Empty,
    };

    private static GenerationAttempt MakeAttempt(
        int candidateMethodId = 1,
        AiProvider provider = AiProvider.OpenAi,
        DateTime? startedAt = null) => new()
    {
        CandidateMethodId = candidateMethodId,
        Provider = provider,
        ModelName = "gpt-4o",
        BudgetMode = GenerationBudgetMode.PassAt1,
        Objective = TestGenerationObjective.TestSuiteExpansion,
        GenerationApproach = TestGenerationApproach.MetricsDriven,
        ContextMode = GenerationContextMode.ChainedHistory,
        StartedAt = startedAt ?? DateTime.UtcNow,
        CompletedAt = DateTime.UtcNow,
        AttemptNumber = 1,
        Status = "Running"
    };
}
