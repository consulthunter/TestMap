using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using TestMap.Models.AgentTools;
using TestMap.Models.Experiment;
using TestMap.Persistence.Ef;
using TestMap.Persistence.Ef.Entities.Experiment;
using TestMap.Persistence.Ef.Repositories.AgentTools;

namespace TestMap.UnitTests.AgentTools;

/// <summary>
/// Tests for <see cref="ToolAttemptRepository"/> using an in-memory SQLite database.
/// Covers insert, round-trip fidelity, status-only update, and scoped queries.
/// </summary>
public sealed class ToolAttemptRepositoryTests
{
    /// <summary>
    /// InsertAsync persists the attempt and returns a positive auto-assigned id.
    /// </summary>
    [Fact]
    [Trait("Category", "Unit")]
    public async Task InsertAsync_PersistsAttempt_ReturnsPositiveId()
    {
        // Arrange
        await using var connection = new SqliteConnection(TestDatabase.WithoutParents);
        await connection.OpenAsync();
        await using var db = await CreateDbAsync(connection);
        var repo = new ToolAttemptRepository(db);
        var (runId, candidateId) = await SeedExperimentGraphAsync(db);

        // Act
        var id = await repo.InsertAsync(MakeAttempt(runId, candidateId));

        // Assert
        Assert.True(id > 0);
        Assert.Equal(1, await db.Attempts.CountAsync());
    }

    [Fact]
    [Trait("Category", "Unit")]
    public async Task InsertAsync_SavesTheAttemptOfAnAgent()
    {
        await using var connection = new SqliteConnection(TestDatabase.WithoutParents);
        await connection.OpenAsync();
        await using var db = await CreateDbAsync(connection);
        var repo = new ToolAttemptRepository(db);
        var (runId, candidateId) = await SeedExperimentGraphAsync(db);
        var attempt = MakeAttempt(runId, candidateId);
        attempt.MatrixWorkItemId = 3;
        attempt.InputTokens = 400;
        attempt.OutputTokens = 100;
        attempt.UsageStatus = TokenUsageVocabulary.CompleteReported;
        attempt.UsageSource = "codex.events.jsonl";
        attempt.UsagePolicyVersion = TokenUsageVocabulary.PolicyV1;

        var id = await repo.InsertAsync(attempt);

        var saved = await db.Attempts.AsNoTracking().SingleAsync(x => x.Id == id);
        Assert.Equal(AttemptKind.Agent, saved.Kind);
        Assert.Equal(candidateId, saved.CandidateMethodId);
        Assert.Equal(3, saved.ExperimentMatrixWorkItemId);
        Assert.Equal("Planned", saved.Status);
        Assert.Equal(TokenUsageVocabulary.CompleteReported, saved.UsageStatus);
        Assert.Equal(TokenUsageVocabulary.PolicyV1, saved.UsagePolicyVersion);
        Assert.Equal(400, saved.InputTokens);
        Assert.Equal(100, saved.OutputTokens);
    }

    [Fact]
    [Trait("Category", "Unit")]
    public async Task AddStepsAsync_NumbersTheStepsInTheirOrder()
    {
        await using var connection = new SqliteConnection(TestDatabase.WithoutParents);
        await connection.OpenAsync();
        await using var db = await CreateDbAsync(connection);

        await new ToolAttemptRepository(db).AddStepsAsync(
            4, [new ToolStep("prompt", "Write a test.", null), new ToolStep("Bash", "dotnet test", "error", false)]);

        db.ChangeTracker.Clear();
        var steps = await db.AttemptSteps.OrderBy(x => x.StepOrder).ToListAsync();
        Assert.All(steps, x => Assert.Equal(4, x.AttemptId));
        Assert.Equal([(1, "prompt", true), (2, "Bash", false)],
            steps.Select(x => (x.StepOrder, x.StepName, x.Success)));
        Assert.Equal(["Write a test.", "dotnet test"], steps.Select(x => x.Prompt));
        Assert.Equal([null, "error"], steps.Select(x => x.Response));
        Assert.All(steps, x => Assert.Equal(TokenUsageVocabulary.Missing, x.UsageStatus));
    }

    /// <summary>
    /// UpdateStatusAsync changes only the run_status column; other fields are unchanged.
    /// </summary>
    [Fact]
    [Trait("Category", "Unit")]
    public async Task UpdateStatusAsync_ChangesStatus_OtherFieldsUnchanged()
    {
        // Arrange
        await using var connection = new SqliteConnection(TestDatabase.WithoutParents);
        await connection.OpenAsync();
        await using var db = await CreateDbAsync(connection);
        var repo = new ToolAttemptRepository(db);
        var (runId, candidateId) = await SeedExperimentGraphAsync(db);
        var attempt = MakeAttempt(runId, candidateId);
        attempt.ToolId = "codex";
        var id = await repo.InsertAsync(attempt);

        // Act
        await repo.UpdateStatusAsync(id, ToolRunStatus.Running);

        // Assert
        db.ChangeTracker.Clear();
        var updated = await db.Attempts.AsNoTracking().SingleAsync(x => x.Id == id);
        Assert.Equal("Running", updated.Status);
        Assert.Equal(2700, updated.TimeoutSeconds); // unchanged
    }

    /// <summary>
    /// UpdateAsync persists all field changes and makes them visible via GetByIdAsync.
    /// </summary>
    [Fact]
    [Trait("Category", "Unit")]
    public async Task UpdateAsync_PersistsAllChanges()
    {
        // Arrange
        await using var connection = new SqliteConnection(TestDatabase.WithoutParents);
        await connection.OpenAsync();
        await using var db = await CreateDbAsync(connection);
        var repo = new ToolAttemptRepository(db);
        var (runId, candidateId) = await SeedExperimentGraphAsync(db);
        var attempt = MakeAttempt(runId, candidateId);
        attempt.Id = await repo.InsertAsync(attempt);

        // Act
        attempt.RunStatus = ToolRunStatus.Completed;
        attempt.ChangedFilesCount = 5;
        attempt.GenerationDurationSeconds = 120.5;
        attempt.CompletedAt = DateTime.UtcNow;
        await repo.UpdateAsync(attempt);

        // Assert
        db.ChangeTracker.Clear();
        var updated = await db.Attempts.AsNoTracking().SingleAsync(x => x.Id == attempt.Id);
        Assert.Equal("Completed", updated.Status);
        Assert.Equal(5, updated.ChangedFilesCount);
        Assert.Equal(120.5, updated.GenerationSeconds);
        Assert.NotNull(updated.EndedAt);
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
    /// Seeds an ExperimentRunEntity and a CandidateMethodEntity linked to it.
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
            CandidateInventory = new CandidateInventoryEntity
            {
                SourceMemberId = 10,
                SourceMethodName = "Calculate",
                SourceMethodSignature = "public int Calculate()"
            }
        };
        db.CandidateMethods.Add(candidate);
        await db.SaveChangesAsync();

        return (run.Id, candidate.Id);
    }

    private static ToolAttempt MakeAttempt(
        int experimentRunId,
        int candidateMethodId,
        DateTime? startedAt = null) => new()
    {
        ExperimentRunId = experimentRunId,
        CandidateMethodId = candidateMethodId,
        ToolId = "codex",
        RunStatus = ToolRunStatus.Planned,
        StartedAt = startedAt ?? DateTime.UtcNow,
        TimeoutSeconds = 2700
    };
}
