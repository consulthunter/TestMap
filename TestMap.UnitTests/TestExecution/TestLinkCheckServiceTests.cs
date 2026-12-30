using System.Text.Json;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using TestMap.App;
using TestMap.Models;
using TestMap.Models.Code;
using TestMap.Models.MutationTesting;
using TestMap.Persistence.Ef;
using TestMap.Persistence.Ef.Entities;
using TestMap.Persistence.Ef.Entities.Code;
using TestMap.Persistence.Ef.Entities.Experiment;
using TestMap.Services.TestExecution.Mapping;

namespace TestMap.UnitTests.TestExecution;

/// <summary>
/// The code has one method at line 11 to 20 of Square.cs and another at 31 to 40. The tests are at 11 to 15 and 21 to 25
/// of SquareTests.cs, and Stryker calls them a and b. Every test is linked to the first method.
/// </summary>
public sealed class TestLinkCheckServiceTests
{
    private const string Other = """{ "id": "9", "status": "Killed", "coveredBy": ["a", "b"], "location": { "start": { "line": 35, "column": 1 } } }""";

    [Theory]
    [Trait("Category", "Unit")]
    // The first test ran both mutants of the method, or one of them, or none.
    [InlineData("""["a"]""", """["a", "b"]""", true, 1.0)]
    [InlineData("""["a"]""", """["b"]""", true, 0.5)]
    [InlineData("""["b"]""", """["b"]""", false, 0.0)]
    [InlineData("""[]""", """[]""", false, 0.0)]
    // Without a list nobody knows, unless another mutant says it.
    [InlineData("null", "null", null, null)]
    [InlineData("null", """["b"]""", null, null)]
    [InlineData("null", """["a"]""", true, 1.0)]
    public async Task Link_IsComparedWithTheTestsThatRanTheMutants(
        string first, string second, bool? agrees, double? reached)
    {
        var link = await CompareAsync(Report($"{Mutant("Killed", first)}, {Mutant("Survived", second)}, {Other}"));

        Assert.Equal((agrees, reached), (link.StrykerAgrees, link.MutantsReached));
    }

    /// <summary>What wasn't tested says nothing about who ran it.</summary>
    [Theory]
    [Trait("Category", "Unit")]
    [InlineData("""{ "id": "1", "status": "Ignored", "coveredBy": ["b"], "location": { "start": { "line": 12, "column": 1 } } }""")]
    [InlineData("""{ "id": "1", "status": "CompileError", "location": { "start": { "line": 12, "column": 1 } } }""")]
    [InlineData("""{ "id": "1", "status": "Killed", "static": true, "coveredBy": ["b"], "location": { "start": { "line": 12, "column": 1 } } }""")]
    public async Task Link_ToAMethodWithoutTestedMutants_IsUnknown(string mutant)
    {
        var link = await CompareAsync(Report($"{mutant}, {Other}"));

        Assert.Null(link.StrykerAgrees);
        Assert.Null(link.MutantsReached);
    }

    /// <summary>A mutant that no test ran has no list in some versions of Stryker. Its status says the same.</summary>
    [Fact]
    [Trait("Category", "Unit")]
    public async Task Link_ToAMethodThatNoTestRan_IsDisagreement()
    {
        var link = await CompareAsync(Report($$"""
            { "id": "1", "status": "NoCoverage", "location": { "start": { "line": 12, "column": 1 } } }, {{Other}}
            """));

        Assert.False(link.StrykerAgrees);
    }

    /// <summary>A test that is nowhere in the report wasn't run, or can't be found. That is no disagreement.</summary>
    [Theory]
    [Trait("Category", "Unit")]
    [InlineData("""{}""")]
    [InlineData("null")]
    [InlineData("""{ "/app/project/tests/SquareTests.cs": { "tests": [{ "id": "a", "name": "A" }] } }""")]
    public async Task Link_OfATestThatTheReportDoesNotPlace_IsUnknown(string testFiles)
    {
        var link = await CompareAsync(Report($"{Mutant("Killed", """["b"]""")}, {Other}", testFiles));

        Assert.Null(link.StrykerAgrees);
    }

    /// <summary>One report for each solution or test project: one is enough to say yes.</summary>
    [Fact]
    [Trait("Category", "Unit")]
    public async Task Link_InSeveralReports_CountsTheBest()
    {
        var link = await CompareAsync(
            Report($"{Mutant("Killed", """["b"]""")}, {Other}"),
            Report($"{Mutant("Killed", """["a"]""")}, {Other}"),
            Report(Other));

        Assert.True(link.StrykerAgrees);
        Assert.Equal(1.0, link.MutantsReached);
    }

    private static string Mutant(string status, string coveredBy)
    {
        return $$"""{ "id": "1", "status": "{{status}}", "coveredBy": {{coveredBy}}, "location": { "start": { "line": 12, "column": 1 } } }""";
    }

    private static StrykerMutationResults Report(string mutants, string? testFiles = null)
    {
        testFiles ??= """
            { "/app/project/tests/SquareTests.cs": { "language": "cs", "source": "", "tests": [
                { "id": "a", "name": "Shop.Tests.A(1)", "location": { "start": { "line": 12, "column": 5 } } },
                { "id": "b", "name": "Shop.Tests.B", "location": { "start": { "line": 21, "column": 5 } } }] } }
            """;
        return JsonSerializer.Deserialize<StrykerMutationResults>($$"""
            { "projectRoot": "/app/project/src", "testFiles": {{testFiles}},
              "files": { "/app/project/src/Square.cs": { "mutants": [{{mutants}}] } } }
            """)!;
    }

    private static async Task<SourceTestMappingEntity> CompareAsync(params StrykerMutationResults[] reports)
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        await using var db = new TestMapDbContext(
            new DbContextOptionsBuilder<TestMapDbContext>().UseSqlite(connection).Options);
        await db.Database.EnsureCreatedAsync();
        db.Projects.Add(new ProjectEntity { Id = 1, Owner = "o", RepoName = "r", DirectoryPath = ".", ContentHash = "p" });
        db.CSharpSolutions.Add(new CSharpSolutionEntity { Id = 1, FilePath = "Shop.sln", ContentHash = "s" });
        db.CSharpProjects.Add(new CSharpProjectEntity { Id = 1, SolutionId = 1, FilePath = "Shop.csproj", ContentHash = "c" });
        db.Files.AddRange(
            new FileEntity { Id = 1, CSharpProjectId = 1, FilePath = "D:/work/shop/src/Square.cs", ContentHash = "1" },
            new FileEntity { Id = 2, CSharpProjectId = 1, FilePath = "D:/work/shop/tests/SquareTests.cs", ContentHash = "2" });
        db.Objects.AddRange(
            new ObjectEntity { Id = 1, FileId = 1, Name = "Square", Kind = "class" },
            new ObjectEntity { Id = 2, FileId = 2, Name = "SquareTests", Kind = "class", IsTestObject = true });
        db.Members.AddRange(
            Member(10, 1, "Area", 10, 19), Member(11, 1, "Other", 30, 39),
            Member(20, 2, "A", 10, 14, true), Member(21, 2, "B", 20, 24, true));
        db.SourceTestMappings.Add(new SourceTestMappingEntity
        {
            SourceMemberId = 10, TestMemberId = 20, LinkKind = LinkKind.Direct, PathLength = 1, CreatedAt = DateTime.UtcNow
        });
        await db.SaveChangesAsync();

        await new TestLinkCheckService(new ProjectContext(new ProjectModel { DbId = 1 }), db).SaveAsync(reports);

        db.ChangeTracker.Clear();
        return await db.SourceTestMappings.SingleAsync();
    }

    private static MemberEntity Member(int id, int type, string name, int start, int end, bool isTest = false)
    {
        return new MemberEntity
        {
            Id = id, ObjectEntityId = type, Name = name, Kind = "method", IsTestMember = isTest,
            Location = new Location(start, 0, end, 0), ContentHash = name, Signature = name
        };
    }
}
