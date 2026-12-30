using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using TestMap.Models.Code;
using TestMap.Persistence.Ef;
using TestMap.Persistence.Ef.Entities.Code;
using TestMap.Persistence.Ef.Mapping.Code;
using TestMap.Persistence.Ef.Repositories.Code;

namespace TestMap.UnitTests.Persistence;

/// <summary>
/// Tests for <see cref="InvocationRepository"/> using an in-memory SQLite database.
/// A call keeps its row as long as (MemberId, InvokedMemberId, FullString, Location) stay the same.
/// </summary>
public sealed class InvocationRepositoryTests
{
    [Fact]
    [Trait("Category", "Unit")]
    public async Task SaveAllAsync_NewCall_AddsARow()
    {
        await using var connection = new SqliteConnection(TestDatabase.WithoutParents);
        await connection.OpenAsync();
        await using var db = await CreateDbAsync(connection);

        await new InvocationRepository(db).SaveAllAsync([MakeInvocation(memberId: 1, line: 10)]);

        var row = await db.Invocations.SingleAsync();
        Assert.True(row.Id > 0);
        Assert.Equal("obj.Method(10)", row.FullString);
    }

    [Fact]
    [Trait("Category", "Unit")]
    public async Task SaveAllAsync_SameCallAgain_AddsNothing()
    {
        await using var connection = new SqliteConnection(TestDatabase.WithoutParents);
        await connection.OpenAsync();
        await using var db = await CreateDbAsync(connection);
        var repo = new InvocationRepository(db);
        var invocation = MakeInvocation(memberId: 2, line: 20);

        await repo.SaveAllAsync([invocation, invocation]);
        var firstId = (await db.Invocations.AsNoTracking().SingleAsync()).Id;
        await repo.SaveAllAsync([invocation]);

        Assert.Equal(firstId, (await db.Invocations.AsNoTracking().SingleAsync()).Id);
    }

    /// <summary>
    /// Saving all together gives the same rows with the same ids as looking up and saving each call on its own: for new
    /// calls, for the same ones again, and for calls that come twice, end elsewhere, have a new text or have no target.
    /// </summary>
    [Fact]
    [Trait("Category", "Unit")]
    public async Task SaveAllAsync_GivesTheRowsThatSavingOneByOneGives()
    {
        await using var oneByOneConnection = new SqliteConnection(TestDatabase.WithoutParents);
        await oneByOneConnection.OpenAsync();
        await using var oneByOne = await CreateDbAsync(oneByOneConnection);
        await using var togetherConnection = new SqliteConnection(TestDatabase.WithoutParents);
        await togetherConnection.OpenAsync();
        await using var together = await CreateDbAsync(togetherConnection);
        var random = new Random(113);

        for (var pass = 0; pass < 4; pass++)
        {
            var calls = Enumerable.Range(0, 300).Select(_ => RandomCall(random)).ToList();
            foreach (var call in calls) await SaveOneAsync(oneByOne, call);
            await new InvocationRepository(together).SaveAllAsync(calls);

            var expected = await ReadRowsAsync(oneByOne);
            Assert.True(expected.Count < 300 * (pass + 1), "Some calls have to be known already.");
            Assert.Equal(expected, await ReadRowsAsync(together));
        }
    }

    [Theory]
    [Trait("Category", "Unit")]
    [InlineData(1)]
    [InlineData(500)]
    public async Task SaveAllAsync_KnownCalls_TakeOneQueryAndNoWrite(int count)
    {
        await using var connection = new SqliteConnection(TestDatabase.WithoutParents);
        await connection.OpenAsync();
        await using (var db = await CreateDbAsync(connection))
            await new InvocationRepository(db).SaveAllAsync(Calls());
        var recorder = new CommandRecorder();
        await using var again = new TestMapDbContext(
            new DbContextOptionsBuilder<TestMapDbContext>().UseSqlite(connection).AddInterceptors(recorder).Options);

        await new InvocationRepository(again).SaveAllAsync(Calls());

        Assert.Equal(1, recorder.CountReads("invocations"));
        Assert.Equal(0, recorder.CountWrites("invocations"));
        Assert.Empty(again.ChangeTracker.Entries());
        Assert.Equal(count, await again.Invocations.CountAsync());

        List<InvocationModel> Calls() =>
            Enumerable.Range(1, count).Select(x => MakeInvocation(memberId: x, line: x)).ToList();
    }

    /// <summary>When one row can't be saved, none is, and the next save of the context doesn't try them again.</summary>
    [Fact]
    [Trait("Category", "Unit")]
    public async Task SaveAllAsync_WhenOneCallFails_SavesNone()
    {
        await using var connection = new SqliteConnection(TestDatabase.WithoutParents);
        await connection.OpenAsync();
        await using var db = await CreateDbAsync(connection);
        var broken = MakeInvocation(memberId: 2, line: 2);
        broken.FullString = null!;

        await Assert.ThrowsAsync<DbUpdateException>(() =>
            new InvocationRepository(db).SaveAllAsync([MakeInvocation(memberId: 1, line: 1), broken]));

        await db.SaveChangesAsync();
        Assert.Equal(0, await db.Invocations.CountAsync());
    }

    // ─── Infrastructure ───────────────────────────────────────────────────────

    /// <summary>One look-up and one save for each call.</summary>
    private static async Task SaveOneAsync(TestMapDbContext db, InvocationModel model)
    {
        var sameEnds = await db.Invocations
            .Where(x => x.MemberId == model.MemberId && x.InvokedMemberId == model.InvokedMemberId)
            .ToListAsync();
        var existing = sameEnds.SingleOrDefault(x => Position(x.Location) == Position(model.Location));
        if (existing == null)
        {
            db.Invocations.Add(model.ToEntity());
        }
        else
        {
            existing.FullString = model.FullString;
            existing.ContentHash = model.ContentHash;
        }

        await db.SaveChangesAsync();
    }

    /// <summary>From few enough values that the same call comes up again and again, whole or in part.</summary>
    private static InvocationModel RandomCall(Random random)
    {
        var line = random.Next(1, 4);
        var column = random.Next(0, 2);
        return new InvocationModel(
            new Location(line, column, line + random.Next(0, 2), random.Next(10, 12)),
            memberId: random.Next(1, 7),
            invokedMemberId: random.Next(0, 4) is var target and > 0 ? target : null,
            fullString: random.Next(0, 2) == 0 ? "a.B()" : "a.b()");
    }

    private static async Task<List<string>> ReadRowsAsync(TestMapDbContext db)
    {
        return (await db.Invocations.AsNoTracking().OrderBy(x => x.Id).ToListAsync()).Select(Describe).ToList();
    }

    private static string Describe(InvocationEntity x)
    {
        return string.Join('|', x.Id, x.MemberId, x.InvokedMemberId, x.FullString, Position(x.Location), x.ContentHash);
    }

    private static (int, int, int, int) Position(Location x)
    {
        return (x.StartLineNumber, x.BodyStartPosition, x.EndLineNumber, x.BodyEndPosition);
    }

    private static async Task<TestMapDbContext> CreateDbAsync(SqliteConnection connection)
    {
        var db = new TestMapDbContext(
            new DbContextOptionsBuilder<TestMapDbContext>().UseSqlite(connection).Options);
        await db.Database.EnsureCreatedAsync();
        return db;
    }

    private static InvocationModel MakeInvocation(int memberId, int line)
    {
        return new InvocationModel(
            new Location(line, 0, line, 10),
            memberId: memberId,
            invokedMemberId: memberId + 100,
            fullString: $"obj.Method({line})");
    }
}
