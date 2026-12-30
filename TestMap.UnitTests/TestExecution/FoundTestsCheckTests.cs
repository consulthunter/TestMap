using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using TestMap.App;
using TestMap.Models;
using TestMap.Models.Code;
using TestMap.Persistence.Ef;
using TestMap.Persistence.Ef.Entities;
using TestMap.Persistence.Ef.Entities.Code;
using TestMap.Persistence.Ef.Entities.Testing;
using TestMap.Persistence.Ef.Repositories.Testing;
using TestMap.Rules;
using TestMap.Services.TestExecution.Collection;
using Location = TestMap.Models.Code.Location;

namespace TestMap.UnitTests.TestExecution;

public sealed class FoundTestsCheckTests : IDisposable
{
    private const string Results = """
        <TestRun xmlns="http://microsoft.com/schemas/VisualStudio/TeamTest/2010">
          <Results>
            <UnitTestResult testId="1" testName="N.JsonTests.RoundTrips" outcome="Passed" />
            <UnitTestResult testId="2" testName="N.JsonTests.Generated" outcome="Passed" />
          </Results>
          <TestDefinitions>
            <UnitTest id="1" storage="/src/n.tests.dll"><TestMethod className="N.JsonTests" name="RoundTrips" /></UnitTest>
            <UnitTest id="2" storage="/src/n.tests.dll"><TestMethod className="N.JsonTests" name="Generated" /></UnitTest>
          </TestDefinitions>
        </TestRun>
        """;

    private readonly string _directory =
        Directory.CreateTempSubdirectory("testmap-found-tests-").FullName;

    /// <summary>From the result file to the rows, and back to none when the next run has no results.</summary>
    [Fact]
    [Trait("Category", "Unit")]
    public async Task SaveAsync_ListsWhatOnlyOneSideHasAndReplacesItWithTheNextRun()
    {
        await using var connection = new SqliteConnection("DataSource=:memory:");
        await connection.OpenAsync();
        await using var db = await CreateDbAsync(connection);
        var records = new EnvironmentRecordRepository(db);
        var check = new FoundTestsCheck(
            new ProjectContext(new ProjectModel(directoryPath: _directory) { DbId = 1 }), db, records);
        var resultFile = Path.Combine(Directory.CreateDirectory(Path.Combine(_directory, "coverage")).FullName, "a.trx");
        await File.WriteAllTextAsync(resultFile, Results);

        await check.SaveAsync(1);

        Assert.All(await db.TestDetectionDifferences.ToListAsync(), x => Assert.Equal((1, 1), (x.TestRunId, x.TestProjectId)));
        Assert.Equal(
            [("ran-not-found", "N.JsonTests.Generated", null), ("found-not-run", "N.JsonTests.Skipped", 2)],
            (await db.TestDetectionDifferences.OrderBy(x => x.Id).ToListAsync())
            .Select(x => (x.Kind, x.Test, x.MemberId)));
        Assert.Equal(
            "1 of 2 test methods that ran were found; 1 were found and gave no result",
            (await records.GetAsync())[FoundTestRules.RuleId].Value);

        File.Delete(resultFile);
        await check.SaveAsync(2);

        Assert.Empty(await db.TestDetectionDifferences.ToListAsync());
        var answer = (await records.GetAsync())[FoundTestRules.RuleId];
        Assert.Equal(("", "The run gave no test results to compare with."), (answer.Value, answer.Reason));
    }

    [Theory]
    [Trait("Category", "Unit")]
    [InlineData("public class A { }", "")]
    [InlineData("[Collection(\"a: b\")] public class A : B { int x; }", "B")]
    [InlineData("public class A<T> : N.B<T>, IDisposable where T : class { }", "B,IDisposable")]
    [InlineData("public record A(int X) : B(X);", "B")]
    public void ReadBases_GivesTheNamesOfTheBaseTypes(string declaration, string expected)
    {
        Assert.Equal(expected, string.Join(',', FoundTestsCheck.ReadBases(declaration)));
    }

    public void Dispose()
    {
        Directory.Delete(_directory, true);
    }

    private static async Task<TestMapDbContext> CreateDbAsync(SqliteConnection connection)
    {
        var db = new TestMapDbContext(new DbContextOptionsBuilder<TestMapDbContext>().UseSqlite(connection).Options);
        await db.Database.EnsureCreatedAsync();
        db.TestRuns.AddRange(new TestRunEntity { Id = 1, RunId = "run-1" }, new TestRunEntity { Id = 2, RunId = "run-2" });
        db.Projects.Add(new ProjectEntity
            { Id = 1, Owner = "o", RepoName = "r", DirectoryPath = ".", ContentHash = "p" });
        db.CSharpSolutions.Add(new CSharpSolutionEntity { Id = 1, FilePath = "a.sln" });
        db.CSharpProjects.Add(new CSharpProjectEntity
        {
            Id = 1, SolutionId = 1, FilePath = "N.Tests.csproj", IsTestProject = true,
            BuildMetadata = new ProjectBuildMetadataModel { IsTestProject = true }
        });
        db.Files.Add(new FileEntity { Id = 1, CSharpProjectId = 1, FilePath = "JsonTests.cs" });
        db.Objects.AddRange(
            new ObjectEntity
            {
                Id = 1, FileId = 1, Namespace = "N", Name = "Spec", Signature = "T:N.Spec", Kind = "class", Modifiers = ["public", "abstract"],
                FullString = "public abstract class Spec { }"
            },
            new ObjectEntity
            {
                Id = 2, FileId = 1, Namespace = "N", Name = "JsonTests", Signature = "T:N.JsonTests", Kind = "class", Modifiers = ["public"],
                FullString = "public class JsonTests : Spec { }"
            });
        db.Members.AddRange(Test(1, 1, "RoundTrips"), Test(2, 2, "Skipped"));
        await db.SaveChangesAsync();
        return db;
    }

    private static MemberEntity Test(int id, int type, string name)
    {
        return new MemberEntity
        {
            Id = id, ObjectEntityId = type, Name = name, Signature = name, Kind = "method", IsTestMember = true,
            Location = new Location(1, 1, 1, 1), ContentHash = name
        };
    }
}
