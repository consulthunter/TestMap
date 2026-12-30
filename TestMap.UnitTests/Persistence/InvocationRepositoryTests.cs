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
/// A call keeps its row as long as (MemberId, InvokedMemberId, FullString, Location) stay the same, also when
/// something else about it changes.
/// </summary>
public sealed class InvocationRepositoryTests
{
    [Fact]
    [Trait("Category", "Unit")]
    public async Task SaveAllAsync_NewCall_AddsARow()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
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
        await using var connection = new SqliteConnection("Data Source=:memory:");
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
    /// The content hash has the resolution status in it. A call that differs only in that keeps its row, and the row
    /// gets the new values.
    /// </summary>
    [Fact]
    [Trait("Category", "Unit")]
    public async Task SaveAllAsync_SameMemberAndLocationButDifferentHash_UpdatesInPlace()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        await using var db = await CreateDbAsync(connection);
        var repo = new InvocationRepository(db);
        await repo.SaveAllAsync([MakeInvocation(memberId: 3, line: 30, isAssertion: false, resolutionStatus: "Resolved")]);
        var original = await db.Invocations.AsNoTracking().SingleAsync();

        var changed = MakeInvocation(memberId: 3, line: 30, isAssertion: true, resolutionStatus: "Unresolved");
        await repo.SaveAllAsync([changed]);

        var row = await db.Invocations.AsNoTracking().SingleAsync();
        Assert.Equal(original.Id, row.Id);
        Assert.True(row.IsAssertion);
        Assert.Equal("Unresolved", row.ResolutionStatus);
        Assert.Equal(changed.ContentHash, row.ContentHash);
    }

    /// <summary>
    /// Until #113, each call was looked up in the whole table and saved on its own. The rows have to be the same, with
    /// the same ids: for new calls, for the same ones again, and for calls that come twice, changed or without a target.
    /// </summary>
    [Fact]
    [Trait("Category", "Unit")]
    public async Task SaveAllAsync_GivesTheRowsThatSavingOneByOneGave()
    {
        await using var oneByOneConnection = new SqliteConnection("Data Source=:memory:");
        await oneByOneConnection.OpenAsync();
        await using var oneByOne = await CreateDbAsync(oneByOneConnection);
        await using var togetherConnection = new SqliteConnection("Data Source=:memory:");
        await togetherConnection.OpenAsync();
        await using var together = await CreateDbAsync(togetherConnection);
        var random = new Random(113);

        for (var pass = 0; pass < 4; pass++)
        {
            var calls = Enumerable.Range(0, 300).Select(_ => RandomCall(random)).ToList();
            foreach (var call in calls) await SaveOneAsBeforeAsync(oneByOne, call);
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
        await using var connection = new SqliteConnection("Data Source=:memory:");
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
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        await using var db = await CreateDbAsync(connection);
        var broken = MakeInvocation(memberId: 2, line: 2);
        broken.FullString = null!;

        await Assert.ThrowsAsync<DbUpdateException>(() =>
            new InvocationRepository(db).SaveAllAsync([MakeInvocation(memberId: 1, line: 1), broken]));

        await db.SaveChangesAsync();
        Assert.Equal(0, await db.Invocations.CountAsync());
    }

    /// <summary>
    /// GetByContentHashAsync finds the invocation whose ContentHash matches and returns null
    /// for a hash with no corresponding row.
    /// </summary>
    [Fact]
    [Trait("Category", "Unit")]
    public async Task GetByContentHashAsync_FindsMatchingInvocation()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        await using var db = await CreateDbAsync(connection);
        var repo = new InvocationRepository(db);

        var model = MakeInvocation(memberId: 4, line: 40);
        await repo.SaveAllAsync([model]);

        var found = await repo.GetByContentHashAsync(model.ContentHash);
        var notFound = await repo.GetByContentHashAsync("no-such-hash");

        Assert.NotNull(found);
        Assert.Equal(model.ContentHash, found!.ContentHash);
        Assert.Null(notFound);
    }

    /// <summary>
    /// GetAllAsync returns all persisted invocations as domain models.
    /// </summary>
    [Fact]
    [Trait("Category", "Unit")]
    public async Task GetAllAsync_ReturnsAllInvocations()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        await using var db = await CreateDbAsync(connection);
        var repo = new InvocationRepository(db);

        await repo.SaveAllAsync(
        [
            MakeInvocation(memberId: 1, line: 1),
            MakeInvocation(memberId: 2, line: 2),
            MakeInvocation(memberId: 3, line: 3)
        ]);

        var all = await repo.GetAllAsync();

        Assert.Equal(3, all.Count);
    }

    // ─── Infrastructure ───────────────────────────────────────────────────────

    /// <summary>How each call was saved until #113, word for word.</summary>
    private static async Task SaveOneAsBeforeAsync(TestMapDbContext db, InvocationModel model)
    {
        var existing = await db.Invocations.FirstOrDefaultAsync(x => x.ContentHash == model.ContentHash);
        if (existing == null)
        {
            var candidates = await db.Invocations
                .Where(x =>
                    x.MemberId == model.MemberId &&
                    x.InvokedMemberId == model.InvokedMemberId &&
                    x.FullString == model.FullString)
                .ToListAsync();

            existing = candidates.FirstOrDefault(x =>
                x.Location.StartLineNumber == model.Location.StartLineNumber &&
                x.Location.BodyStartPosition == model.Location.BodyStartPosition);
        }

        if (existing != null)
        {
            if (existing.ContentHash != model.ContentHash ||
                existing.IsAssertion != model.IsAssertion ||
                existing.ResolutionStatus != model.ResolutionStatus ||
                existing.TargetSymbol != model.TargetSymbol ||
                existing.SyntaxKind != model.SyntaxKind ||
                existing.CallerMemberSymbol != model.CallerMemberSymbol ||
                existing.CallerFilePath != model.CallerFilePath)
            {
                existing.ContentHash = model.ContentHash;
                existing.IsAssertion = model.IsAssertion;
                existing.ResolutionStatus = model.ResolutionStatus;
                existing.TargetSymbol = model.TargetSymbol;
                existing.SyntaxKind = model.SyntaxKind;
                existing.CallerMemberSymbol = model.CallerMemberSymbol;
                existing.CallerFilePath = model.CallerFilePath;
                await db.SaveChangesAsync();
            }

            return;
        }

        db.Invocations.Add(model.ToEntity());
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
            isAssertion: random.Next(0, 2) == 0,
            fullString: random.Next(0, 2) == 0 ? "a.B()" : "a.b()",
            resolutionStatus: random.Next(0, 2) == 0 ? "Resolved" : "UnresolvedTarget",
            targetSymbol: random.Next(0, 2) == 0 ? "T.B()" : "T.C()",
            syntaxKind: "InvocationExpression",
            callerMemberSymbol: random.Next(0, 2) == 0 ? "One" : "Two",
            callerFilePath: random.Next(0, 2) == 0 ? "/src/One.cs" : "/src/Two.cs");
    }

    private static async Task<List<string>> ReadRowsAsync(TestMapDbContext db)
    {
        return (await db.Invocations.AsNoTracking().OrderBy(x => x.Id).ToListAsync()).Select(Describe).ToList();
    }

    private static string Describe(InvocationEntity x)
    {
        return string.Join('|', x.Id, x.MemberId, x.InvokedMemberId, x.IsAssertion, x.FullString, x.Location,
            x.ResolutionStatus, x.TargetSymbol, x.SyntaxKind, x.CallerMemberSymbol, x.CallerFilePath, x.ContentHash);
    }

    private static async Task<TestMapDbContext> CreateDbAsync(SqliteConnection connection)
    {
        var db = new TestMapDbContext(
            new DbContextOptionsBuilder<TestMapDbContext>().UseSqlite(connection).Options);
        await db.Database.EnsureCreatedAsync();
        return db;
    }

    /// <summary>
    /// InvocationModel.ContentHash is computed from MemberId, InvokedMemberId, StartLineNumber,
    /// BodyStartPosition, FullString, ResolutionStatus, TargetSymbol, SyntaxKind.
    /// Varying <paramref name="line"/> or <paramref name="resolutionStatus"/> changes the hash.
    /// </summary>
    private static InvocationModel MakeInvocation(
        int memberId,
        int line,
        bool isAssertion = false,
        string resolutionStatus = "Resolved") =>
        new InvocationModel(
            location: new Location(line, 0, line, 10),
            memberId: memberId,
            invokedMemberId: memberId + 100,
            isAssertion: isAssertion,
            fullString: $"obj.Method({line})",
            resolutionStatus: resolutionStatus,
            targetSymbol: "Method",
            syntaxKind: "InvocationExpression",
            callerMemberSymbol: "Caller",
            callerFilePath: "/src/File.cs");
}
