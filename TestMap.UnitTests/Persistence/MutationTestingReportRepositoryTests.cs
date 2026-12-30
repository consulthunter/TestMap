using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using TestMap.Models.Code;
using TestMap.Models.MutationTesting;
using TestMap.Persistence.Ef;
using TestMap.Persistence.Ef.Entities.Code;
using TestMap.Persistence.Ef.Entities.MutationTesting;
using TestMap.Persistence.Ef.Entities.Testing;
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
        await TestDatabase.AddAttemptsAsync(db);
        var repository = new MutationTestingReportRepository(db);

        var one = await repository.InsertOrUpdateAsync(Report("/app/project/One", "first.json.gz"), null, 50);
        var two = await repository.InsertOrUpdateAsync(Report("/app/project/Two", "second.json.gz"), null, 60);
        var again = await repository.InsertOrUpdateAsync(Report("/app/project/One", "third.json.gz", true), null, 70);

        Assert.NotEqual(one, two);
        Assert.Equal(one, again);
        var rows = await db.MutationTestingReports.AsNoTracking().OrderBy(x => x.Id).ToListAsync();
        Assert.Equal(["third.json.gz", "second.json.gz"], rows.Select(x => x.ReportPath));
        Assert.Equal([70, 60], rows.Select(x => x.MutationScore));
        Assert.Equal([true, false], rows.Select(x => x.RanAllTests));
    }

    /// <summary>
    /// The one place where before and after meet: which mutants an attempt newly killed, and by which tests.
    /// </summary>
    private const string NewlyKilled = """
        SELECT mutant.replacement || ' by ' || COALESCE(test.name, '?')
        FROM mutant_results after
        JOIN mutant_results before ON before.mutant_id = after.mutant_id
        JOIN mutants mutant ON mutant.id = after.mutant_id
        LEFT JOIN mutant_tests killer ON killer.mutant_result_id = after.id AND killer.killed
        LEFT JOIN members test ON test.id = killer.test_member_id
        WHERE before.mutation_testing_report_id = $before AND before.status = 'Survived'
          AND after.mutation_testing_report_id = $after AND after.status IN ('Killed', 'Timeout')
        ORDER BY 1
        """;

    private const string Code = "class A\n{\n    int Add(int a) { return a + 1; }\n    int Take(int a)\n    {\n        return a - 1;\n    }\n}\n";
    private const string Tests = "class T\n{\n    void Old() { }\n}\n";

    [Fact]
    [Trait("Category", "Unit")]
    public async Task InsertOrUpdateAsync_ASecondRunOnTheSameCode_AddsNoMutant()
    {
        await using var study = await Study.CreateAsync();

        await study.SaveAsync(null, Code, Tests, [("0", "a - 1", "a + 1", "Survived", ["old"], [])]);
        await study.SaveAsync(null, Code, Tests, [("0", "a - 1", "a + 1", "Survived", ["old"], [])]);

        var mutant = Assert.Single(await study.Db.Mutants.AsNoTracking().ToListAsync());
        Assert.Equal((Study.Take, 2, 15), (mutant.MemberId, mutant.StartLine, mutant.StartColumn));
        Assert.Equal("a - 1", mutant.OriginalCode);
        Assert.Equal(2, await study.Db.MutantResults.CountAsync());
        Assert.Equal(2, await study.Db.MutantTests.CountAsync(x => x.TestMemberId == Study.Old && !x.Killed));
    }

    /// <summary>
    /// The attempt adds a method above, so Stryker's numbers and all lines are others, and its test moves the old one.
    /// </summary>
    [Fact]
    [Trait("Category", "Unit")]
    public async Task InsertOrUpdateAsync_AnAttemptThatAddedCodeAbove_StillShowsWhatItNewlyKilled()
    {
        await using var study = await Study.CreateAsync();
        var before = await study.SaveAsync(null, Code, Tests,
        [
            ("0", "a + 1", "a - 1", "Survived", ["old"], []),
            ("1", "a - 1", "a + 1", "Survived", ["old"], [])
        ]);
        await study.AddMemberAsync(30, 1, "New", "int New() { return 5; }", 2, 7);
        await study.AddMemberAsync(40, 2, "Made", "void Made() { }", 2, 7);

        var after = await study.SaveAsync(7,
            Code.Replace("{\n    int Add", "{\n    int New() { return 5; }\n\n    int Add"),
            Tests.Replace("{\n    void Old", "{\n    void Made() { }\n    void Old"),
            [
                ("0", "5", "0", "Killed", ["made"], ["made"]),
                ("1", "a + 1", "a - 1", "Survived", ["old"], []),
                ("2", "a - 1", "a + 1", "Killed", ["old", "made", "case", "lost"], ["made", "lost"])
            ]);

        Assert.Equal(["a + 1 by Made"], await study.ReadAsync(NewlyKilled, before, after));
        var added = await study.Db.Mutants.AsNoTracking().SingleAsync(x => x.MemberId == 30);
        Assert.Equal((MemberOrigin.ToolAttempt, 7), (added.OriginKind, added.OriginAttemptId));
        Assert.Equal(3, await study.Db.Mutants.CountAsync());
        var result = await study.Db.MutantResults.AsNoTracking().Include(x => x.Tests)
            .SingleAsync(x => x.MutationTestingReportId == after && x.StrykerMutantId == "2");
        Assert.Equal([(Study.Old, false), (40, true)], result.Tests.Select(x => (x.TestMemberId, x.Killed)).Order());
        Assert.Equal((1, 1), (result.OtherTestsReached, result.OtherTestsKilled));
    }

    [Fact]
    [Trait("Category", "Unit")]
    public async Task InsertOrUpdateAsync_AMethodThatAnAttemptChanged_HasMutantsOfThatAttempt()
    {
        await using var study = await Study.CreateAsync();
        var before = await study.SaveAsync(null, Code, Tests, [("0", "a - 1", "a + 1", "Survived", ["old"], [])]);
        const string changed = "int Take(int a)\n    {\n        return a - 1 + 0;\n    }";
        await study.AddMemberAsync(30, 1, "Take", changed, 3, 7);

        var after = await study.SaveAsync(7, Code.Replace("a - 1;", "a - 1 + 0;"), Tests,
            [("0", "a - 1", "a + 1", "Killed", ["old"], ["old"])]);
        await study.SaveAsync(8, Code, Tests, [("0", "a - 1", "a + 1", "Killed", ["old"], ["old"])]);

        Assert.Empty(await study.ReadAsync(NewlyKilled, before, after));
        Assert.Equal(
            [(Study.Take, null), (30, 7)],
            (await study.Db.Mutants.AsNoTracking().OrderBy(x => x.Id).ToListAsync())
            .Select(x => (x.MemberId!.Value, x.OriginAttemptId)));
    }

    /// <summary>Nothing else says where such a mutant is or whose code it is.</summary>
    [Fact]
    [Trait("Category", "Unit")]
    public async Task InsertOrUpdateAsync_AMutantOutsideOfEveryMethod_KeepsItsFileAndOrigin()
    {
        await using var study = await Study.CreateAsync();
        const string field = "class A\n{\n    int x = 3;\n}\n";

        await study.SaveAsync(null, field, Tests, [("0", "3", "4", "NoCoverage", null, null)]);
        await study.SaveAsync(7, field, Tests, [("0", "3", "4", "Survived", ["old"], [])]);
        await study.SaveAsync(7, field.Replace("3", "93"), Tests, [("0", "93", "4", "Ignored", null, null)]);

        var mutants = await study.Db.Mutants.AsNoTracking().OrderBy(x => x.Id).ToListAsync();
        Assert.Equal([null, 7], mutants.Select(x => x.OriginAttemptId));
        Assert.All(mutants, x => Assert.Equal((null, "/app/project/src/A.cs", 2), (x.MemberId, x.FilePath, x.StartLine)));
        Assert.Equal(
            [0, 0, null],
            await study.Db.MutantResults.OrderBy(x => x.Id).Select(x => x.OtherTestsReached).ToListAsync());
    }

    [Fact]
    [Trait("Category", "Unit")]
    public async Task InsertOrUpdateAsync_AFileWithTheSameNameAndCodeInAnotherProject_IsNotTaken()
    {
        await using var study = await Study.CreateAsync();
        study.Db.AddRange(
            new FileEntity { Id = 3, CSharpProjectId = 1, FilePath = "other/A.cs" },
            new ObjectEntity { Id = 3, FileId = 3, Name = "A", Kind = "class", Signature = "T:A" });
        await study.Db.SaveChangesAsync();
        await study.AddMemberAsync(5, 3, "Add", "int Add(int a) { return a + 1; }", 2);

        await study.SaveAsync(null, Code, Tests, [("0", "a + 1", "a - 1", "Survived", ["old"], [])]);

        Assert.Equal(Study.Add, (await study.Db.Mutants.AsNoTracking().SingleAsync()).MemberId);
    }

    [Fact]
    [Trait("Category", "Unit")]
    public async Task InsertOrUpdateAsync_TheSameReportAgain_ReplacesItsResults()
    {
        await using var study = await Study.CreateAsync();
        var report = study.Report(Code, Tests, [("0", "a - 1", "a + 1", "Survived", ["old"], [])]);
        var again = study.Report(Code, Tests, [("0", "a - 1", "a + 1", "Killed", ["old"], ["old"])]);

        var first = await study.Repository.InsertOrUpdateAsync(report, null, 50);
        var second = await study.Repository.InsertOrUpdateAsync(again, null, 60);

        Assert.Equal(first, second);
        Assert.Equal("Killed", (await study.Db.MutantResults.SingleAsync()).Status);
        Assert.True((await study.Db.MutantTests.SingleAsync()).Killed);
    }

    /// <summary>A repository with two methods and a test, before Stryker ran.</summary>
    private sealed class Study : IAsyncDisposable
    {
        public const int Add = 10, Take = 11, Old = 20;
        private readonly SqliteConnection _connection = new("Data Source=:memory:");
        private int _runs;
        public TestMapDbContext Db { get; private set; } = null!;
        public MutationTestingReportRepository Repository => new(Db);

        public static async Task<Study> CreateAsync()
        {
            var study = new Study();
            await study._connection.OpenAsync();
            study.Db = new TestMapDbContext(
                new DbContextOptionsBuilder<TestMapDbContext>().UseSqlite(study._connection).Options);
            await study.Db.Database.EnsureCreatedAsync();
            await TestDatabase.AddAttemptsAsync(study.Db);
            study.Db.AddRange(
                new CSharpSolutionEntity { Id = 1, FilePath = "a.sln" },
                new CSharpProjectEntity { Id = 1, SolutionId = 1, FilePath = "src/A.csproj" },
                new FileEntity { Id = 1, CSharpProjectId = 1, FilePath = "src/A.cs" },
                new FileEntity { Id = 2, CSharpProjectId = 1, FilePath = "tests/T.cs" },
                new ObjectEntity { Id = 1, FileId = 1, Name = "A", Kind = "class", Signature = "T:A" },
                new ObjectEntity { Id = 2, FileId = 2, Name = "T", Kind = "class", Signature = "T:T" });
            await study.Db.SaveChangesAsync();
            await study.AddMemberAsync(Add, 1, "Add", "int Add(int a) { return a + 1; }", 2);
            await study.AddMemberAsync(Take, 1, "Take", "int Take(int a)\r\n    {\r\n        return a - 1;\r\n    }", 3);
            await study.AddMemberAsync(Old, 2, "Old", "void Old() { }", 2);
            return study;
        }

        public async Task AddMemberAsync(int id, int type, string name, string code, int line, int? attempt = null)
        {
            Db.Add(new MemberEntity
            {
                Id = id, ObjectEntityId = type, Name = name, Kind = "method", Signature = name, FullString = code,
                IsTestMember = type == 2, Location = new Location(line, 4, line + code.Count(x => x == '\n'), 5),
                OriginKind = attempt == null ? MemberOrigin.Baseline : MemberOrigin.ToolAttempt, OriginAttemptId = attempt
            });
            await Db.SaveChangesAsync();
        }

        /// <summary>Saves the report of a new run.</summary>
        public async Task<int> SaveAsync(int? attempt, string code, string tests, params ReportedMutant[] mutants)
        {
            var run = new TestRunEntity { RunId = $"run-{++_runs}" };
            Db.Add(run);
            await Db.SaveChangesAsync();
            var scope = MutationTestingReportScope.SolutionBaseline() with
            {
                Attempt = attempt == null ? null : MemberAnalysisOrigin.ToolAttempt(attempt.Value)
            };
            var id = await Repository.InsertOrUpdateAsync(Report(code, tests, mutants), run.Id, 50, scope);
            Assert.DoesNotContain(Db.ChangeTracker.Entries(), x => x.Entity is MutantEntity or MutantResultEntity);
            return id;
        }

        public StrykerMutationResults Report(string code, string tests, params ReportedMutant[] mutants)
        {
            return new StrykerMutationResults
            {
                schemaVersion = "2",
                projectRoot = "/app/project/src",
                files = new Dictionary<string, StrykerFileResult>
                {
                    ["/app/project/src/A.cs"] = new()
                    {
                        source = code,
                        mutants = mutants.Select(x => new StrykerMutant
                        {
                            id = x.Id, mutatorName = "Arithmetic", replacement = x.Replacement, status = x.Status,
                            coveredBy = x.CoveredBy?.ToList(), killedBy = x.KilledBy?.ToList()!, location = Find(code, x.Original)
                        }).ToList()
                    }
                },
                testFiles = new Dictionary<string, StrykerTestFile>
                {
                    ["/app/project/tests/T.cs"] = new()
                    {
                        source = tests,
                        tests = new[] { ("old", "Old"), ("made", "Made"), ("case", "Made") }
                            .Where(x => tests.Contains(x.Item2))
                            .Select(x => new StrykerTest { id = x.Item1, location = Find(tests, x.Item2) }).ToList()
                    }
                }
            };
        }

        public async Task<List<string>> ReadAsync(string sql, int before, int after)
        {
            await using var command = _connection.CreateCommand();
            command.CommandText = sql;
            command.Parameters.AddWithValue("$before", before);
            command.Parameters.AddWithValue("$after", after);
            await using var reader = await command.ExecuteReaderAsync();
            var values = new List<string>();
            while (await reader.ReadAsync()) values.Add(reader.GetString(0));
            return values;
        }

        public async ValueTask DisposeAsync()
        {
            await Db.DisposeAsync();
            await _connection.DisposeAsync();
        }

        private static StrykerLocation Find(string code, string text)
        {
            var at = code.IndexOf(text, StringComparison.Ordinal);
            var line = code[..at].Count(x => x == '\n') + 1;
            var column = at - code.LastIndexOf('\n', at);
            return new StrykerLocation
            {
                start = new StrykerPosition { line = line, column = column },
                end = new StrykerPosition { line = line, column = column + text.Length }
            };
        }
    }

    private sealed record ReportedMutant(
        string Id, string Original, string Replacement, string Status, string[]? CoveredBy, string[]? KilledBy)
    {
        public static implicit operator ReportedMutant((string, string, string, string, string[]?, string[]?) x)
        {
            return new ReportedMutant(x.Item1, x.Item2, x.Item3, x.Item4, x.Item5, x.Item6);
        }
    }

    private static StrykerMutationResults Report(string projectRoot, string savedPath, bool ranAllTests = false)
    {
        return new StrykerMutationResults
        {
            schemaVersion = "1",
            projectRoot = projectRoot,
            SavedReportPath = savedPath,
            RanAllTests = ranAllTests
        };
    }
}
