using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using TestMap.App;
using TestMap.Experiments.Measurement;
using TestMap.Experiments.Selection;
using TestMap.Generation;
using TestMap.Models;
using TestMap.Models.Code;
using TestMap.Models.Experiment;
using TestMap.Persistence.Ef;
using TestMap.Persistence.Ef.Entities.Code;
using TestMap.Persistence.Ef.Repositories.Testing;
using TestMap.Services.StaticAnalysis;
using TestMap.Services.StaticAnalysis.Enrichment;

namespace TestMap.UnitTests.Measurement;

/// <summary>
/// What is read from the code of a patch, and which of its tests count as new.
/// </summary>
public sealed class PatchAnalysisTests : IAsyncLifetime
{
    private static readonly string TestProject = Path.GetFullPath("tests/Tests.csproj");
    private static readonly string Production = Path.GetFullPath("src/App.csproj");

    private readonly SqliteConnection _connection = new(TestDatabase.WithoutParents);
    private readonly CapturingAnalyzeProjectService _analyze = new();
    private readonly CapturingCodeMetricsService _metrics = new();
    private readonly CapturingTestSmellService _smells = new();
    private TestMapDbContext _database = null!;

    public async Task InitializeAsync()
    {
        await _connection.OpenAsync();
        _database = new TestMapDbContext(new DbContextOptionsBuilder<TestMapDbContext>().UseSqlite(_connection).Options);
        await _database.Database.EnsureCreatedAsync();
    }

    public async Task DisposeAsync()
    {
        await _database.DisposeAsync();
        await _connection.DisposeAsync();
    }

    [Fact]
    [Trait("Category", "Unit")]
    public async Task Analyze_WithoutTheTestProject_DoesNothing()
    {
        Assert.Same(PatchCode.Unknown, await Service(1).AnalyzeAsync(TestProject, MemberAnalysisOrigin.ToolAttempt(123)));

        Assert.Empty(_analyze.Calls);
        Assert.Empty(_metrics.Calls);
        Assert.Empty(_smells.Calls);
    }

    [Theory]
    [Trait("Category", "Unit")]
    [InlineData(42, 1)]
    [InlineData(0, 0)]
    public async Task Analyze_ReadsEveryProjectOnce_AndMetricsAndSmellsOfTheTests(int projectId, int smells)
    {
        var origin = MemberAnalysisOrigin.LlmAttempt(123);

        await Service(projectId, MakeProject(TestProject, [Production]), MakeProject(Production)).AnalyzeAsync(TestProject, origin);

        Assert.Equal([Production, TestProject], _analyze.Calls.Select(x => x.FilePath));
        Assert.Equal([origin], _analyze.MappingRefreshes);
        Assert.Equal(TestProject, Assert.Single(_metrics.Calls).FilePath);
        Assert.Equal([origin], _metrics.Origins);
        Assert.Equal(smells, _smells.Calls.Count);
    }

    /// <summary>
    /// Only the first is new. The others: a test that was there, this attempt's version of it, one that an earlier attempt left
    /// in the database, one that this analysis didn't see, and a method that isn't a test.
    /// </summary>
    [Theory]
    [Trait("Category", "Unit")]
    [InlineData(MemberOrigin.LlmAttempt)]
    [InlineData(MemberOrigin.ToolAttempt)]
    public async Task NewTests_AreThoseThatTheAttemptAdded(string lane)
    {
        var file = new FileEntity { CSharpProjectId = 1, FilePath = "FooTests.cs" };
        _database.Files.Add(file);
        await _database.SaveChangesAsync();
        var type = new ObjectEntity { FileId = file.Id, Name = "FooTests", Kind = "class", IsTestObject = true };
        _database.Objects.Add(type);
        await _database.SaveChangesAsync();
        var added = Test("New", lane, 5);
        MemberEntity[] others =
        [
            Test("Old", MemberOrigin.Baseline, null), Test("Old", lane, 5), Test("New", lane, 4), Test("Gone", lane, 5),
            Test("Helper", lane, 5)
        ];
        others[^1].IsTestMember = false;
        _database.Members.AddRange([added, .. others]);
        await _database.SaveChangesAsync();
        var seen = new[] { added.Id, others[0].Id, others[1].Id, others[2].Id, others[4].Id }.ToHashSet();

        var found = await Service(1).FindNewTestsAsync(new MemberAnalysisOrigin(lane, 5), seen, CancellationToken.None);

        Assert.Equal((added.Id, "New"), (Assert.Single(found).MemberId, found[0].Name));
        Assert.Equal([added.Id], await _database.Members.Where(x => x.IsGenerated).Select(x => x.Id).ToListAsync());

        MemberEntity Test(string name, string kind, int? attempt)
        {
            return new MemberEntity
            {
                ObjectEntityId = type.Id, Name = name, Signature = $"{name}()", Kind = "method", IsTestMember = true,
                Location = new Location(2, 4, 2, 20), OriginKind = kind, OriginAttemptId = attempt
            };
        }
    }

    private PatchAnalysis Service(int projectId, params CSharpProjectModel[] projects)
    {
        var project = new ProjectModel() { DbId = projectId };
        foreach (var x in projects) project.Projects.Add(x);
        return new PatchAnalysis(
            new ProjectContext(project), _database, _analyze, _metrics, _smells, new TestAssertionStrengthRepository(_database));
    }

    internal static CandidateMethodContext MakeContext(string testProjectPath) => new()
    {
        Method = new CandidateMethod { Id = 1, MemberId = 10, MethodName = "M", Signature = "void M()" },
        MethodSignature          = "void M()",
        ContainingClass          = "C",
        TestNamespace            = "Tests",
        TestClassName            = "CTests",
        TestFilePath             = "tests/CTests.cs",
        SourceFilePath           = "src/C.cs",
        SourceLocation           = new CandidateSourceLocation(),
        SourceProjectPath        = Path.GetFullPath("src/App.csproj"),
        TestProjectPath          = testProjectPath,
        TargetBuildFramework     = "net10.0",
        SolutionFilePath         = "App.sln",
        ExampleTest              = string.Empty,
        TestClass                = string.Empty,
        TestFileContents         = string.Empty,
        TestSupportContext       = string.Empty,
        TestFramework            = "xUnit",
        TestDependencies         = string.Empty,
        CoverageGapSummary       = string.Empty
    };

    private static CSharpProjectModel MakeProject(string filePath, List<string>? references = null) =>
        new(
            projectReferences: references ?? [],
            documentFilePaths: [],
            buildTargets: [],
            filePath: filePath);

    // ─── Test doubles ─────────────────────────────────────────────────────────

    private sealed class CapturingAnalyzeProjectService : IAnalyzeProjectService
    {
        public List<CSharpProjectModel> Calls { get; } = [];

        public Task AnalyzeProjectAsync(
            CSharpProjectModel analysisProject,
            Dictionary<string, int>? sharedMemberIds = null,
            MemberAnalysisOrigin? origin = null)
        {
            Calls.Add(analysisProject);
            return Task.CompletedTask;
        }

        public List<MemberAnalysisOrigin> MappingRefreshes { get; } = [];

        public Task RefreshSourceTestMappingsAsync(
            IReadOnlyCollection<int> observedMemberIds,
            MemberAnalysisOrigin origin,
            CancellationToken cancellationToken = default)
        {
            MappingRefreshes.Add(origin);
            return Task.CompletedTask;
        }
    }

    private sealed class CapturingCodeMetricsService : ICodeMetricsService
    {
        public List<CSharpProjectModel> Calls { get; } = [];
        public List<MemberAnalysisOrigin?> Origins { get; } = [];

        public Task CollectCodeMetricsAsync(
            CSharpSolutionModel analysisSolution,
            MemberAnalysisOrigin? origin = null,
            CancellationToken cancellationToken = default) =>
            Task.CompletedTask;

        public Task CollectCodeMetricsAsync(
            CSharpProjectModel analysisProject,
            MemberAnalysisOrigin? origin = null,
            CancellationToken cancellationToken = default)
        {
            Origins.Add(origin);
            Calls.Add(analysisProject);
            return Task.CompletedTask;
        }
    }

    private sealed class CapturingTestSmellService : ITestSmellService
    {
        public List<string> Calls { get; } = [];
        public List<MemberAnalysisOrigin?> Origins { get; } = [];

        public Task<IReadOnlyList<FoundSmell>> CollectAsync(
            string solutionOrProjectPath,
            MemberAnalysisOrigin? origin = null,
            CancellationToken cancellationToken = default)
        {
            Origins.Add(origin);
            Calls.Add(solutionOrProjectPath);
            return Task.FromResult<IReadOnlyList<FoundSmell>>([]);
        }
    }
}
