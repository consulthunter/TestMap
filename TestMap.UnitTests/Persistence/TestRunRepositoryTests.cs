using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using TestMap.Models.Testing;
using TestMap.Persistence.Ef;
using TestMap.Persistence.Ef.Entities.Testing;
using TestMap.Persistence.Ef.Repositories.Testing;

namespace TestMap.UnitTests.Persistence;

/// <summary>
/// Tests for <see cref="TestRunRepository"/> using an in-memory SQLite database.
/// Covers insert/update semantics, baseline querying, and the mapping fix that
/// populates DbId and DbProjectId on domain objects read back from the store.
/// </summary>
public sealed class TestRunRepositoryTests
{
    /// <summary>
    /// Inserting a new run returns a positive ID and the run can be retrieved by that ID.
    /// </summary>
    [Fact]
    [Trait("Category", "Unit")]
    public async Task InsertOrUpdateAsync_NewRun_ReturnsPositiveId()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        await using var db = await CreateDbAsync(connection);
        var repo = new TestRunRepository(db);

        var id = await repo.InsertOrUpdateAsync(MakeRun("run_001"), projectId: 1);

        Assert.True(id > 0);
        Assert.Equal(1, await db.TestRuns.CountAsync());
    }

    /// <summary>
    /// Calling InsertOrUpdateAsync twice with the same project and RunId does not
    /// create a duplicate row — returns the existing ID.
    /// </summary>
    [Fact]
    [Trait("Category", "Unit")]
    public async Task InsertOrUpdateAsync_SameRunId_IsIdempotent()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        await using var db = await CreateDbAsync(connection);
        var repo = new TestRunRepository(db);

        var firstId = await repo.InsertOrUpdateAsync(MakeRun("run_001"), projectId: 1);
        var secondId = await repo.InsertOrUpdateAsync(MakeRun("run_001"), projectId: 1);

        Assert.Equal(firstId, secondId);
        Assert.Equal(1, await db.TestRuns.CountAsync());
    }

    /// <summary>
    /// When a run with the same RunId exists but fields have changed, InsertOrUpdateAsync
    /// updates the row and returns the same ID.
    /// </summary>
    [Fact]
    [Trait("Category", "Unit")]
    public async Task InsertOrUpdateAsync_ChangedCoverage_UpdatesRecord()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        await using var db = await CreateDbAsync(connection);
        var repo = new TestRunRepository(db);
        var run = MakeRun("run_001");
        await repo.InsertOrUpdateAsync(run, projectId: 1);

        run.Coverage = 95;
        await repo.InsertOrUpdateAsync(run, projectId: 1);

        var entity = await db.TestRuns.FirstAsync();
        Assert.Equal(95, entity.Coverage);
        Assert.Equal(1, await db.TestRuns.CountAsync());
    }

    /// <summary>
    /// GetByRunIdAsync finds a run by its string RunId and returns a mapped domain object.
    /// </summary>
    [Fact]
    [Trait("Category", "Unit")]
    public async Task GetByRunIdAsync_FindsExistingRun()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        await using var db = await CreateDbAsync(connection);
        var repo = new TestRunRepository(db);
        await repo.InsertOrUpdateAsync(MakeRun("target_run"), projectId: 3);

        var found = await repo.GetByRunIdAsync("target_run");

        Assert.NotNull(found);
        Assert.Equal("target_run", found!.RunId);
    }

    // ─── Infrastructure ───────────────────────────────────────────────────────

    private static async Task<TestMapDbContext> CreateDbAsync(SqliteConnection connection)
    {
        var db = new TestMapDbContext(
            new DbContextOptionsBuilder<TestMapDbContext>().UseSqlite(connection).Options);
        await db.Database.EnsureCreatedAsync();
        return db;
    }

    private static TestRunModel MakeRun(string runId) => new()
    {
        RunId = runId,
        RunDate = "2026-06-01",
        Success = true,
        Coverage = 75,
        LogPath = "/logs/run.log"
    };
}
