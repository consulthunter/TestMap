using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using TestMap.Models.Experiment;
using TestMap.Persistence.Ef;
using TestMap.Persistence.Ef.Entities;
using TestMap.Persistence.Ef.Repositories.Experiment;

namespace TestMap.UnitTests.Persistence;

/// <summary>
/// Tests for <see cref="ExperimentRunRepository"/> using an in-memory SQLite database.
/// Covers insert, project-scoped query, active-experiment filtering, and the manual
/// field-patch in UpdateAsync (including its "default to Completed" Status behaviour).
/// </summary>
public sealed class ExperimentRunRepositoryTests
{
    /// <summary>
    /// Inserting a new experiment run returns a positive database ID and
    /// the row count increases by one.
    /// </summary>
    [Fact]
    [Trait("Category", "Unit")]
    public async Task InsertAsync_PersistsRun_ReturnsId()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        await using var db = await CreateDbAsync(connection);
        var repo = new ExperimentRunRepository(db);

        var id = await repo.InsertAsync(MakeRun());

        Assert.True(id > 0);
        Assert.Equal(1, await db.ExperimentRuns.CountAsync());
    }

    /// <summary>
    /// UpdateAsync patches the tracked entity's fields so the next read reflects the new values.
    /// </summary>
    [Fact]
    [Trait("Category", "Unit")]
    public async Task UpdateAsync_ModifiesExistingRun()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        await using var db = await CreateDbAsync(connection);
        var repo = new ExperimentRunRepository(db);
        var run = MakeRun();
        run.Id = await repo.InsertAsync(run);

        run.ResultsFilePath = "/results/exp1.csv";
        run.Status = "Completed";
        await repo.UpdateAsync(run);

        var updated = await repo.GetByIdAsync(run.Id);
        Assert.NotNull(updated);
        Assert.Equal("/results/exp1.csv", updated!.ResultsFilePath);
        Assert.Equal("Completed", updated.Status);
    }

    /// <summary>
    /// When UpdateAsync is called with an empty Status string it writes "Completed" to
    /// the database rather than persisting an empty value.
    /// </summary>
    [Fact]
    [Trait("Category", "Unit")]
    public async Task UpdateAsync_DefaultsStatusToCompleted_WhenStatusIsEmpty()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        await using var db = await CreateDbAsync(connection);
        var repo = new ExperimentRunRepository(db);
        var run = MakeRun();
        run.Id = await repo.InsertAsync(run);

        run.Status = string.Empty;
        await repo.UpdateAsync(run);

        var entity = await db.ExperimentRuns.FindAsync(run.Id);
        Assert.Equal("Completed", entity!.Status);
    }

    /// <summary>What names the target is saved once, with the project, and a run that is read back has it.</summary>
    [Fact]
    [Trait("Category", "Unit")]
    public async Task GetByIdAsync_TakesTheTargetFromTheProject()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        await using var db = await CreateDbAsync(connection);
        db.Projects.Add(new ProjectEntity
        {
            Owner = "owner", RepoName = "repo", TargetId = "target", RepositoryIdentity = "owner/repo",
            RequestedCommit = "asked", ResolvedCommit = "found"
        });
        await db.SaveChangesAsync();
        var repo = new ExperimentRunRepository(db);
        var id = await repo.InsertAsync(MakeRun());

        var run = await repo.GetByIdAsync(id);

        Assert.Equal(("target", "owner/repo", "asked", "found"),
            (run!.TargetId, run.RepositoryIdentity, run.RequestedCommit, run.ResolvedCommit));
    }

    // ─── Infrastructure ───────────────────────────────────────────────────────

    private static async Task<TestMapDbContext> CreateDbAsync(SqliteConnection connection)
    {
        var db = new TestMapDbContext(
            new DbContextOptionsBuilder<TestMapDbContext>().UseSqlite(connection).Options);
        await db.Database.EnsureCreatedAsync();
        return db;
    }

    private static ExperimentRun MakeRun(
        DateTime? startedAt = null,
        DateTime? completedAt = null) => new()
    {
        StartedAt = startedAt ?? DateTime.UtcNow,
        CompletedAt = completedAt,
        Objective = "TestSuiteExpansion",
        CandidateSelectionStrategy = "Existing",
        ConfigurationJson = "{}",
        ResultsFilePath = string.Empty,
        CandidateLimit = 10,
        Status = "Running"
    };
}
