using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Serilog.Core;
using Serilog.Events;
using TestMap.Models.Code;
using TestMap.Models.Configuration;
using TestMap.Models.Configuration.Experiment;
using TestMap.Models.Experiment;
using TestMap.Models.Testing;
using TestMap.Persistence.Ef;
using TestMap.Persistence.Ef.Entities.Code;
using TestMap.Persistence.Ef.Entities.Coverage;
using TestMap.Persistence.Ef.Entities.Experiment;
using TestMap.Persistence.Ef.Entities.MutationTesting;
using TestMap.Persistence.Ef.Entities.Testing;

namespace TestMap.UnitTests.TestGeneration;

/// <summary>Which methods are chosen for which gap, and how many of each, from the database to the row of the selection.</summary>
[Trait("Category", "Unit")]
public sealed class GapSelectionTests
{
    /// <summary>
    /// The methods of the repository: line coverage, and what its tests did to its mutants. Each has a test that passes.
    /// </summary>
    private static readonly (string Name, double? Coverage, string[] Mutants)[] Methods =
    [
        ("Lines1", 0.5, ["Killed"]), ("Lines2", 0.6, []), ("Lines3", 0.7, ["NoCoverage"]),
        ("Both1", 0.8, ["Survived", "Killed"]), ("Both2", 0.9, ["Survived"]),
        ("Mutants1", 1.0, ["Survived"]), ("Mutants2", 1.0, ["Killed", "Survived"]), ("Unmapped", null, ["Survived"]),
        ("Done", 1.0, ["Killed"]), ("Unmeasured", 1.0, [])
    ];

    [Fact]
    public async Task FullyCoveredMethodWithASurvivingMutant_IsChosenAndItsRowSaysWhy()
    {
        await using var database = await Database.CreateAsync();

        var chosen = await database.SelectAsync(new ExperimentConfig { CandidateLimit = 50 });

        var method = Assert.Single(chosen, x => x.MethodName == "Mutants1");
        Assert.Equal((GapGroup.Mutation, 1.0), (method.GapGroup, method.BaselineCoverage));
        var row = await database.RowAsync("Mutants1");
        Assert.True(row.IsExperimentEligible);
        Assert.Equal((false, true, "Mutation"), (row.HasCoverageGap, row.HasMutationGap, row.GapGroup));
        Assert.Equal(
            "No coverage gap: its line coverage is 100%. Mutation gap: 1 of its 1 mutant(s) were reached and survived.",
            row.GapReason);
    }

    [Theory]
    [InlineData(GapKinds.Both, "Both1 Both2 Lines1 Lines2 Lines3", "Mutants1 Mutants2 Unmapped")]
    [InlineData(GapKinds.Coverage, "Both1 Both2 Lines1 Lines2 Lines3", "")]
    [InlineData(GapKinds.Mutation, "", "Both1 Both2 Mutants1 Mutants2 Unmapped")]
    public async Task Kinds_DecideWhichMethodsCanBeChosenAndInWhichGroup(GapKinds kinds, string coverage, string mutation)
    {
        await using var database = await Database.CreateAsync();

        var chosen = await database.SelectAsync(
            new ExperimentConfig { CandidateLimit = 50, CandidateGaps = new GapSelectionConfig { Kinds = kinds } });

        Assert.Equal(coverage, NamesOf(chosen, GapGroup.Coverage));
        Assert.Equal(mutation, NamesOf(chosen, GapGroup.Mutation));
        // Both gaps are saved, whichever was asked for.
        var row = await database.RowAsync("Both1");
        Assert.Equal((true, true), (row.HasCoverageGap, row.HasMutationGap));
    }

    /// <summary>Methods without a gap stay in the selection with the reason, and what wasn't measured isn't called fine.</summary>
    [Fact]
    public async Task MethodsWithoutAGap_KeepTheirReason()
    {
        await using var database = await Database.CreateAsync();

        await database.SelectAsync(new ExperimentConfig { CandidateLimit = 50 });

        var unmeasured = await database.RowAsync("Unmeasured");
        Assert.Equal((false, null, null), (unmeasured.HasCoverageGap, unmeasured.HasMutationGap, unmeasured.GapGroup));
        Assert.Equal(
            "No coverage gap: its line coverage is 100%. No mutation gap: its mutants weren't measured.",
            unmeasured.IneligibilityReason);
        Assert.False(unmeasured.IsExperimentEligible);
        Assert.Contains("0 of its 1 mutant(s)", (await database.RowAsync("Done")).IneligibilityReason);
        var unmapped = await database.RowAsync("Unmapped");
        Assert.Null(unmapped.InitialCoverage);
        Assert.Null(unmapped.HasCoverageGap);
    }

    /// <summary>The thresholds say what a coverage gap is, and don't keep a method with a mutation gap out.</summary>
    [Fact]
    public async Task Thresholds_DoNotLimitMutationGaps()
    {
        await using var database = await Database.CreateAsync();

        var chosen = await database.SelectAsync(
            new ExperimentConfig { CandidateLimit = 50, MinCoverageThreshold = 0.6, MaxCoverageThreshold = 0.75 });

        Assert.Equal("Lines2 Lines3", NamesOf(chosen, GapGroup.Coverage));
        Assert.Equal("Both1 Both2 Mutants1 Mutants2 Unmapped", NamesOf(chosen, GapGroup.Mutation));
    }

    [Fact]
    public async Task Numbers_TakeAsManyOfEachGroup_TheSameOnAFreshDatabase_AndMoreKeepsThem()
    {
        await using var database = await Database.CreateAsync();
        await using var fresh = await Database.CreateAsync(firstId: 500, turned: true);

        var few = await database.SelectAsync(Numbers(2, 1));
        var again = await fresh.SelectAsync(Numbers(2, 1));
        var more = await database.SelectAsync(Numbers(3, 2));

        Assert.Equal([2, 1], new[] { GapGroup.Coverage, GapGroup.Mutation }.Select(x => few.Count(y => y.GapGroup == x)));
        Assert.Equal(few.Select(x => x.MethodName), again.Select(x => x.MethodName));
        Assert.Equal(5, more.Count);
        Assert.Subset(more.Select(x => x.MethodName).ToHashSet(), few.Select(x => x.MethodName).ToHashSet());
    }

    [Fact]
    public async Task GroupThatIsTooSmall_IsNotFilledUp()
    {
        await using var database = await Database.CreateAsync();

        var log = new Log();

        var chosen = await database.SelectAsync(Numbers(1, 40), log);

        Assert.Equal(1, chosen.Count(x => x.GapGroup == GapGroup.Coverage));
        Assert.Equal("Mutants1 Mutants2 Unmapped", NamesOf(chosen, GapGroup.Mutation));
        Assert.Contains("Chosen from the group Coverage: 1.", log.Lines);
        Assert.Contains(
            "Chosen from the group Mutation: 3 of the 40 that the config asks for, so 37 are missing.", log.Lines);
    }

    [Fact]
    public async Task WithoutNumbers_TheLogSaysHowManyOfEachGroupWereChosen()
    {
        await using var database = await Database.CreateAsync();
        var log = new Log();

        await database.SelectAsync(new ExperimentConfig { CandidateLimit = 40 }, log);

        Assert.Contains("Chosen: 5 with a coverage gap, 3 with only a mutation gap, 0 without a test.", log.Lines);
    }

    /// <summary>Another seed is another sample, also inside a group.</summary>
    [Fact]
    public async Task Seed_ChangesTheOrder()
    {
        await using var database = await Database.CreateAsync();
        var orders = new HashSet<string>();
        for (var seed = 1; seed <= 5; seed++)
        {
            var config = Numbers(5, 3);
            config.CandidateCohort.RandomSeed = seed;
            orders.Add(string.Join(' ', (await database.SelectAsync(config)).Select(x => x.MethodName)));
        }

        Assert.True(orders.Count > 1);
    }

    private static ExperimentConfig Numbers(int coverage, int mutation)
    {
        return new ExperimentConfig
        {
            CandidateLimit = coverage + mutation,
            CandidateGaps = new GapSelectionConfig { CoverageMethods = coverage, MutationMethods = mutation }
        };
    }

    private static string NamesOf(IEnumerable<CandidateMethod> chosen, GapGroup group)
    {
        return string.Join(' ', chosen.Where(x => x.GapGroup == group).Select(x => x.MethodName).Order());
    }

    private sealed class Log : ILogEventSink
    {
        public List<string> Lines { get; } = [];

        public void Emit(LogEvent logEvent)
        {
            Lines.Add(logEvent.RenderMessage());
        }
    }

    private sealed class Database(SqliteConnection connection, TestMapDbContext db) : IAsyncDisposable
    {
        /// <param name="turned">Saves the methods in the opposite order, as another run of the analysis could.</param>
        public static async Task<Database> CreateAsync(int firstId = 100, bool turned = false)
        {
            var connection = new SqliteConnection("Data Source=:memory:");
            await connection.OpenAsync();
            var db = await MethodSelectionServiceContextMappingTests.CreateDatabaseAsync(connection);
            // Its own two methods can't be chosen: one has no test, and the test of the other isn't in the results.
            await MethodSelectionServiceContextMappingTests.SeedSelectionProjectAsync(db);
            db.TestRuns.Add(new TestRunEntity
                { Id = 1, RunId = "run1", ReportRole = TestReportRole.RepositoryBaseline, CreatedAt = DateTime.UtcNow });
            db.MutationTestingReports.Add(new MutationTestingReportEntity
                { Id = 1, TestRunId = 1, ReportRole = TestReportRole.RepositoryBaseline, SchemaVersion = "2", ProjectRoot = "." });
            await db.SaveChangesAsync();
            var id = firstId;
            foreach (var method in turned ? Methods.Reverse() : Methods)
            {
                db.Members.AddRange(Member(id, 1, method.Name, false), Member(id + 1, 2, $"{method.Name}_Works", true));
                await db.SaveChangesAsync();
                db.Invocations.Add(new InvocationEntity
                    { Id = id, MemberId = id + 1, InvokedMemberId = id, FullString = $"{method.Name}()", ContentHash = $"call{id}" });
                db.TestResults.Add(new TestResultEntity
                    { TestRunId = 1, MethodId = id + 1, TestId = $"{id}", TestName = method.Name, Outcome = "Passed" });
                if (method.Coverage is { } coverage)
                    db.MemberCoverages.Add(new MemberCoverageEntity
                    {
                        Id = id, MemberId = id, CoverageReportId = 1, SourceOrdinal = id, LineRate = coverage,
                        LinesValid = 10, LinesCovered = (int)(coverage * 10), Complexity = 1
                    });
                foreach (var (status, index) in method.Mutants.Select((x, index) => (x, index)))
                    db.MutantResults.Add(new MutantResultEntity
                    {
                        Id = id * 10 + index, MutationTestingReportId = 1, StrykerMutantId = $"{id}-{index}", Status = status,
                        Mutant = new MutantEntity
                            { Id = id * 10 + index, MemberId = id, StartLine = 0, EndLine = 0, ContentHash = $"{id}-{index}" }
                    });
                id += 2;
            }

            await db.SaveChangesAsync();
            db.ChangeTracker.Clear();
            return new Database(connection, db);
        }

        public async Task<List<CandidateMethod>> SelectAsync(ExperimentConfig config, Log? log = null)
        {
            var service = await MethodSelectionServiceContextMappingTests.CreateServiceAsync(db, log: log);
            return await service.SelectCandidateMethodsAsync(config, onlyEligible: true);
        }

        public Task<CandidateInventoryEntity> RowAsync(string method)
        {
            return db.CandidateInventory.AsNoTracking().SingleAsync(x => x.SourceMethodName == method);
        }

        public async ValueTask DisposeAsync()
        {
            await db.DisposeAsync();
            await connection.DisposeAsync();
        }

        private static MemberEntity Member(int id, int type, string name, bool isTest)
        {
            return new MemberEntity
            {
                Id = id, ObjectEntityId = type, Name = name, Signature = name, Kind = "method", IsTestMember = isTest,
                FullString = $"public void {name}() {{ }}", Location = new Location(1, 1, 1, 1), ContentHash = $"m{id}"
            };
        }
    }
}
