using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using TestMap.Models.Testing;
using TestMap.Persistence.Ef;
using TestMap.Persistence.Ef.Entities.Testing;
using TestMap.Persistence.Ef.Repositories.Testing;

namespace TestMap.UnitTests.Persistence;

/// <summary>
/// Tests for <see cref="TestResultRepository"/> using an in-memory SQLite database.
/// Covers insertion and the cross-join HasPassingTestsAsync query.
/// </summary>
public sealed class TestResultRepositoryTests
{
    /// <summary>
    /// InsertAsync persists all supplied results linked to the given test run ID.
    /// </summary>
    [Fact]
    [Trait("Category", "Unit")]
    public async Task InsertAsync_PersistsAllResults()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        await using var db = await CreateDbAsync(connection);
        var repo = new TestResultRepository(db);

        var runId = await InsertTestRunAsync(db, projectId: 1);
        var results = new[]
        {
            new TestResultModel { TestName = "Test_A", Outcome = "Passed", RunId = "r1" },
            new TestResultModel { TestName = "Test_B", Outcome = "Failed", RunId = "r1" }
        };
        await repo.InsertAsync(results, testRunId: runId);

        Assert.Equal(2, await db.TestResults.CountAsync());
        Assert.All(await db.TestResults.ToListAsync(), r => Assert.Equal(runId, r.TestRunId));
    }

    /// <summary>
    /// HasPassingTestsAsync returns false when no test runs exist for the project.
    /// </summary>
    [Fact]
    [Trait("Category", "Unit")]
    public async Task HasPassingTestsAsync_ReturnsFalse_WhenNoRunsExist()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        await using var db = await CreateDbAsync(connection);
        var repo = new TestResultRepository(db);

        var result = await repo.HasPassingTestsAsync(projectId: 1);

        Assert.False(result);
    }

    /// <summary>
    /// HasPassingTestsAsync returns false when runs exist but all results have a non-passing outcome.
    /// </summary>
    [Fact]
    [Trait("Category", "Unit")]
    public async Task HasPassingTestsAsync_ReturnsFalse_WhenAllResultsFailed()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        await using var db = await CreateDbAsync(connection);
        var repo = new TestResultRepository(db);
        var runId = await InsertTestRunAsync(db, projectId: 2);

        await repo.InsertAsync(
            [new TestResultModel { TestName = "BadTest", Outcome = "Failed" }],
            testRunId: runId);

        Assert.False(await repo.HasPassingTestsAsync(projectId: 2));
    }

    /// <summary>
    /// HasPassingTestsAsync returns true when at least one result has a "passed" outcome
    /// (case-insensitive) linked to a run belonging to the given project.
    /// </summary>
    [Fact]
    [Trait("Category", "Unit")]
    public async Task HasPassingTestsAsync_ReturnsTrue_WhenPassingResultExists()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        await using var db = await CreateDbAsync(connection);
        var repo = new TestResultRepository(db);
        var runId = await InsertTestRunAsync(db, projectId: 3);

        await repo.InsertAsync(
            [new TestResultModel { TestName = "GoodTest", Outcome = "Passed" }],
            testRunId: runId);

        Assert.True(await repo.HasPassingTestsAsync(projectId: 3));
    }

    // ─── Infrastructure ───────────────────────────────────────────────────────

    private static async Task<TestMapDbContext> CreateDbAsync(SqliteConnection connection)
    {
        var db = new TestMapDbContext(
            new DbContextOptionsBuilder<TestMapDbContext>().UseSqlite(connection).Options);
        await db.Database.EnsureCreatedAsync();
        return db;
    }

    private static async Task<int> InsertTestRunAsync(
        TestMapDbContext db,
        int projectId,
        DateTime? createdAt = null)
    {
        var entity = new TestRunEntity
        {
            ProjectId = projectId,
            RunId = $"run_{Guid.NewGuid():N}",
            RunDate = "2026-06-01",
            Success = true,
            Coverage = 0,
            LogPath = string.Empty,
            CreatedAt = createdAt ?? DateTime.UtcNow
        };
        db.TestRuns.Add(entity);
        await db.SaveChangesAsync();
        return entity.Id;
    }
}
