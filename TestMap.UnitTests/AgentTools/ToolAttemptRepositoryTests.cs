using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using TestMap.Models.AgentTools;
using TestMap.Models.Experiment;
using TestMap.Persistence.Ef;
using TestMap.Persistence.Ef.Entities.Experiment;
using TestMap.Persistence.Ef.Repositories.AgentTools;
using TestMap.Persistence.Ef.Mapping.AgentTools;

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
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        await using var db = await CreateDbAsync(connection);
        var repo = new ToolAttemptRepository(db);
        var (runId, candidateId) = await SeedExperimentGraphAsync(db);

        // Act
        var id = await repo.InsertAsync(MakeAttempt(runId, candidateId));

        // Assert
        Assert.True(id > 0);
        Assert.Equal(1, await db.ToolAttempts.CountAsync());
    }

    /// <summary>
    /// A saved attempt has the same field values when it is read back.
    /// </summary>
    [Fact]
    [Trait("Category", "Unit")]
    public async Task InsertAsync_RoundTripsDomainFields()
    {
        // Arrange
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        await using var db = await CreateDbAsync(connection);
        var repo = new ToolAttemptRepository(db);
        var (runId, candidateId) = await SeedExperimentGraphAsync(db);
        var attempt = MakeAttempt(runId, candidateId);
        attempt.ToolId = "codex";
        attempt.RunStatus = ToolRunStatus.Planned;

        var id = await repo.InsertAsync(attempt);

        // Act
        var retrieved = (await db.ToolAttempts.AsNoTracking().SingleAsync(x => x.Id == id)).ToDomain();

        // Assert
        Assert.NotNull(retrieved);
        Assert.Equal(id, retrieved!.Id);
        Assert.Equal("codex", retrieved.ToolId);
        Assert.Equal(ToolRunStatus.Planned, retrieved.RunStatus);
        Assert.Equal(candidateId, retrieved.CandidateMethodId);
    }

    [Fact]
    [Trait("Category", "Unit")]
    public async Task InsertAndRead_PreservesUsageClassificationAndDerivedTotal()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        await using var db = await CreateDbAsync(connection);
        var repo = new ToolAttemptRepository(db);
        var (runId, candidateId) = await SeedExperimentGraphAsync(db);
        var attempt = MakeAttempt(runId, candidateId);
        attempt.InputTokens = 400;
        attempt.OutputTokens = 100;
        attempt.UsageAvailable = true;
        attempt.UsageStatus = TokenUsageVocabulary.CompleteReported;
        attempt.UsageSource = "codex.events.jsonl";
        attempt.UsagePolicyVersion = TokenUsageVocabulary.PolicyV1;

        var id = await repo.InsertAsync(attempt);
        var restored = (await db.ToolAttempts.AsNoTracking().SingleAsync(x => x.Id == id)).ToDomain();

        Assert.NotNull(restored);
        Assert.Equal(TokenUsageVocabulary.CompleteReported, restored!.UsageStatus);
        Assert.Equal(TokenUsageVocabulary.PolicyV1, restored.UsagePolicyVersion);
        Assert.Equal(500, restored.TotalTokens);
        Assert.True(restored.UsageAvailable);
    }

    /// <summary>
    /// UpdateStatusAsync changes only the run_status column; other fields are unchanged.
    /// </summary>
    [Fact]
    [Trait("Category", "Unit")]
    public async Task UpdateStatusAsync_ChangesStatus_OtherFieldsUnchanged()
    {
        // Arrange
        await using var connection = new SqliteConnection("Data Source=:memory:");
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
        var updated = (await db.ToolAttempts.AsNoTracking().SingleAsync(x => x.Id == id)).ToDomain();
        Assert.Equal(ToolRunStatus.Running, updated!.RunStatus);
        Assert.Equal("codex", updated.ToolId); // unchanged
    }

    /// <summary>
    /// UpdateAsync persists all field changes and makes them visible via GetByIdAsync.
    /// </summary>
    [Fact]
    [Trait("Category", "Unit")]
    public async Task UpdateAsync_PersistsAllChanges()
    {
        // Arrange
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        await using var db = await CreateDbAsync(connection);
        var repo = new ToolAttemptRepository(db);
        var (runId, candidateId) = await SeedExperimentGraphAsync(db);
        var attempt = MakeAttempt(runId, candidateId);
        attempt.Id = await repo.InsertAsync(attempt);

        // Act
        attempt.RunStatus = ToolRunStatus.Completed;
        attempt.ChangedFilesCount = 5;
        attempt.ElapsedSeconds = 120.5;
        attempt.StdOutLogPath = "/attempt/codex.events.jsonl";
        attempt.StdErrLogPath = "/attempt/codex.stderr.log";
        attempt.JsonlLogPath = "/attempt/codex.events.jsonl";
        attempt.CompletedAt = DateTime.UtcNow;
        await repo.UpdateAsync(attempt);

        // Assert
        db.ChangeTracker.Clear();
        var updated = (await db.ToolAttempts.AsNoTracking().SingleAsync(x => x.Id == attempt.Id)).ToDomain();
        Assert.Equal(ToolRunStatus.Completed, updated!.RunStatus);
        Assert.Equal(5, updated.ChangedFilesCount);
        Assert.Equal(120.5, updated.ElapsedSeconds);
        Assert.Equal("/attempt/codex.events.jsonl", updated.StdOutLogPath);
        Assert.Equal("/attempt/codex.stderr.log", updated.StdErrLogPath);
        Assert.Equal("/attempt/codex.events.jsonl", updated.JsonlLogPath);
        Assert.NotNull(updated.CompletedAt);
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
