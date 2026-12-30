using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using TestMap.Models.MutationTesting;
using TestMap.Persistence.Ef;
using TestMap.Persistence.Ef.Repositories.MutationTesting;

namespace TestMap.UnitTests.Persistence;

public sealed class MutationTestingReportRepositoryTests
{
    /// <summary>
    /// One run of a solution gives a report for each project. They have the same scope, and only the project's folder
    /// tells them apart.
    /// </summary>
    [Fact]
    [Trait("Category", "Unit")]
    public async Task InsertOrUpdateAsync_ReportsOfOneRun_AreKnownByTheirProjectFolder()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        await using var db = new TestMapDbContext(
            new DbContextOptionsBuilder<TestMapDbContext>().UseSqlite(connection).Options);
        await db.Database.EnsureCreatedAsync();
        var repository = new MutationTestingReportRepository(db);

        var one = await repository.InsertOrUpdateAsync(Report("/app/project/One", "first.json.gz"), 1, null, 50);
        var two = await repository.InsertOrUpdateAsync(Report("/app/project/Two", "second.json.gz"), 1, null, 60);
        var again = await repository.InsertOrUpdateAsync(Report("/app/project/One", "third.json.gz"), 1, null, 70);

        Assert.NotEqual(one, two);
        Assert.Equal(one, again);
        var rows = await db.MutationTestingReports.AsNoTracking().OrderBy(x => x.Id).ToListAsync();
        Assert.Equal(["third.json.gz", "second.json.gz"], rows.Select(x => x.ReportPath));
        Assert.Equal([70, 60], rows.Select(x => x.MutationScore));
    }

    private static StrykerMutationResults Report(string projectRoot, string savedPath)
    {
        return new StrykerMutationResults
        {
            schemaVersion = "1",
            projectRoot = projectRoot,
            SavedReportPath = savedPath
        };
    }
}
