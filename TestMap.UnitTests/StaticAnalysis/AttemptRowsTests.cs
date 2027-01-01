using System.Text;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Text;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using TestMap.Services.Measurement;
using TestMap.App;
using TestMap.Models;
using TestMap.Models.Code;
using TestMap.Models.Configuration;
using TestMap.Persistence.Ef;
using TestMap.Persistence.Ef.Entities;
using TestMap.Persistence.Ef.Repositories.Code;
using TestMap.Persistence.Ef.Repositories.Testing;
using TestMap.Services.Experiment.Execution;
using TestMap.Services.StaticAnalysis;
using TestMap.Services.StaticAnalysis.Enrichment;
using TestMap.Services.TestExecution.Collection;
using TestMap.UnitTests.Experiment.Execution;
using CSharpSolutionModel = TestMap.Models.Code.CSharpSolutionModel;
using TestMap.UnitTests.TestExecution.Images;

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

    private static readonly List<MetadataReference> References =
        ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!)
        .Split(Path.PathSeparator)
        .Where(x => Path.GetFileName(x) is var name &&
                    (name.StartsWith("System.") || name.StartsWith("xunit.") || name is "netstandard.dll" or "mscorlib.dll"))
        .Select(x => (MetadataReference)MetadataReference.CreateFromFile(x))
        .ToList();

    private readonly TemporaryGitRepository _repository = new();
    private readonly SqliteConnection _connection = new("Data Source=:memory:");
    private readonly ChangingWorkspace _workspace = new();
    private TestMapDbContext _db = null!;
    private ProjectContext _context = null!;

    public async Task InitializeAsync()
    {
        await _connection.OpenAsync();
        _db = NewDb();
        await _db.Database.MigrateAsync();
        await TestDatabase.AddAttemptsAsync(_db);
        _db.Projects.Add(new ProjectEntity
        {
            Id = 1, Owner = "owner", RepoName = "repo", DirectoryPath = Folder, ContentHash = "project"
        });
        await _db.SaveChangesAsync();

        foreach (var path in new[] { SolutionPath, SourceProject, TestProject })
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            await File.WriteAllTextAsync(path, string.Empty);
        }

        _context = new ProjectContext(new ProjectModel(config: new TestMapConfig())
        {
            DbId = 1,
            DirectoryPath = Folder,
            Solutions = [new CSharpSolutionModel(projects: [SourceProject, TestProject], filePath: SolutionPath)],
            Projects = [Project(SourceProject, []), Project(TestProject, [SourceProject])]
        });
        SetFiles(Tests);
        _repository.Commit("src/Price.cs", "tests/PriceTests.cs");
        await CollectAsync();
    }

    public async Task DisposeAsync()
    {
        await _db.DisposeAsync();
        await _connection.DisposeAsync();
        _repository.Dispose();
    }

    private string Folder => _repository.Directory;
    private string SolutionPath => Path.Combine(Folder, "Shop.sln");
    private string SourceProject => Path.Combine(Folder, "src", "Shop.csproj");
    private string TestProject => Path.Combine(Folder, "tests", "Shop.Tests.csproj");
    private string TestFile => Path.Combine(Folder, "tests", "PriceTests.cs");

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

        await CollectAsync();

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
                SetFiles(WithNewTest());
                break;
            case "a test that is changed":
                SetFiles(Tests.Replace("Assert.Equal(2, price.Of(_count));", "Assert.NotNull(price);"));
                break;
            case "a new file":
                SetFiles(Tests, more: ("NewTests.cs", $"using Xunit;\nnamespace Shop.Tests;\npublic class NewTests\n{{\n{NewTest}}}"));
                break;
            case "production code":
                SetFiles(WithNewTest(), Production.Replace("count * 2", "count + count")
                    .Replace("public class Price", "public sealed class Price"));
                break;
            case "a test taken away":
                SetFiles(Tests.Replace("Of_Nothing", "Of_Something"));
                break;
        }

        await AnalyzeAttemptAsync(1);
        await AnalyzeAttemptAsync(2);

        var after = await ReadAsync();
        Assert.Empty(before.Except(after));
        Assert.NotEmpty(after.Except(before));
    }

    [Fact]
    public async Task Attempt_ThatChangesNothing_AddsNoRow()
    {
        var before = await ReadAsync();

        await AnalyzeAttemptAsync(1);

        Assert.Equal(before, await ReadAsync());
    }

    /// <summary>What moved a line down is a call that the repository already has.</summary>
    [Fact]
    public async Task Attempt_AddsOnlyTheCallsOfItsOwnTest()
    {
        var before = await _db.Invocations.CountAsync();
        SetFiles(WithNewTest());

        await AnalyzeAttemptAsync(1);
        var one = await _db.Invocations.CountAsync();
        await AnalyzeAttemptAsync(2);

        var test = await TestOf(1);
        Assert.Equal(await _db.Invocations.CountAsync(x => x.MemberId == test), one - before);
        Assert.Equal(2 * (one - before), await _db.Invocations.CountAsync() - before);
        Assert.True(one > before);
    }

    [Fact]
    public async Task TwoAttempts_WithATestOfTheSameName_HaveTheirOwnRows()
    {
        SetFiles(WithNewTest());
        await AnalyzeAttemptAsync(1);
        await AnalyzeAttemptAsync(2);

        int[] tests = [await TestOf(1), await TestOf(2)];

        Assert.NotEqual(tests[0], tests[1]);
        foreach (var test in tests)
        {
            Assert.NotNull(await _db.CodeMetrics.SingleOrDefaultAsync(x => x.MemberId == test));
            Assert.NotNull(await _db.TestAssertionStrengths.SingleOrDefaultAsync(x => x.MemberId == test));
            Assert.NotEmpty(await _db.TestSmells.Where(x => x.MemberId == test).ToListAsync());
            Assert.NotEmpty(await _db.SourceTestMappings.Where(x => x.TestMemberId == test).ToListAsync());
        }
    }

    [Fact]
    public async Task ATypeAndFileOfAnAttempt_SayWhichAttempt()
    {
        SetFiles(Tests, more: ("NewTests.cs", $"using Xunit;\nnamespace Shop.Tests;\npublic class NewTests\n{{\n{NewTest}}}"));
        await AnalyzeAttemptAsync(1);
        await AnalyzeAttemptAsync(2);

        var files = await _db.Files.Where(x => x.FilePath.EndsWith("NewTests.cs")).ToListAsync();
        var types = await _db.Objects.Where(x => x.Name == "NewTests").ToListAsync();

        Assert.Equal([1, 2], files.Select(x => x.OriginAttemptId));
        Assert.Equal([1, 2], types.Select(x => x.OriginAttemptId));
        Assert.Equal(files.Select(x => x.Id), types.Select(x => x.FileId));
        Assert.All(types, x => Assert.Single(_db.CodeMetrics.Where(metric => metric.ObjectId == x.Id)));
    }

    /// <summary>An overload has the name of the repository's test, and only the lines tell their smells apart.</summary>
    [Fact]
    public async Task ASmellOfTheRepository_IsNotGivenToAnAttemptsOverload()
    {
        SetFiles(Tests.Replace("    private int _count = 1;", """
                                                                  private int _count = 1;

                                                                  [Theory]
                                                                  [InlineData(1)]
                                                                  public void Of_Nothing(int count)
                                                                  {
                                                                      Assert.Equal(count * 2, new Price().Of(count));
                                                                  }
                                                              """));
        var ofRepository = await (
            from smell in _db.TestSmells
            join member in _db.Members on smell.MemberId equals member.Id
            where member.Name == "Of_Nothing"
            select smell.SmellName).ToListAsync();

        await AnalyzeAttemptAsync(1);

        var overload = await TestOf(1);
        Assert.NotEmpty(ofRepository);
        Assert.DoesNotContain(
            await _db.TestSmells.Where(x => x.MemberId == overload).Select(x => x.SmellName).ToListAsync(),
            ofRepository.Contains);
    }

    /// <summary>A test that only changed isn't a new one, and two attempts never share a test.</summary>
    [Fact]
    public async Task Analyze_FindsTheTestThatTheAttemptAdded_AndMarksOnlyThat()
    {
        SetFiles(WithNewTest().Replace("Assert.Equal(2, price.Of(_count));", "Assert.NotNull(price);"));

        var ofFirst = Assert.Single(await AnalyzeAttemptAsync(1));
        var ofSecond = Assert.Single(await AnalyzeAttemptAsync(2));

        Assert.Equal(("Of_Three", "Of_Three"), (ofFirst.Name, ofSecond.Name));
        Assert.Equal(1, (await _db.Members.SingleAsync(x => x.Id == ofFirst.MemberId)).OriginAttemptId);
        Assert.Equal(2, (await _db.Members.SingleAsync(x => x.Id == ofSecond.MemberId)).OriginAttemptId);
        Assert.NotNull(ofFirst.Assertions);
        Assert.Equal(
            [ofFirst.MemberId, ofSecond.MemberId],
            await _db.Members.Where(x => x.IsGenerated).Select(x => x.Id).Order().ToListAsync());
    }

    /// <summary>The attempts changed one test and added another, each in the same way.</summary>
    [Fact]
    public async Task AResult_GoesToTheAttemptsVersionOfATest()
    {
        SetFiles(WithNewTest().Replace("IPrice price = new Price();", "Price price = new Price();"));
        await AnalyzeAttemptAsync(1);
        await AnalyzeAttemptAsync(2);
        var coverage = Directory.CreateDirectory(Path.Combine(Folder, "coverage")).FullName;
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
            var (results, _) = await new CollectTestResultsService(_context, _db).CollectAsync("run", "date", attempt);
            var origins = await _db.Members.ToDictionaryAsync(x => x.Id, x => x.OriginKind + x.OriginAttemptId);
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
        return _db.Members.Where(x => x.OriginAttemptId == attempt && x.IsTestMember).Select(x => x.Id).SingleAsync();
    }

    private TestMapDbContext NewDb()
    {
        return new TestMapDbContext(new DbContextOptionsBuilder<TestMapDbContext>().UseSqlite(_connection).Options);
    }

    private AnalyzeProjectService Analysis()
    {
        return new AnalyzeProjectService(
            _context,
            new ProjectStructureRepository(_db, new CSharpSolutionRepository(_db), new CSharpProjectRepository(_db)),
            new FileRepository(_db),
            new ObjectRepository(_db),
            new MemberRepository(_db),
            new InvocationRepository(_db),
            _workspace,
            new SourceTestMappingRefreshService(
                _context, _db, new RoslynSourceTestTraceService(_context, _db, _workspace)),
            new TestAssertionStrengthRepository(_db));
    }

    private CodeMetricsService Metrics()
    {
        return new CodeMetricsService(
            _context, new FileRepository(_db), new ObjectRepository(_db), new MemberRepository(_db),
            new CodeMetricRepository(_db), _db, _workspace);
    }

    private TestSmellService Smells()
    {
        return new TestSmellService(_context, _db, new TestSmellRepository(_db), _workspace);
    }

    private async Task CollectAsync()
    {
        var analysis = Analysis();
        var ids = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var project in _context.Project.Projects) await analysis.AnalyzeProjectAsync(project, ids);
        await analysis.RefreshSourceTestMappingsAsync(ids.Values, MemberAnalysisOrigin.Baseline());
        await Metrics().CollectCodeMetricsAsync(_context.Project.Solutions[0]);
        await Smells().CollectAsync(SolutionPath);
    }

    private async Task<IReadOnlyList<PatchTest>> AnalyzeAttemptAsync(int attempt)
    {
        return await new PatchAnalysis(_context, _db, Analysis(), Metrics(), Smells(), new TestAssertionStrengthRepository(_db))
            .AnalyzeAsync(TestProject, MemberAnalysisOrigin.ToolAttempt(attempt));
    }

    private async Task<List<(string Table, string Row)>> ReadAsync()
    {
        var rows = new List<(string, string)>();
        foreach (var table in Tables)
        {
            await using var command = _connection.CreateCommand();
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

    private void SetFiles(string tests, string production = Production, (string Name, string Code)? more = null)
    {
        // The analysis reads the code from the workspace, and git reads which lines are new.
        _repository.Write("src/Price.cs", production);
        _repository.Write("tests/PriceTests.cs", tests);
        if (more != null) _repository.Write($"tests/{more.Value.Name}", more.Value.Code);

        var source = ProjectId.CreateNewId();
        var test = ProjectId.CreateNewId();
        _workspace.Solution = new AdhocWorkspace().CurrentSolution
            .AddProject(Info(source, "Shop", SourceProject, []))
            .AddProject(Info(test, "Shop.Tests", TestProject, [new ProjectReference(source)]))
            .AddDocument(DocumentId.CreateNewId(source), "Price.cs", SourceText.From(production),
                filePath: Path.Combine(Folder, "src", "Price.cs"))
            .AddDocument(DocumentId.CreateNewId(test), "PriceTests.cs", SourceText.From(tests), filePath: TestFile);
        if (more is var (name, code))
            _workspace.Solution = _workspace.Solution.AddDocument(
                DocumentId.CreateNewId(test), name, SourceText.From(code),
                filePath: Path.Combine(Folder, "tests", name));

        ProjectInfo Info(ProjectId id, string name, string path, IEnumerable<ProjectReference> projects)
        {
            return ProjectInfo.Create(
                id, VersionStamp.Create(), name, name, LanguageNames.CSharp, path,
                compilationOptions: new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary),
                parseOptions: CSharpParseOptions.Default.WithLanguageVersion(LanguageVersion.Latest),
                projectReferences: projects, metadataReferences: References);
        }
    }

    private static CSharpProjectModel Project(string path, List<string> references)
    {
        return new CSharpProjectModel(
            projectReferences: references,
            documentFilePaths: [],
            buildTargets: ["net10.0"],
            buildMetadata: new ProjectBuildMetadataModel
            {
                DefaultBuildTarget = "net10.0",
                TestFrameworks = references.Count > 0 ? ["xUnit"] : []
            },
            filePath: path);
    }

    private sealed class ChangingWorkspace : IStaticAnalysisWorkspace
    {
        public Solution Solution { get; set; } = null!;

        public IReadOnlyList<string> WorkspaceFailures => [];

        public void ClearWorkspaceFailures()
        {
        }

        public Task<Solution> OpenSolutionAsync(string solutionPath, CancellationToken cancellationToken = default)
        {
            return Task.FromResult(Solution);
        }

        public Task<Project> OpenProjectAsync(string projectPath, CancellationToken cancellationToken = default)
        {
            return Task.FromResult(Solution.Projects.Single(x => x.FilePath == projectPath));
        }

        public Task<Project> RefreshProjectAsync(string projectPath, CancellationToken cancellationToken = default)
        {
            return OpenProjectAsync(projectPath, cancellationToken);
        }
    }
}
