using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using TestMap.Models.Testing;
using TestMap.Persistence.Ef;
using TestMap.Persistence.Ef.Entities.Testing;
using TestMap.Persistence.Ef.Repositories.Testing;

namespace TestMap.UnitTests.Persistence;

[Trait("Category", "Unit")]
public sealed class TestAssertionStrengthRepositoryTests
{
    /// <summary>Two attempts that name their test alike share a member, so each run of a test keeps its own row.</summary>
    [Fact]
    public async Task SaveForExecution_KeepsARowForEachRunOfATest()
    {
        await using var db = await CreateDbAsync();
        var repository = new TestAssertionStrengthRepository(db);
        var strong = new AssertionCounts { Value = 1, Error = 2, InHelpers = 1 };

        await repository.SaveForExecutionAsync(1, new TestAssertions(strong, AssertionBasis.Project));
        await repository.SaveForExecutionAsync(2, new TestAssertions(AssertionCounts.None, AssertionBasis.Text));

        var rows = await db.TestAssertionStrengths.OrderBy(x => x.GeneratedTestExecutionId).ToListAsync();
        Assert.Equal(["S3", "W1"], rows.Select(x => x.AssertionStrength));
        Assert.Equal([3, 0], rows.Select(x => x.AssertionCount));
        Assert.Equal(["Project", "Text"], rows.Select(x => x.Basis));
        Assert.All(rows, x => Assert.Null(x.MemberId));
    }

    [Fact]
    public async Task GetForMembers_ReturnsWhatWasSavedAndLeavesOutTheRest()
    {
        await using var db = await CreateDbAsync();
        var repository = new TestAssertionStrengthRepository(db);
        var counts = new AssertionCounts
        {
            Existence = 1, Boolean = 2, Value = 3, Error = 4, Containment = 5, Type = 6, Mock = 7, Snapshot = 8,
            Unknown = 9, AlwaysTrue = 10, InHelpers = 11
        };
        await repository.SaveForMemberAsync(3, counts, Models.Code.MemberAnalysisOrigin.Baseline());

        var saved = await repository.GetForMembersAsync([3, 4]);

        var (memberId, assertions) = Assert.Single(saved);
        Assert.Equal(3, memberId);
        Assert.Equal(new TestAssertions(counts, AssertionBasis.Project), assertions);
    }

    [Fact]
    public async Task ARowBelongsToOneTestOnly()
    {
        await using var db = await CreateDbAsync();
        db.TestAssertionStrengths.Add(new TestAssertionStrengthEntity { MemberId = 1, GeneratedTestExecutionId = 1 });

        await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync());
    }

    private static async Task<TestMapDbContext> CreateDbAsync()
    {
        // Without foreign keys, so that a row needs no member or run behind it.
        var connection = new SqliteConnection("Data Source=:memory:;Foreign Keys=False");
        await connection.OpenAsync();
        var db = new TestMapDbContext(new DbContextOptionsBuilder<TestMapDbContext>().UseSqlite(connection).Options);
        await db.Database.EnsureCreatedAsync();
        return db;
    }
}
