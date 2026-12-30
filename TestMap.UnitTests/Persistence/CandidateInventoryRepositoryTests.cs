using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using TestMap.Models.Configuration.Testing.Generation;
using TestMap.Models.Experiment;
using TestMap.Persistence.Ef;
using TestMap.Persistence.Ef.Repositories.Experiment;

namespace TestMap.UnitTests.Persistence;

/// <summary>What <see cref="CandidateInventoryRepository"/> keeps, and what it counts.</summary>
public sealed class CandidateInventoryRepositoryTests
{
    [Fact]
    [Trait("Category", "Unit")]
    public async Task SaveSelectionAsync_KeepsTheSelectionOfEveryExperiment()
    {
        await using var connection = new SqliteConnection(TestDatabase.WithoutParents);
        await connection.OpenAsync();
        var db = await CreateDbAsync(connection);
        var repo = new CandidateInventoryRepository(db);

        // Both look at the same method and choose in the same way.
        var first = await repo.SaveSelectionAsync(1, [MakeItem(10, "M1", isEligible: false), MakeItem(11, "M2")]);
        var second = await repo.SaveSelectionAsync(2, [MakeItem(10, "M1")]);

        Assert.Equal([10, 11], first.Select(x => x.SourceMemberId));
        Assert.All(first, x => Assert.True(x.Id > 0));
        Assert.Equal(1, Assert.Single(first, x => x.SourceMemberId == 10).ExperimentRunId);
        Assert.Equal(2, Assert.Single(second).ExperimentRunId);
        Assert.Equal((2, 1), (await repo.CountAsync(1), await repo.CountEligibleAsync(1)));
        Assert.Equal((1, 1), (await repo.CountAsync(2), await repo.CountEligibleAsync(2)));
    }

    [Fact]
    [Trait("Category", "Unit")]
    public async Task SaveSelectionAsync_WithoutAnExperiment_ReplacesOnlyTheOneLikeIt()
    {
        await using var connection = new SqliteConnection(TestDatabase.WithoutParents);
        await connection.OpenAsync();
        var db = await CreateDbAsync(connection);
        var repo = new CandidateInventoryRepository(db);
        await repo.SaveSelectionAsync(1, [MakeItem(10, "OfTheExperiment")]);
        await repo.SaveSelectionAsync(null, [MakeItem(10, "Old1"), MakeItem(11, "Old2")]);

        await repo.SaveSelectionAsync(null, [MakeItem(12, "New", isEligible: false)]);

        Assert.Equal(
            ["New", "OfTheExperiment"],
            await db.CandidateInventory.Select(x => x.SourceMethodName).OrderBy(x => x).ToListAsync());
        Assert.Equal((1, 0), (await repo.CountAsync(null), await repo.CountEligibleAsync(null)));

        await repo.SaveSelectionAsync(null, []);
        Assert.Equal(0, await repo.CountAsync(null));
        Assert.Equal(1, await repo.CountAsync(1));
    }

    // ─── Infrastructure ───────────────────────────────────────────────────────

    private static async Task<TestMapDbContext> CreateDbAsync(SqliteConnection connection)
    {
        var options = new DbContextOptionsBuilder<TestMapDbContext>()
            .UseSqlite(connection)
            .Options;
        var db = new TestMapDbContext(options);
        await db.Database.EnsureCreatedAsync();
        return db;
    }

    private static CandidateInventoryItem MakeItem(
        int sourceMemberId,
        string methodName,
        bool isEligible = true,
        TargetSelectionStrategy strategy = TargetSelectionStrategy.Existing) =>
        new CandidateInventoryItem
        {
            SourceMemberId = sourceMemberId,
            SourceMethodName = methodName,
            SourceMethodSignature = $"public void {methodName}()",
            SelectionStrategy = strategy,
            IsExperimentEligible = isEligible
        };
}
