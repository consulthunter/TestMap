using System.Text;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Text;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using TestMap.App;
using TestMap.Experiments.Measurement;
using TestMap.Models;
using TestMap.Models.Code;
using TestMap.Models.Configuration;
using TestMap.Persistence.Ef;
using TestMap.Persistence.Ef.Entities;
using TestMap.Persistence.Ef.Repositories.Code;
using TestMap.Persistence.Ef.Repositories.Testing;
using TestMap.Services.StaticAnalysis;
using TestMap.Services.StaticAnalysis.Enrichment;
using TestMap.Services.TestExecution.Collection;
using TestMap.UnitTests.Experiment.Execution;
using CSharpSolutionModel = TestMap.Models.Code.CSharpSolutionModel;

namespace TestMap.UnitTests.StaticAnalysis;

/// <summary>
/// A row without an attempt is never changed or removed by one (#117). These run the whole analysis of the
/// repository, change its files as an attempt does, and run the analysis that follows an attempt.
/// </summary>
[Trait("Category", "Unit")]
public sealed class AttemptRowsTests : IAsyncLifetime
{
    private const string Production = """
                                      namespace Shop;
                                      public interface IPrice { int Of(int count); }
                                      public class Price : IPrice
                                      {
                                          public int Of(int count) => Twice(count);
                                          private int Twice(int count) => count * 2;
                                      }
                                      """;

    private const string Tests = """
                                 using Xunit;
                                 namespace Shop.Tests;
                                 public class PriceTests
                                 {
                                     private int _count = 1;

                                     [Fact]
                                     public void Of_One()
                                     {
                                         IPrice price = new Price();
                                         Assert.Equal(2, price.Of(_count));
                                         Assert.Equal(2, price.Of(_count));
                                     }

                                     [Fact]
                                     public void Of_Nothing()
                                     {
                                     }
                                 }
                                 """;

    private const string NewTest = """
                                       [Fact]
                                       public void Of_Three()
                                       {
                                           Assert.Equal(6, new Price().Of(3));
                                           Assert.Equal(6, new Price().Of(3));
                                       }

                                   """;

    /// <summary>The tables that describe the repository.</summary>
    private static readonly string[] Tables =
    [
        "projects", "csharp_solutions", "csharp_projects", "solution_projects", "project_references", "files", "objects", "members", "invocations",
        "code_metrics", "test_smells", "test_assertion_strengths", "source_test_mappings",
        "source_test_mapping_trace_steps"
    ];

    private AnalyzedRepository _repository = null!;

    private TestMapDbContext Db => _repository.Db;

    public async Task InitializeAsync()
    {
        _repository = await AnalyzedRepository.CreateAsync(Production, Tests);
    }

    public async Task DisposeAsync()
    {
        await _repository.DisposeAsync();
    }

    [Fact]
    public async Task TheCollection_FillsEveryTable()
    {
        var rows = await ReadAsync();

        Assert.All(Tables.Except(["projects"]), x => Assert.Contains(rows, row => row.Table == x));
    }

    /// <summary>An experiment analyzes the repository once more before the first attempt.</summary>
    [Fact]
    public async Task ASecondCollection_ChangesNoRow()
    {
        var before = await ReadAsync();

        await _repository.CollectAsync();

        Assert.Equal(before, await ReadAsync());
    }

    public static TheoryData<string> Attempts => ["one test above the others", "a test that is changed", "a new file",
        "production code", "a test taken away"];

    [Theory]
    [MemberData(nameof(Attempts))]
    public async Task Attempt_LeavesEveryRowOfTheRepository(string what)
    {
        var before = await ReadAsync();
        switch (what)
        {
            case "one test above the others":
                _repository.SetFiles(WithNewTest());
                break;
            case "a test that is changed":
                _repository.SetFiles(Tests.Replace("Assert.Equal(2, price.Of(_count));", "Assert.NotNull(price);"));
                break;
            case "a new file":
                _repository.SetFiles(Tests, more: ("NewTests.cs", $"using Xunit;\nnamespace Shop.Tests;\npublic class NewTests\n{{\n{NewTest}}}"));
                break;
            case "production code":
                _repository.SetFiles(WithNewTest(), Production.Replace("count * 2", "count + count")
                    .Replace("public class Price", "public sealed class Price"));
                break;
            case "a test taken away":
                _repository.SetFiles(Tests.Replace("Of_Nothing", "Of_Something"));
                break;
        }

        await _repository.AnalyzeAttemptAsync(1);
        await _repository.AnalyzeAttemptAsync(2);

        var after = await ReadAsync();
        Assert.Empty(before.Except(after));
        Assert.NotEmpty(after.Except(before));
    }

    [Fact]
    public async Task Attempt_ThatChangesNothing_AddsNoRow()
    {
        var before = await ReadAsync();

        await _repository.AnalyzeAttemptAsync(1);

        Assert.Equal(before, await ReadAsync());
    }

    /// <summary>What moved a line down is a call that the repository already has.</summary>
    [Fact]
    public async Task Attempt_AddsOnlyTheCallsOfItsOwnTest()
    {
        var before = await Db.Invocations.CountAsync();
        _repository.SetFiles(WithNewTest());

        await _repository.AnalyzeAttemptAsync(1);
        var one = await Db.Invocations.CountAsync();
        await _repository.AnalyzeAttemptAsync(2);

        var test = await TestOf(1);
        Assert.Equal(await Db.Invocations.CountAsync(x => x.MemberId == test), one - before);
        Assert.Equal(2 * (one - before), await Db.Invocations.CountAsync() - before);
        Assert.True(one > before);
    }

    [Fact]
    public async Task TwoAttempts_WithATestOfTheSameName_HaveTheirOwnRows()
    {
        _repository.SetFiles(WithNewTest());
        await _repository.AnalyzeAttemptAsync(1);
        await _repository.AnalyzeAttemptAsync(2);

        int[] tests = [await TestOf(1), await TestOf(2)];

        Assert.NotEqual(tests[0], tests[1]);
        foreach (var test in tests)
        {
            Assert.NotNull(await Db.CodeMetrics.SingleOrDefaultAsync(x => x.MemberId == test));
            Assert.NotNull(await Db.TestAssertionStrengths.SingleOrDefaultAsync(x => x.MemberId == test));
            Assert.NotEmpty(await Db.TestSmells.Where(x => x.MemberId == test).ToListAsync());
            Assert.NotEmpty(await Db.SourceTestMappings.Where(x => x.TestMemberId == test).ToListAsync());
        }
    }

    [Fact]
    public async Task ATypeAndFileOfAnAttempt_SayWhichAttempt()
    {
        _repository.SetFiles(Tests, more: ("NewTests.cs", $"using Xunit;\nnamespace Shop.Tests;\npublic class NewTests\n{{\n{NewTest}}}"));
        await _repository.AnalyzeAttemptAsync(1);
        await _repository.AnalyzeAttemptAsync(2);

        var files = await Db.Files.Where(x => x.FilePath.EndsWith("NewTests.cs")).ToListAsync();
        var types = await Db.Objects.Where(x => x.Name == "NewTests").ToListAsync();

        Assert.Equal([1, 2], files.Select(x => x.OriginAttemptId));
        Assert.Equal([1, 2], types.Select(x => x.OriginAttemptId));
        Assert.Equal(files.Select(x => x.Id), types.Select(x => x.FileId));
        Assert.All(types, x => Assert.Single(Db.CodeMetrics.Where(metric => metric.ObjectId == x.Id)));
    }

    /// <summary>An overload has the name of the repository's test, and only the lines tell their smells apart.</summary>
    [Fact]
    public async Task ASmellOfTheRepository_IsNotGivenToAnAttemptsOverload()
    {
        _repository.SetFiles(Tests.Replace("    private int _count = 1;", """
                                                                  private int _count = 1;

                                                                  [Theory]
                                                                  [InlineData(1)]
                                                                  public void Of_Nothing(int count)
                                                                  {
                                                                      Assert.Equal(count * 2, new Price().Of(count));
                                                                  }
                                                              """));
        var ofRepository = await (
            from smell in Db.TestSmells
            join member in Db.Members on smell.MemberId equals member.Id
            where member.Name == "Of_Nothing"
            select smell.SmellName).ToListAsync();

        await _repository.AnalyzeAttemptAsync(1);

        var overload = await TestOf(1);
        Assert.NotEmpty(ofRepository);
        Assert.DoesNotContain(
            await Db.TestSmells.Where(x => x.MemberId == overload).Select(x => x.SmellName).ToListAsync(),
            ofRepository.Contains);
    }

    /// <summary>A test that only changed isn't a new one, and two attempts never share a test.</summary>
    [Fact]
    public async Task Analyze_FindsTheTestThatTheAttemptAdded_AndMarksOnlyThat()
    {
        _repository.SetFiles(WithNewTest().Replace("Assert.Equal(2, price.Of(_count));", "Assert.NotNull(price);"));

        var ofFirst = Assert.Single((await _repository.AnalyzeAttemptAsync(1)).Added);
        var ofSecond = Assert.Single((await _repository.AnalyzeAttemptAsync(2)).Added);

        Assert.Equal(("Of_Three", "Of_Three"), (ofFirst.Name, ofSecond.Name));
        Assert.Equal(1, (await Db.Members.SingleAsync(x => x.Id == ofFirst.MemberId)).OriginAttemptId);
        Assert.Equal(2, (await Db.Members.SingleAsync(x => x.Id == ofSecond.MemberId)).OriginAttemptId);
        Assert.NotNull(ofFirst.Assertions);
        Assert.Equal(
            [ofFirst.MemberId, ofSecond.MemberId],
            await Db.Members.Where(x => x.IsGenerated).Select(x => x.Id).Order().ToListAsync());
    }

    /// <summary>The attempts changed one test and added another, each in the same way.</summary>
    [Fact]
    public async Task AResult_GoesToTheAttemptsVersionOfATest()
    {
        _repository.SetFiles(WithNewTest().Replace("IPrice price = new Price();", "Price price = new Price();"));
        await _repository.AnalyzeAttemptAsync(1);
        await _repository.AnalyzeAttemptAsync(2);
        var coverage = Directory.CreateDirectory(Path.Combine(Path.GetDirectoryName(_repository.SolutionPath)!, "coverage")).FullName;
        await File.WriteAllTextAsync(Path.Combine(coverage, "a.trx"), $"""
            <TestRun xmlns="http://microsoft.com/schemas/VisualStudio/TeamTest/2010"><Results>
            {string.Concat(new[] { "Of_One", "Of_Nothing", "Of_Three" }.Select(x =>
                $"<UnitTestResult testId=\"{x}\" testName=\"Shop.Tests.PriceTests.{x}\" outcome=\"Passed\" duration=\"00:00:01\" />"))}
            </Results></TestRun>
            """);

        Assert.Equal([MemberOrigin.ToolAttempt + 2, MemberOrigin.Baseline, MemberOrigin.ToolAttempt + 2],
            await OriginsAsync(MemberAnalysisOrigin.ToolAttempt(2)));
        Assert.Equal([MemberOrigin.Baseline, MemberOrigin.Baseline, null], await OriginsAsync(null));

        async Task<List<string?>> OriginsAsync(MemberAnalysisOrigin? attempt)
        {
            var (results, _) = await new CollectTestResultsService(_repository.Context, Db).CollectAsync("run", "date", attempt);
            var origins = await Db.Members.ToDictionaryAsync(x => x.Id, x => x.OriginKind + x.OriginAttemptId);
            return results.Select(x => x.MethodId is { } id ? origins[id] : null).ToList();
        }
    }

    // ─── helpers ─────────────────────────────────────────────────────────────

    private static string WithNewTest()
    {
        return Tests.Replace("    private int _count = 1;\n", $"    private int _count = 1;\n\n{NewTest}");
    }

    private Task<int> TestOf(int attempt)
    {
        return Db.Members.Where(x => x.OriginAttemptId == attempt && x.IsTestMember).Select(x => x.Id).SingleAsync();
    }

    private async Task<List<(string Table, string Row)>> ReadAsync()
    {
        var rows = new List<(string, string)>();
        foreach (var table in Tables)
        {
            await using var command = _repository.Connection.CreateCommand();
            command.CommandText = $"SELECT * FROM \"{table}\" ORDER BY rowid";
            await using var reader = await command.ExecuteReaderAsync();
            while (await reader.ReadAsync())
            {
                var row = new StringBuilder();
                for (var i = 0; i < reader.FieldCount; i++) row.Append($"{reader.GetName(i)}={reader.GetValue(i)}; ");
                rows.Add((table, row.ToString()));
            }
        }

        return rows;
    }
}
