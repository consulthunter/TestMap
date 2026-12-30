using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using TestMap.Models.Code;
using TestMap.Models.Experiment;
using TestMap.Persistence.Ef;
using TestMap.Persistence.Ef.Entities.Code;
using TestMap.Persistence.Ef.Entities.Coverage;
using TestMap.Persistence.Ef.Entities.Experiment;
using TestMap.Persistence.Ef.Entities.MutationTesting;
using TestMap.Persistence.Ef.Entities.Testing;
using TestMap.Persistence.Ef.Mapping.Experiment;

namespace TestMap.UnitTests.Persistence;

/// <summary>What the layout refuses, and what goes when something is deleted. The layout is the one of the migration.</summary>
[Trait("Category", "Unit")]
public sealed class LayoutLinkTests : IAsyncLifetime
{
    private const int Type = 1, Method = 10, Test = 20, Report = 1, Run = 1, Item = 1, Candidate = 1;

    private readonly SqliteConnection _connection = new("Data Source=:memory:");
    private TestMapDbContext _db = null!;

    public async Task InitializeAsync()
    {
        await _connection.OpenAsync();
        _db = new TestMapDbContext(new DbContextOptionsBuilder<TestMapDbContext>().UseSqlite(_connection).Options);
        await _db.Database.MigrateAsync();
        await SeedAsync();
    }

    public async Task DisposeAsync()
    {
        await _db.DisposeAsync();
        await _connection.DisposeAsync();
    }

    [Fact]
    public async Task EveryColumnWithAnId_HasALinkAndAnIndex()
    {
        var withoutLink = new List<string>();
        var withoutIndex = new List<string>();
        foreach (var table in await ReadAsync("SELECT name FROM sqlite_master WHERE type = 'table'"))
        {
            var links = await ReadAsync($"SELECT \"from\" FROM pragma_foreign_key_list('{table}')");
            var indexed = await ReadAsync(
                $"SELECT c.name FROM pragma_index_list('{table}') i, pragma_index_info(i.name) c WHERE c.seqno = 0");
            foreach (var column in await ReadAsync(
                         $"SELECT name FROM pragma_table_info('{table}') WHERE name LIKE '%\\_id' ESCAPE '\\' AND type = 'INTEGER'"))
            {
                if (!links.Contains(column)) withoutLink.Add($"{table}.{column}");
                else if (!indexed.Contains(column)) withoutIndex.Add($"{table}.{column}");
            }
        }

        Assert.Empty(withoutLink);
        Assert.Empty(withoutIndex);
    }

    public static TheoryData<string, object, string> Refused => new()
    {
        { "a method in a type that doesn't exist", Member(99, 99, "M"), "FOREIGN KEY" },
        { "a mutant of a missing method", Mutant(99, 99), "FOREIGN KEY" },
        { "the same mutant twice", new MutantEntity { ContentHash = "1" }, "UNIQUE" },
        { "a result of a missing mutant", MutantResult(99, 99), "FOREIGN KEY" },
        { "two results for a mutant in a report", MutantResult(99, 1), "UNIQUE" },
        { "a missing test that ran a mutant", new MutantTestEntity { MutantResultId = 1, TestMemberId = 99 }, "FOREIGN KEY" },
        { "the same test twice for a mutant", new MutantTestEntity { MutantResultId = 1, TestMemberId = Test }, "UNIQUE" },
        { "a test result for method 0", Result("x", 0), "FOREIGN KEY" },
        { "the same test result twice in a run", Result("a", Test), "UNIQUE" },
        { "the same attempt twice", Attempt(99), "UNIQUE" },
        { "the same attempt for a model and an agent", Attempt(99, AttemptKind.Agent), "UNIQUE" },
        { "an attempt of something else", Attempt(99, "Person"), "CHECK" },
        { "a step of a missing attempt", new AttemptStepEntity { AttemptId = 99, StepOrder = 1 }, "FOREIGN KEY" },
        { "the same test twice in an attempt", new AttemptTestEntity { AttemptId = 1, MemberId = Test }, "UNIQUE" },
        { "a method of a missing attempt", MemberOf(99), "FOREIGN KEY" },
        { "the same file twice", new FileEntity { CSharpProjectId = 1, FilePath = "src/A.cs" }, "UNIQUE" },
        {
            "the same type twice",
            new ObjectEntity { FileId = 1, Name = "Again", Kind = "class", Signature = "T:A" }, "UNIQUE"
        },
        { "the same method twice", Member(99, Type, "M:A.M"), "UNIQUE" },
        { "the same call twice", Call(Method), "UNIQUE" },
        { "the same call without a target twice", Call(null), "UNIQUE" },
        { "the metrics of a method twice", new CodeMetricEntity { MemberId = Method }, "UNIQUE" },
        { "metrics of nothing", new CodeMetricEntity(), "CHECK" },
        { "metrics of a type and a method", new CodeMetricEntity { ObjectId = Type, MemberId = Test }, "CHECK" },
        { "the same method twice in a selection", Chosen("Method", Method), "UNIQUE" },
        { "a chosen method without one", Chosen("Method"), "CHECK" },
        { "a chosen test without one", Chosen("Test", Method), "CHECK" },
        { "a group without a name", Chosen("TestGroup"), "CHECK" },
        { "something else that was chosen", Chosen("Class", Method, name: "A"), "CHECK" },
        { "a missing test of a group", new CandidateTestEntity { CandidateInventoryId = 1, TestMemberId = 99 }, "FOREIGN KEY" }
    };

    [Theory]
    [MemberData(nameof(Refused))]
    public async Task Add_WhatCannotBe_IsRefused(string what, object row, string constraint)
    {
        _db.Add(row);

        var error = await Assert.ThrowsAsync<DbUpdateException>(() => _db.SaveChangesAsync());

        Assert.True(error.InnerException!.Message.Contains(constraint), $"{what}: {error.InnerException.Message}");
    }

    /// <summary>What differs in one part of the key is another row.</summary>
    [Fact]
    public async Task Add_WhatOnlyLooksTheSame_IsSaved()
    {
        var repeated = Result("a", Test);
        repeated.RepeatNumber = 1;
        var otherFramework = Result("a", Test);
        otherFramework.TargetFramework = "net8.0";
        var ofAnAttempt = MemberOf(1);
        var withoutItem = Attempt(98);
        withoutItem.ExperimentMatrixWorkItemId = null;
        _db.AddRange(repeated, otherFramework, ofAnAttempt, withoutItem, Call(Test));

        await _db.SaveChangesAsync();

        Assert.Empty(await ReadAsync("SELECT \"table\" FROM pragma_foreign_key_check"));
    }

    /// <summary>A selection can have two tests of the same method, a group of tests, and a bug that has no method yet.</summary>
    [Fact]
    public async Task Selection_HoldsEveryKindOfSubject()
    {
        _db.Members.Add(Member(21, 2, "M:T.Y"));
        await _db.SaveChangesAsync();
        var group = Chosen("TestGroup", name: "date parsing");
        group.Tests = [new CandidateTestEntity { TestMemberId = Test }, new CandidateTestEntity { TestMemberId = 21 }];
        var bug = Chosen("Bug", name: "issue 7");
        _db.AddRange(Chosen("Test", Method, Test), Chosen("Test", Method, 21), group, bug);
        await _db.SaveChangesAsync();
        _db.CandidateMethods.Add(new CandidateMethodEntity { ExperimentRunId = 1, CandidateInventoryId = group.Id });
        _db.CandidateMethods.Add(new CandidateMethodEntity { ExperimentRunId = 1, CandidateInventoryId = bug.Id });
        await _db.SaveChangesAsync();
        _db.ChangeTracker.Clear();

        var chosen = (await _db.CandidateMethods.AsNoTracking().Include(x => x.CandidateInventory!.Tests)
                .OrderBy(x => x.Id).ToListAsync())
            .Select(x => x.ToDomain()).ToList();

        Assert.Equal([SubjectKind.Method, SubjectKind.TestGroup, SubjectKind.Bug], chosen.Select(x => x.SubjectKind));
        Assert.Equal([null, "date parsing", "issue 7"], chosen.Select(x => x.SubjectName));
        Assert.Equal([Test, 21], chosen[1].SubjectTestMemberIds.Order());
        Assert.Equal([Method, 0, 0], chosen.Select(x => x.MemberId));
        Assert.Equal([Method, null, null], chosen.Select(x => x.SubjectMemberId));

        // The tests of a group go with it, and a test that was chosen can't go.
        await _db.CandidateMethods.Where(x => x.CandidateInventoryId == group.Id).ExecuteDeleteAsync();
        await _db.CandidateInventory.Where(x => x.Id == group.Id).ExecuteDeleteAsync();
        Assert.Empty(await _db.CandidateTests.ToListAsync());
        await Assert.ThrowsAsync<SqliteException>(() => _db.Members.Where(x => x.Id == 21).ExecuteDeleteAsync());
    }

    [Fact]
    public async Task DeleteReport_LeavesNothingBehind()
    {
        await _db.CoverageReports.Where(x => x.Id == Report).ExecuteDeleteAsync();
        await _db.MutationTestingReports.Where(x => x.Id == Report).ExecuteDeleteAsync();

        foreach (var table in new[] { "object_coverages", "member_coverages", "coverage_gaps", "mutant_results", "mutant_tests" })
            Assert.Equal(["0"], await ReadAsync($"SELECT CAST(COUNT(*) AS TEXT) FROM {table}"));
        // A mutant is part of the code, and another report can have it too.
        Assert.Equal(1, await _db.Mutants.CountAsync());
    }

    [Fact]
    public async Task DeleteMethodOfAStudy_IsRefused()
    {
        var error = await Assert.ThrowsAsync<SqliteException>(() =>
            _db.Members.Where(x => x.Id == Method).ExecuteDeleteAsync());

        Assert.Contains("FOREIGN KEY", error.Message);
    }

    [Fact]
    public async Task DeleteMethod_LeavesItsMeasurementsWithoutOne()
    {
        // A test of an attempt is part of a study, so its method can't go.
        await _db.AttemptTests.ExecuteDeleteAsync();
        _db.Add(Mutant(2, Test));
        await _db.SaveChangesAsync();

        await _db.Members.Where(x => x.Id == Test).ExecuteDeleteAsync();

        _db.ChangeTracker.Clear();
        Assert.Null((await _db.TestResults.SingleAsync()).MethodId);
        Assert.Null((await _db.Mutants.SingleAsync(x => x.Id == 2)).MemberId);
        Assert.Empty(await _db.SourceTestMappings.ToListAsync());
        Assert.Equal(1, await _db.MutantResults.CountAsync());
        Assert.Empty(await _db.MutantTests.ToListAsync());
    }

    [Fact]
    public async Task Mutant_FindsItsMethodCoverageAndResultsByIds()
    {
        var rows = await ReadAsync("""
            SELECT member.name || '|' || coverage.line_rate || '|' || gap.line_number || '|' || result.outcome || '|' || project.file_path
            FROM mutants mutant
            JOIN members member ON member.id = mutant.member_id
            JOIN member_coverages coverage ON coverage.member_id = member.id
            JOIN coverage_gaps gap ON gap.member_coverage_id = coverage.id
            JOIN source_test_mappings link ON link.source_member_id = member.id
            JOIN test_results result ON result.method_id = link.test_member_id
            JOIN csharp_projects project ON project.id = result.test_project_id
            """);

        Assert.Equal(["M:A.M|0.5|4|Passed|tests/T.csproj"], rows);
    }

    private async Task SeedAsync()
    {
        _db.AddRange(
            new CSharpSolutionEntity { Id = 1, FilePath = "a.sln" },
            new CSharpProjectEntity { Id = 1, SolutionId = 1, FilePath = "src/A.csproj" },
            new CSharpProjectEntity { Id = 2, SolutionId = 1, FilePath = "tests/T.csproj", IsTestProject = true });
        await _db.SaveChangesAsync();
        _db.AddRange(
            new FileEntity { Id = 1, CSharpProjectId = 1, FilePath = "src/A.cs" },
            new FileEntity { Id = 2, CSharpProjectId = 2, FilePath = "tests/T.cs" });
        await _db.SaveChangesAsync();
        _db.AddRange(
            new ObjectEntity { Id = Type, FileId = 1, Name = "A", Kind = "class", Signature = "T:A" },
            new ObjectEntity { Id = 2, FileId = 2, Name = "T", Kind = "class", Signature = "T:T" });
        await _db.SaveChangesAsync();
        _db.AddRange(Member(Method, Type, "M:A.M"), Member(Test, 2, "M:T.X"));
        await _db.SaveChangesAsync();
        _db.AddRange(
            Call(Method), Call(null), new CodeMetricEntity { MemberId = Method },
            new SourceTestMappingEntity { Id = 1, SourceMemberId = Method, TestMemberId = Test, ResolverVersion = "1" },
            new TestRunEntity { Id = Run, RunId = "run" },
            new ExperimentRunEntity { Id = 1 });
        await _db.SaveChangesAsync();
        _db.AddRange(
            Result("a", Test),
            new CoverageReportEntity { Id = Report, TestRunId = Run, RunId = "run" },
            new MutationTestingReportEntity { Id = Report, TestRunId = Run },
            new CandidateMethodEntity
            {
                Id = Candidate, ExperimentRunId = 1,
                CandidateInventory = new CandidateInventoryEntity { ExperimentRunId = 1, SourceMemberId = Method }
            });
        await _db.SaveChangesAsync();
        _db.AddRange(
            new ObjectCoverageEntity { Id = 1, CoverageReportId = Report, ObjectId = Type, SourceOrdinal = 0 },
            Mutant(1, Method), MutantResult(1, 1),
            new ExperimentMatrixWorkItemEntity
                { Id = Item, ExperimentRunId = 1, CandidateMethodId = Candidate, MemberId = Method, StableKey = "k" });
        await _db.SaveChangesAsync();
        _db.AddRange(
            new MemberCoverageEntity
            {
                Id = 1, CoverageReportId = Report, ObjectCoverageId = 1, MemberId = Method, SourceOrdinal = 0,
                LineRate = 0.5
            },
            Attempt(1));
        await _db.SaveChangesAsync();
        _db.Add(new AttemptTestEntity { AttemptId = 1, TestName = "X", MemberId = Test, SourceTestMappingId = 1 });
        _db.Add(new MutantTestEntity { MutantResultId = 1, TestMemberId = Test, Killed = true });
        _db.Add(new CoverageGapEntity { MemberCoverageId = 1, LineNumber = 4, GapKind = "UncoveredLine" });
        await _db.SaveChangesAsync();
        _db.ChangeTracker.Clear();
    }

    private static CandidateInventoryEntity Chosen(string kind, int? method = null, int? test = null, string? name = null)
    {
        return new CandidateInventoryEntity
        {
            ExperimentRunId = 1, SubjectKind = kind, SourceMemberId = method, ExistingTestMemberId = test, SubjectName = name
        };
    }

    private static MemberEntity Member(int id, int type, string signature)
    {
        return new MemberEntity { Id = id, ObjectEntityId = type, Name = signature, Kind = "method", Signature = signature };
    }

    private static MemberEntity MemberOf(int attempt)
    {
        var member = Member(99, Type, "M:A.M");
        member.OriginKind = MemberOrigin.ToolAttempt;
        member.OriginAttemptId = attempt;
        return member;
    }

    private static InvocationEntity Call(int? target)
    {
        return new InvocationEntity
            { MemberId = Test, InvokedMemberId = target, FullString = "a.M()", Location = new Location(3, 0, 3, 5) };
    }

    private static TestResultEntity Result(string testId, int method)
    {
        return new TestResultEntity
        {
            TestRunId = Run, MethodId = method, TestProjectId = 2, TestAssembly = "T.dll", TargetFramework = "net10.0",
            TestId = testId, ResultFile = "a.trx", TestName = "T.X", Outcome = "Passed"
        };
    }

    private static MutantEntity Mutant(int id, int method)
    {
        return new MutantEntity
        {
            Id = id, MemberId = method, ContentHash = id.ToString()
        };
    }

    private static MutantResultEntity MutantResult(int id, int mutant)
    {
        return new MutantResultEntity
            { Id = id, MutationTestingReportId = Report, MutantId = mutant, StrykerMutantId = "7", Status = "Killed" };
    }

    private static AttemptEntity Attempt(int id, string kind = AttemptKind.Model)
    {
        return new AttemptEntity
        {
            Id = id, Kind = kind, CandidateMethodId = Candidate, ExperimentMatrixWorkItemId = Item, AttemptNumber = 1
        };
    }

    private async Task<List<string>> ReadAsync(string sql)
    {
        await using var command = _connection.CreateCommand();
        command.CommandText = sql;
        await using var reader = await command.ExecuteReaderAsync();
        var values = new List<string>();
        while (await reader.ReadAsync()) values.Add(reader.GetString(0));
        return values;
    }
}
