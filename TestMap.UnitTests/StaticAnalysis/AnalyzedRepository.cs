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
/// A repository with one file of code and one of tests, whose code is analyzed as in a run: with the compiler, and into a
/// database. An attempt is other files.
/// </summary>
internal sealed class AnalyzedRepository : IAsyncDisposable
{
    private static readonly List<MetadataReference> References =
        ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!)
        .Split(Path.PathSeparator)
        .Where(x => Path.GetFileName(x) is var name &&
                    (name.StartsWith("System.") || name.StartsWith("xunit.") || name is "netstandard.dll" or "mscorlib.dll"))
        .Select(x => (MetadataReference)MetadataReference.CreateFromFile(x))
        .ToList();

    private readonly string _folder = Directory.CreateTempSubdirectory("testmap-attempt-").FullName;
    private readonly ChangingWorkspace _workspace = new();
    private readonly string _production;
    private TestMapDbContext _db = null!;
    private ProjectContext _context = null!;

    private AnalyzedRepository(string production)
    {
        _production = production;
    }

    public SqliteConnection Connection { get; } = new("Data Source=:memory:");
    public TestMapDbContext Db => _db;
    public ProjectContext Context => _context;
    public string SolutionPath => Path.Combine(_folder, "Shop.sln");
    public string SourceFile => Path.Combine(_folder, "src", "Price.cs");
    public string SourceProject => Path.Combine(_folder, "src", "Shop.csproj");
    public string TestProject => Path.Combine(_folder, "tests", "Shop.Tests.csproj");
    public string TestFile => Path.Combine(_folder, "tests", "PriceTests.cs");

    public static async Task<AnalyzedRepository> CreateAsync(string production, string tests)
    {
        var repository = new AnalyzedRepository(production);
        await repository.InitializeAsync(tests);
        return repository;
    }

    private async Task InitializeAsync(string tests)
    {
        await Connection.OpenAsync();
        _db = NewDb();
        await _db.Database.MigrateAsync();
        await TestDatabase.AddAttemptsAsync(_db);
        _db.Projects.Add(new ProjectEntity
        {
            Id = 1, Owner = "owner", RepoName = "repo", DirectoryPath = _folder, ContentHash = "project"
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
            DirectoryPath = _folder,
            Solutions = [new CSharpSolutionModel(projects: [SourceProject, TestProject], filePath: SolutionPath)],
            Projects = [Project(SourceProject, []), Project(TestProject, [SourceProject])]
        });
        SetFiles(tests);
        await CollectAsync();
    }

    public async ValueTask DisposeAsync()
    {
        await _db.DisposeAsync();
        await Connection.DisposeAsync();
        Directory.Delete(_folder, true);
    }

    private TestMapDbContext NewDb()
    {
        return new TestMapDbContext(new DbContextOptionsBuilder<TestMapDbContext>().UseSqlite(Connection).Options);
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

    public async Task CollectAsync()
    {
        var analysis = Analysis();
        var ids = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var project in _context.Project.Projects) await analysis.AnalyzeProjectAsync(project, ids);
        await analysis.RefreshSourceTestMappingsAsync(ids.Values, MemberAnalysisOrigin.Baseline());
        await Metrics().CollectCodeMetricsAsync(_context.Project.Solutions[0]);
        await Smells().CollectAsync(SolutionPath);
    }

    public PatchAnalysis AttemptAnalysis()
    {
        return new PatchAnalysis(_context, _db, Analysis(), Metrics(), Smells(), new TestAssertionStrengthRepository(_db));
    }

    public Task<PatchCode> AnalyzeAttemptAsync(int attempt)
    {
        return AttemptAnalysis().AnalyzeAsync(TestProject, MemberAnalysisOrigin.ToolAttempt(attempt));
    }

    /// <summary>What the checkout has from now on.</summary>
    public void SetFiles(string tests, string? production = null, (string Name, string Code)? more = null)
    {
        var source = ProjectId.CreateNewId();
        var test = ProjectId.CreateNewId();
        _workspace.Solution = new AdhocWorkspace().CurrentSolution
            .AddProject(Info(source, "Shop", SourceProject, []))
            .AddProject(Info(test, "Shop.Tests", TestProject, [new ProjectReference(source)]))
            .AddDocument(DocumentId.CreateNewId(source), "Price.cs", SourceText.From(production ?? _production),
                filePath: SourceFile)
            .AddDocument(DocumentId.CreateNewId(test), "PriceTests.cs", SourceText.From(tests), filePath: TestFile);
        if (more is var (name, code))
            _workspace.Solution = _workspace.Solution.AddDocument(
                DocumentId.CreateNewId(test), name, SourceText.From(code),
                filePath: Path.Combine(_folder, "tests", name));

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
