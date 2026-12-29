using TestMap.Models.Code;
using TestMap.Models.Configuration.Runtime;
using TestMap.Rules;
using TestMap.Services.TestExecution.Plan;

namespace TestMap.UnitTests.Rules;

public sealed class PlanRulesTests : IDisposable
{
    private const string A = "tests/A.Tests/A.Tests.csproj";
    private const string B = "tests/B.Tests/B.Tests.csproj";
    private const string C = "tests/C.Tests/C.Tests.csproj";
    private const string Library = "src/Library/Library.csproj";
    private const string Core = "src/Core/Core.csproj";

    private readonly string _repository = Directory.CreateTempSubdirectory("testmap-plan-").FullName;

    public void Dispose()
    {
        Directory.Delete(_repository, true);
    }

    [Fact]
    [Trait("Category", "Unit")]
    public void Tests_WithSolutionsThatHoldAll_TakesOneOfThem()
    {
        var input = Input(
            [Test(A), Test(B), Source(Library)],
            ("deep/All.sln", [A, B, Library]), ("Tests.sln", [A, B]), ("Some.sln", [A]));

        var (targets, answer) = PlanRules.TestTargets(input, NoCi);

        Assert.Equal("deep/All.sln", Assert.Single(targets).Path);
        Assert.Equal([A, B], targets[0].TestProjects);
        Assert.Equal((EnvironmentSources.ProjectFile, "deep/All.sln"), (answer.Source, answer.File));
    }

    [Fact]
    [Trait("Category", "Unit")]
    public void Tests_WithSolutionsThatHoldAll_PrefersTheOneThatTheCiTests()
    {
        var input = Input([Test(A), Source(Library)], ("All.sln", [A, Library]), ("Tests.sln", [A]));

        var (targets, answer) = PlanRules.TestTargets(input, Ci(("Tests.sln", [A])));

        Assert.Equal("Tests.sln", Assert.Single(targets).Path);
        Assert.Equal((EnvironmentSources.Ci, "build.yml", 9), (answer.Source, answer.File, answer.Line));
    }

    /// <summary>The CI's own first, then what it leaves out. No test project runs a second time.</summary>
    [Fact]
    [Trait("Category", "Unit")]
    public void Tests_WithoutOneSolutionForAll_RunsEachProjectOnce()
    {
        const string d = "tests/D.Tests/D.Tests.csproj", e = "tests/E.Tests/E.Tests.csproj";
        var input = Input(
            [Test(A), Test(B), Test(C), Test(d), Test(e)],
            ("One.sln", [A, B]), ("Two.sln", [B, C]), ("Three.sln", [d, e]));

        var (targets, answer) = PlanRules.TestTargets(input, Ci(("Two.sln", [B, C]), ("One.sln", [A, B])));

        // The second solution of the CI would run B again, so only its other project is taken.
        Assert.Equal(["Two.sln", A, "Three.sln"], targets.Select(x => x.Path));
        Assert.Equal([A, B, C, d, e], targets.SelectMany(x => x.TestProjects).Order(StringComparer.Ordinal));
        Assert.Contains("The job tests the first 2, and the rest is what it leaves out.", answer.Reason);
    }

    [Fact]
    [Trait("Category", "Unit")]
    public void Tests_WithoutACi_TakesTheLargestSolutionsFirst()
    {
        var input = Input(
            [Test(A), Test(B), Test(C)], ("One.sln", [A]), ("Three.sln", [C]), ("Two.sln", [A, B]));

        // A solution with a single test project is no better than the project.
        Assert.Equal(["Two.sln", C], PlanRules.TestTargets(input, NoCi).Targets.Select(x => x.Path));
    }

    [Theory]
    [Trait("Category", "Unit")]
    [InlineData(CoverageCollectorType.Coverlet, CoverageCollectorType.Unknown, CoverageCollectorType.Coverlet, EnvironmentSources.ProjectFile)]
    [InlineData(CoverageCollectorType.Unknown, CoverageCollectorType.Unknown, CoverageCollectorType.MicrosoftCodeCoverage, EnvironmentSources.Default)]
    [InlineData(CoverageCollectorType.Coverlet, CoverageCollectorType.MicrosoftCodeCoverage, CoverageCollectorType.MicrosoftCodeCoverage, EnvironmentSources.Ci)]
    // Without the package, coverlet finds nothing, whatever the CI asks for.
    [InlineData(CoverageCollectorType.Unknown, CoverageCollectorType.Coverlet, CoverageCollectorType.MicrosoftCodeCoverage, EnvironmentSources.Default)]
    public void CoverageTool_ComesFromTheCiThenThePackages(
        CoverageCollectorType package, CoverageCollectorType ci, CoverageCollectorType expected, string source)
    {
        var input = Input([Test(A, package)], ("All.sln", [A]));

        var (tools, answer) = PlanRules.CoverageTools(input, Ci(ci, ("All.sln", [A])));

        Assert.Equal((expected, source), (Assert.Single(tools).Value, answer.Source));
        Assert.NotEqual(expected, PlanRules.OtherTool(expected));
    }

    [Theory]
    [Trait("Category", "Unit")]
    [InlineData("tests/Directory.Build.props", "<Project><ItemGroup><PackageReference Include=\"Coverlet.Collector\" /></ItemGroup></Project>", true)]
    [InlineData("Directory.Packages.props", "<Project><ItemGroup><GlobalPackageReference Include=\"coverlet.collector\" /></ItemGroup></Project>", true)]
    [InlineData("Directory.Packages.props", "<Project><ItemGroup><PackageVersion Include=\"coverlet.collector\" Version=\"6.0.0\" /></ItemGroup></Project>", false)]
    [InlineData("Directory.Build.targets", "<Project><ItemGroup><PackageReference Update=\"coverlet.collector\" /></ItemGroup></Project>", false)]
    [InlineData("other/Directory.Build.props", "<Project><ItemGroup><PackageReference Include=\"coverlet.collector\" /></ItemGroup></Project>", false)]
    [InlineData("Directory.Build.props", "<Project>", false)]
    public void CoverageTool_FindsThePackageInAFileAboveTheProject(string file, string content, bool isFound)
    {
        var path = Path.Combine(_repository, file);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, content);

        var (tool, answer) = PlanRules.CoverageTool(Input([Test(A)]), NoCi, Test(A));

        Assert.Equal(isFound ? CoverageCollectorType.Coverlet : CoverageCollectorType.MicrosoftCodeCoverage, tool);
        Assert.Equal(isFound ? file : string.Empty, answer.File);
    }

    [Fact]
    [Trait("Category", "Unit")]
    public void CoverageTools_ThatDiffer_AreAllNamed()
    {
        var input = Input([Test(A, CoverageCollectorType.Coverlet), Test(B)], ("All.sln", [A, B]));

        var (_, answer) = PlanRules.CoverageTools(input, NoCi);

        Assert.Equal($"XPlat Code Coverage for {A}; Code Coverage;Format=Cobertura for {B}", answer.Value);
    }

    [Fact]
    [Trait("Category", "Unit")]
    public void Mutations_WithASolutionThatHoldsEverything_GoThroughIt()
    {
        var input = Input(
            [Test(A, references: [Library]), Source(Library, Core), Source(Core)],
            ("All.sln", [A, Library, Core]), ("Tests.sln", [A]));

        var targets = PlanRules.MutationTargets(input, [new TestTarget("Tests.sln", [A])]).Targets;

        Assert.Equal(("All.sln", 0), (Assert.Single(targets).Solution, targets[0].TestProjects.Count));
    }

    /// <summary>A project that several test projects reach is mutated once, and all of them try to notice.</summary>
    [Fact]
    [Trait("Category", "Unit")]
    public void Mutations_WithoutSuchASolution_TakeEachSourceProjectOnce()
    {
        var input = Input(
            [Test(A, references: [Library, B]), Test(B, references: [Core]), Source(Library, Core, "../other/X.csproj"), Source(Core)],
            ("One.sln", [A, Library]), ("Two.sln", [B, Core]));

        var targets = PlanRules.MutationTargets(input, []).Targets;

        Assert.Equal([(null, Core), (null, Library)], targets.Select(x => (x.Solution, x.SourceProject)));
        Assert.Equal([A, B], targets[0].TestProjects);
        Assert.Equal([A], targets[1].TestProjects);
    }

    [Fact]
    [Trait("Category", "Unit")]
    public void Mutations_WithoutASourceProject_AreNone()
    {
        var (targets, answer) = PlanRules.MutationTargets(Input([Test(A), Test(B)], ("One.sln", [A]), ("Two.sln", [B])), []);

        Assert.Empty(targets);
        Assert.Equal(PlanRules.Nothing, answer.Value);
    }

    [Fact]
    [Trait("Category", "Unit")]
    public void MutationOfOneMethod_NeedsItsOwnProject()
    {
        Assert.Equal((Library, A), (PlanRules.MutationSource(Library, true, A).Path, PlanRules.MutationSource(Library, true, A).TestProjects[0]));
        Assert.Contains(Library, Assert.Throws<InvalidOperationException>(() => PlanRules.MutationSource(Library, false, A)).Message);
        Assert.Throws<InvalidOperationException>(() => PlanRules.MutationSource(A, true, A));
    }

    /// <summary>The rule names the defaults.</summary>
    [Fact]
    [Trait("Category", "Unit")]
    public void TimeLimits_ComeFromTheConfigAndAreNeverEndless()
    {
        var limits = new StepLimitConfig();
        var steps = string.Join('\n', RuleCatalog.All.Single(x => x.Rule.Id == PlanRules.TimeLimitId).Rule.Steps);

        foreach (var step in new[] { PlanSteps.Build, PlanSteps.Tests, PlanSteps.TestsOther, PlanSteps.Merge, PlanSteps.Mutation })
            Assert.Contains($"{PlanRules.MinutesFor(step, limits)} by default", steps);
        Assert.Throws<InvalidOperationException>(
            () => PlanRules.MinutesFor(PlanSteps.Tests, new StepLimitConfig { TestMinutes = 0 }));
    }

    private static CiChoice NoCi => CiRules.Job(new EnvironmentInput
    {
        RepositoryDirectory = "/", Solutions = [], Projects = []
    });

    private CiChoice Ci(params (string Target, string[] Projects)[] commands)
    {
        return Ci(CoverageCollectorType.Unknown, commands);
    }

    private CiChoice Ci(CoverageCollectorType collector, params (string Target, string[] Projects)[] commands)
    {
        var job = new CiTestJob
        {
            Name = "test", System = "linux", SystemPlace = new CiPlace("build.yml", 3), RunsOnChanges = true,
            Commands = commands.Select((x, i) => new CiTestCommand
            {
                Place = new CiPlace("build.yml", 9 + i), Target = x.Target, Projects = x.Projects, Collector = collector
            }).ToList()
        };
        return NoCi with { Job = job, Command = job.Commands[0] };
    }

    private EnvironmentInput Input(CSharpProjectModel[] projects, params (string Path, string[] Projects)[] solutions)
    {
        return new EnvironmentInput
        {
            RepositoryDirectory = _repository,
            Solutions = solutions.Select(x => x.Path).ToList(),
            ProjectsIn = solutions.ToDictionary(x => x.Path, x => (IReadOnlyList<string>)x.Projects),
            Projects = projects
        };
    }

    private CSharpProjectModel Test(
        string path, CoverageCollectorType tool = CoverageCollectorType.Unknown, string[]? references = null)
    {
        return Project(path, true, tool, references ?? []);
    }

    private CSharpProjectModel Source(string path, params string[] references)
    {
        return Project(path, false, CoverageCollectorType.Unknown, references);
    }

    private CSharpProjectModel Project(string path, bool isTest, CoverageCollectorType tool, string[] references)
    {
        return new CSharpProjectModel(
            references.Select(x => Path.GetFullPath(Path.Combine(_repository, x))).ToList(), [], ["net8.0"],
            new ProjectBuildMetadataModel { IsTestProject = isTest, CoverageCollector = tool, BuildTargets = ["net8.0"] },
            filePath: Path.Combine(_repository, path));
    }
}
