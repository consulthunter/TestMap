using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using TestMap.Models.Code;
using TestMap.Persistence.Ef;
using TestMap.Persistence.Ef.Repositories.Testing;
using TestMap.Rules;
using TestMap.Services.TestExecution.Collection;

namespace TestMap.UnitTests.Persistence;

public sealed class EnvironmentRecordRepositoryTests
{
    [Fact]
    [Trait("Category", "Unit")]
    public async Task ReplaceAsync_ASecondRun_LeavesOneAnswerForEachQuestion()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        await using var db = await CreateDbAsync(connection);
        var repository = new EnvironmentRecordRepository(db);
        await repository.ReplaceAsync(1, Environment(
            new EnvironmentAnswer("sdk", "8.0.100", EnvironmentSources.GlobalJson, "global.json", 3, "asked for"),
            new EnvironmentAnswer("gone", "x", EnvironmentSources.Default, "", null, "no longer asked")));
        await repository.ReplaceAsync(2, Environment(
            new EnvironmentAnswer("sdk", "newest", EnvironmentSources.Default, "", null, "another repository")));

        var changed = new EnvironmentAnswer("sdk", "9.0.x", EnvironmentSources.Ci, "build.yml", 12, "the CI says so");
        await repository.ReplaceAsync(1, Environment(changed));

        Assert.Equal(changed, Assert.Single(await repository.GetAsync(1)).Value);
        Assert.Equal("newest", (await repository.GetAsync(2))["sdk"].Value);
        Assert.All(await db.EnvironmentRecords.ToListAsync(), x =>
            Assert.Equal(RuleVersions.Environment, x.RulesVersion));
    }

    [Fact]
    [Trait("Category", "Unit")]
    public void DescribeEnvironment_NamesEverySourceInTheOrderOfThePage()
    {
        var text = CollectTestsResultWriter.DescribeEnvironment(new Dictionary<string, EnvironmentAnswer>
        {
            ["target-framework"] =
                new("target-framework", "net8.0", EnvironmentSources.ProjectFile, "tests/A.csproj", null, "newest"),
            ["sdk"] = new("sdk", "8.0.100", EnvironmentSources.GlobalJson, "global.json", 3, "asked for"),
            ["operating-system"] = new("operating-system", "linux", EnvironmentSources.Default, "", null, "nothing")
        });

        Assert.Equal(
            "operating-system=linux (default); sdk=8.0.100 (global.json, line 3); " +
            "target-framework=net8.0 (tests/A.csproj)",
            text);
    }

    private static RepositoryEnvironment Environment(params EnvironmentAnswer[] answers)
    {
        return new RepositoryEnvironment
        {
            Answers = answers, Choices = new PlanChoices([], new Dictionary<string, CoverageCollectorType>(), [], [])
        };
    }

    private static async Task<TestMapDbContext> CreateDbAsync(SqliteConnection connection)
    {
        var db = new TestMapDbContext(
            new DbContextOptionsBuilder<TestMapDbContext>().UseSqlite(connection).Options);
        await db.Database.EnsureCreatedAsync();
        await db.Database.ExecuteSqlRawAsync("PRAGMA foreign_keys = OFF;");
        return db;
    }
}
