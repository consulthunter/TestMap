using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using TestMap.Experiments.Selection;
using TestMap.Generation;
using TestMap.Models.Code;
using TestMap.Models.Configuration;
using TestMap.Models.Experiment;
using TestMap.Models.Testing;
using TestMap.Persistence.Ef;
using TestMap.Persistence.Ef.Entities;
using TestMap.Persistence.Ef.Entities.Code;
using TestMap.Persistence.Ef.Entities.Coverage;
using TestMap.Persistence.Ef.Entities.Experiment;
using TestMap.Persistence.Ef.Entities.MutationTesting;
using TestMap.Persistence.Ef.Entities.Testing;

namespace TestMap.UnitTests.TestGeneration;

/// <summary>
/// Methods that no test reaches: which ones they are, when they are chosen, and where their first test goes. Everything from
/// the database on is real.
/// </summary>
[Trait("Category", "Unit")]
public sealed class UntestedMethodTests
{
    [Fact]
    public async Task UntestedMethods_AreAGroupOfTheirOwn_AndOnlyTakenWhenTheConfigAsks()
    {
        await using var shop = await Shop.CreateAsync();

        var without = await shop.SelectAsync(new ExperimentConfig { CandidateLimit = 50 });
        var reasons = await shop.RowsAsync();
        var only = await shop.SelectAsync(Asking(untested: 50));
        var all = await shop.SelectAsync(Asking(coverage: 1, mutation: 1, untested: 2));

        Assert.Equal(["Total"], without.Select(x => x.MethodName));
        Assert.Equal("Untested", reasons["Cancel"].GapGroup);
        Assert.Contains("(CandidateGaps.UntestedMethods)", reasons["Cancel"].IneligibilityReason);
        Assert.Equal(["Cancel", "Refund", "Ship"], only.Select(x => x.MethodName).Order());
        Assert.All(only, x => Assert.Equal((GapGroup.Untested, (int?)null), (x.GapGroup!.Value, x.ExistingTestMemberId)));
        Assert.Equal(["Coverage", "Untested", "Untested"], all.Select(x => x.GapGroup.ToString()).Order());
    }

    /// <summary>A test ran it, so it isn't untested, and it isn't called that only because TestMap found no link.</summary>
    [Fact]
    public async Task MethodThatTestsRunWithoutALink_IsNotUntested()
    {
        await using var shop = await Shop.CreateAsync();

        await shop.SelectAsync(Asking(untested: 50));
        var rows = await shop.RowsAsync();

        // One by its coverage, one by its mutants, and one whose coverage is 0% in the newest report but not in another one.
        Assert.Equal(
            [null, "Coverage", "Coverage"], new[] { "Reflected", "Halfway", "InOneReport" }.Select(x => rows[x].GapGroup).Order());
        Assert.All(["Halfway", "InOneReport"], x => Assert.Equal(
            "No paired existing test was identified, although a test runs it.", rows[x].IneligibilityReason));
        Assert.False(rows["Reflected"].IsExperimentEligible);
    }

    /// <summary>A measured 0 is 0, and what wasn't measured stays empty.</summary>
    [Fact]
    public async Task Baseline_KeepsZeroAndEmptyApart()
    {
        await using var shop = await Shop.CreateAsync();

        await shop.SelectAsync(Asking(untested: 50));
        var rows = await shop.RowsAsync();

        Assert.Equal((0.0, (double?)null), (rows["Cancel"].InitialCoverage, rows["Ship"].InitialCoverage));
        Assert.True(rows["Ship"].IsExperimentEligible);
    }

    [Theory]
    [InlineData("no reference", "No test project refers to its project.")]
    [InlineData("failing", "No test passed in the test projects that refer to its project.")]
    [InlineData("not run", "No baseline test run was found.")]
    public async Task WithoutAPlaceForATest_TheReasonSaysWhy(string what, string reason)
    {
        await using var shop = await Shop.CreateAsync(what);

        var chosen = await shop.SelectAsync(Asking(untested: 50));

        Assert.Empty(chosen);
        Assert.Equal(reason, (await shop.RowsAsync())["Cancel"].IneligibilityReason);
    }

    [Fact]
    public async Task FirstTest_GoesIntoTheClassThatTestsTheSameType()
    {
        await using var shop = await Shop.CreateAsync();

        var context = await shop.ContextAsync("Cancel");

        Assert.Equal(("OrderChecks", "T:Shop.Tests.OrderChecks"), (context.TestClassName, context.TestClassId));
        Assert.EndsWith("OrderChecks.cs", context.TestFilePath);
        Assert.Null(context.TestLocation);
        Assert.Null(context.Method.ExistingTestMemberId);
        Assert.Equal("None", context.ContextEvidenceKind);
        Assert.StartsWith("No test of this method is known. This test of the same project shows the style:", context.ExampleTest);
        Assert.Contains("Total_Adds", context.ExampleTest);
    }

    [Theory]
    [InlineData("", "RefundTests", "Refunds/RefundTests.cs")]
    [InlineData("taken class", "RefundTests2", "Refunds/RefundTests2.cs")]
    [InlineData("taken file", "RefundTests2", "Refunds/RefundTests2.cs")]
    public async Task FirstTest_OfATypeWithoutTests_GetsAFileOfItsOwn(string what, string className, string file)
    {
        await using var shop = await Shop.CreateAsync(what);

        var context = await shop.ContextAsync("Refund");

        Assert.Equal((className, string.Empty), (context.TestClassName, context.TestClassId));
        Assert.Equal(
            Path.GetFullPath($"tests/Source.Tests/{file}"), Path.GetFullPath(context.TestFilePath));
        Assert.Equal("Shop.Refunds.Tests", context.TestNamespace);
        Assert.Equal("tests/Source.Tests/Source.Tests.csproj", context.TestProjectPath);
        Assert.Equal(("xUnit", "net10.0"), (context.TestFramework, context.TargetBuildFramework));
        Assert.Contains("using Shouldly;", context.TestFileContents);
        // With two frameworks, "Assert" would mean both.
        Assert.DoesNotContain("UnitTesting", context.TestFileContents + context.TestDependencies);
        Assert.Contains($"public class {className}", context.TestFileContents);
        Assert.StartsWith("No test of this method is known.", context.ExampleTest);
    }

    private static ExperimentConfig Asking(int? coverage = null, int? mutation = null, int? untested = null)
    {
        return new ExperimentConfig
        {
            CandidateLimit = 50,
            CandidateGaps = new GapSelectionConfig
                { CoverageMethods = coverage, MutationMethods = mutation, UntestedMethods = untested }
        };
    }

    private sealed class Shop(SqliteConnection connection, TestMapDbContext db) : IAsyncDisposable
    {
        private const string Source = "src/Source/Source.csproj";

        /// <param name="what">What is different from a shop where everything can be tested.</param>
        public static async Task<Shop> CreateAsync(string what = "")
        {
            var connection = new SqliteConnection("Data Source=:memory:");
            await connection.OpenAsync();
            var db = await MethodSelectionServiceContextMappingTests.CreateDatabaseAsync(connection);
            db.Projects.Add(new ProjectEntity { Id = 1, Owner = "o", RepoName = "r", DirectoryPath = ".", ContentHash = "p" });
            db.CSharpSolutions.Add(new CSharpSolutionEntity { Id = 1, FilePath = "repo.sln" });
            db.CSharpProjects.AddRange(Project(1, Source, false), Project(2, "tests/Source.Tests/Source.Tests.csproj", true));
            db.Files.AddRange(
                File(1, 1, "src/Source/Order.cs"), File(2, 2, "tests/Source.Tests/OrderChecks.cs", "using Xunit;", "using Shouldly;",
                    "using Microsoft.VisualStudio.TestTools.UnitTesting;"),
                File(3, 1, "src/Source/Refunds/Refund.cs"),
                File(4, 2, what == "taken file" ? "tests/Source.Tests/Refunds/REFUNDTESTS.cs" : "tests/Source.Tests/Other.cs"));
            db.Objects.AddRange(
                Type(1, 1, "Shop", "Order"), Type(2, 2, "Shop.Tests", "OrderChecks", true), Type(3, 3, "Shop.Refunds", "Refund"),
                Type(4, 4, "Shop.Refunds.Tests", what == "taken class" ? "RefundTests" : "Other"));
            await db.SaveChangesAsync();
            if (what != "no reference") db.ProjectReferences.Add(new ProjectReferenceEntity { ProjectId = 2, ReferencedProjectId = 1 });
            db.Members.AddRange(
                Member(10, 1, "Total"), Member(11, 1, "Cancel"), Member(12, 3, "Refund"), Member(13, 1, "Ship"),
                Member(14, 1, "Halfway"), Member(15, 1, "Reflected"), Member(16, 1, "InOneReport"),
                Member(20, 2, "Total_Adds", true));
            await db.SaveChangesAsync();
            db.Invocations.Add(new InvocationEntity
                { Id = 1, MemberId = 20, InvokedMemberId = 10, FullString = "Total()", ContentHash = "call" });
            if (what != "not run")
                db.TestRuns.Add(new TestRunEntity
                    { Id = 1, RunId = "run1", ReportRole = TestReportRole.RepositoryBaseline, CreatedAt = DateTime.UtcNow });
            db.CoverageReports.AddRange(Report(1), Report(2));
            db.MutationTestingReports.Add(new MutationTestingReportEntity
                { Id = 1, ReportRole = TestReportRole.RepositoryBaseline, SchemaVersion = "2", ProjectRoot = "." });
            await db.SaveChangesAsync();
            if (what != "not run")
                db.TestResults.Add(new TestResultEntity
                {
                    TestRunId = 1, MethodId = 20, TestId = "t", TestName = "Total_Adds",
                    Outcome = what == "failing" ? "Failed" : "Passed"
                });
            db.MemberCoverages.AddRange(
                Coverage(1, 10, 1, 0.5), Coverage(2, 11, 1, 0), Coverage(3, 12, 1, 0), Coverage(4, 14, 1, 0.5),
                Coverage(5, 15, 1, 1), Coverage(6, 16, 1, 0.4), Coverage(7, 16, 2, 0));
            // Its coverage wasn't measured, and no test reached its mutant.
            db.MutantResults.Add(new MutantResultEntity
            {
                Id = 1, MutationTestingReportId = 1, StrykerMutantId = "1", Status = "NoCoverage",
                Mutant = new MutantEntity { Id = 1, MemberId = 13, ContentHash = "m1" }
            });
            await db.SaveChangesAsync();
            db.ChangeTracker.Clear();
            return new Shop(connection, db);
        }

        public async Task<List<CandidateMethod>> SelectAsync(ExperimentConfig config)
        {
            return await (await MethodSelectionServiceContextMappingTests.CreateServiceAsync(db))
                .SelectCandidateMethodsAsync(config, onlyEligible: true);
        }

        public async Task<CandidateMethodContext> ContextAsync(string method)
        {
            var service = await MethodSelectionServiceContextMappingTests.CreateServiceAsync(db);
            return (await service.GetMethodContextAsync((await db.Members.SingleAsync(x => x.Name == method)).Id))!;
        }

        public Task<Dictionary<string, CandidateInventoryEntity>> RowsAsync()
        {
            return db.CandidateInventory.AsNoTracking().ToDictionaryAsync(x => x.SourceMethodName);
        }

        public async ValueTask DisposeAsync()
        {
            await db.DisposeAsync();
            await connection.DisposeAsync();
        }

        private static CSharpProjectEntity Project(int id, string path, bool isTest)
        {
            return new CSharpProjectEntity
            {
                Id = id, SolutionId = 1, FilePath = path, IsTestProject = isTest,
                BuildMetadata = new ProjectBuildMetadataModel
                    { IsTestProject = isTest, DefaultBuildTarget = isTest ? "net10.0" : "netstandard2.0" }
            };
        }

        private static FileEntity File(int id, int project, string path, params string[] usings)
        {
            return new FileEntity { Id = id, CSharpProjectId = project, FilePath = path, UsingStatements = [.. usings] };
        }

        private static ObjectEntity Type(int id, int file, string space, string name, bool isTest = false)
        {
            return new ObjectEntity
            {
                Id = id, FileId = file, Namespace = space, Name = name, Signature = $"T:{space}.{name}", Kind = "class",
                IsTestObject = isTest, TestFramework = isTest ? "xUnit" : "", FullString = $"public class {name} {{ }}"
            };
        }

        private static MemberEntity Member(int id, int type, string name, bool isTest = false)
        {
            return new MemberEntity
            {
                Id = id, ObjectEntityId = type, Name = name, Signature = $"M:{name}", Kind = "method", IsTestMember = isTest,
                FullString = $"public void {name}() {{ }}", Location = new Location(1, 1, 1, 1), ContentHash = $"m{id}"
            };
        }

        private static CoverageReportEntity Report(int id)
        {
            return new CoverageReportEntity { Id = id, Version = $"{id}", Timestamp = id, LinesValid = 1 };
        }

        private static MemberCoverageEntity Coverage(int id, int member, int report, double rate)
        {
            return new MemberCoverageEntity
            {
                Id = id, MemberId = member, CoverageReportId = report, SourceOrdinal = id, LineRate = rate, LinesValid = 10,
                LinesCovered = (int)(rate * 10), Complexity = 1
            };
        }
    }
}
