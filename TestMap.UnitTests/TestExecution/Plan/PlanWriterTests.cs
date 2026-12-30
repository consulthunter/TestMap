using System.Text.Json;
using TestMap.Models.Code;
using TestMap.Models.Configuration.Runtime;
using TestMap.Rules;
using TestMap.Services.TestExecution.Plan;

namespace TestMap.UnitTests.TestExecution.Plan;

public sealed class PlanWriterTests
{
    private const string A = "tests/A.Tests/A.Tests.csproj";
    private const string B = "tests/B.Tests/B.Tests.csproj";
    private const string Library = "src/Library/Library.csproj";

    /// <summary>
    /// The script's own test reads the same file, so the two can't grow apart. Run with TESTMAP_UPDATE_DOCS=1 to write it
    /// again after a change that is meant.
    /// </summary>
    [Fact]
    [Trait("Category", "Unit")]
    public void ForRepository_WritesThisPlan()
    {
        var prepared = PlanWriter.ForRepository(
            "baseline_1", "/app/project",
            Environment(
                [new TestTarget("All.sln", [A, B])],
                [(A, CoverageCollectorType.Coverlet), (B, CoverageCollectorType.MicrosoftCodeCoverage)],
                [new MutationTarget(null, Library, [A, B])]),
            new StepLimitConfig(), 4);

        var path = Path.Combine(RepositoryRoot.Path, "TestMap.UnitTests", "Fixtures", "Plan", "plan.json");
        var plan = prepared.Plan.ToJson();
        if (System.Environment.GetEnvironmentVariable("TESTMAP_UPDATE_DOCS") == "1") File.WriteAllText(path, plan);
        Assert.Equal(File.ReadAllText(path).ReplaceLineEndings("\n"), plan);
    }

    [Fact]
    [Trait("Category", "Unit")]
    public void ForRepository_WithOneToolForAll_TestsTheSolutionAsAWhole()
    {
        var prepared = PlanWriter.ForRepository(
            "r", "/app/project",
            Environment(
                [new TestTarget("All.sln", [A, B])],
                [(A, CoverageCollectorType.Coverlet), (B, CoverageCollectorType.Coverlet)],
                [new MutationTarget("All.sln", string.Empty, [])]),
            new StepLimitConfig(), 0);

        Assert.Equal("All.sln", Assert.Single(prepared.Tests).Path);
        var stryker = Words(prepared, PlanSteps.Mutation);
        Assert.StartsWith("dotnet stryker --solution /app/project/All.sln --target-framework net8.0 --disable-bail -r html", stryker);
        // Without a setting, Stryker decides itself.
        Assert.DoesNotContain("--concurrency", stryker);
    }

    [Fact]
    [Trait("Category", "Unit")]
    public void ForMethod_MutatesTheSourceProjectFromItsOwnFolder()
    {
        var prepared = PlanWriter.ForMethod(
            "attempt_1", "/app/project", A, "net8.0", CoverageCollectorType.Coverlet,
            PlanRules.MutationSource(Library, true, A), new StepLimitConfig { MutationMinutes = 7 }, 3);

        Assert.False(prepared.Plan.Steps.ContainsKey(PlanSteps.Build));
        var command = Assert.Single(prepared.Plan.Commands(PlanSteps.Mutation));
        Assert.Equal(("src/Library", 7), (command.Folder, command.LimitMinutes));
        Assert.Equal(
            "dotnet stryker --test-project /app/project/tests/A.Tests/A.Tests.csproj --target-framework net8.0 --disable-bail --concurrency 3 " +
            "-r html -r markdown -r json --output /app/project/mutation/Library_attempt_1",
            Words(prepared, PlanSteps.Mutation));
        Assert.Contains(" --framework net8.0", Words(prepared, PlanSteps.Tests));
    }

    /// <summary>
    /// Without this, the SDK merges the coverage of the test projects in the order in which they end, and the number of
    /// branches changes from run to run (#129).
    /// </summary>
    [Fact]
    [Trait("Category", "Unit")]
    public void EveryTestRun_KeepsTheCoverageFileOfEachProject()
    {
        var plan = PlanWriter.ForRepository(
            "r", "/app/project",
            Environment([new TestTarget("All.sln", [A])], [(A, CoverageCollectorType.Coverlet)], [new MutationTarget(null, Library, [A])]),
            new StepLimitConfig(), 0).Plan;

        Assert.All(plan.Steps.SelectMany(x => x.Value), x => Assert.Equal(
            x.Command[1].Word == "test" ? ["VSTEST_DISABLE_ARTIFACTS_POSTPROCESSING=1"] : [],
            x.Environment.Select(y => $"{y.Key}={y.Value}")));
    }

    [Fact]
    [Trait("Category", "Unit")]
    public void OnWindows_EveryPathOfACommandIsAWindowsPath()
    {
        var prepared = PlanWriter.ForMethod(
            "attempt_1", @"C:\app\project", A, null, CoverageCollectorType.MicrosoftCodeCoverage, null, new StepLimitConfig(), 0);

        Assert.Equal(
            @"dotnet test C:\app\project\tests\A.Tests\A.Tests.csproj --collect:Code Coverage;Format=Cobertura --logger " +
            @"trx;LogFilePrefix=A.Tests_default_Code_Coverage_Format_Cobertura --results-directory C:\app\project\coverage",
            Words(prepared, PlanSteps.Tests));
        Assert.False(prepared.Plan.Steps.ContainsKey(PlanSteps.Mutation));
    }

    /// <summary>Two reports with one name would be one.</summary>
    [Fact]
    [Trait("Category", "Unit")]
    public void Mutations_OfProjectsWithTheSameName_LeaveTheirOwnReports()
    {
        var prepared = PlanWriter.ForRepository(
            "r", "/app/project",
            Environment(
                [new TestTarget(A, [A])], [(A, CoverageCollectorType.Coverlet)],
                [new MutationTarget(null, "one/Core.csproj", [A]), new MutationTarget(null, "two/core.csproj", [A])]),
            new StepLimitConfig(), 0);

        Assert.Equal(["Core_r", "core_r_2"], prepared.Mutations.Select(x => x.Report));
    }

    [Fact]
    [Trait("Category", "Unit")]
    public void Files_HoldTheScriptThatIsInTheRepository()
    {
        var script = File.ReadAllText(Path.Combine(RepositoryRoot.Path, "TestMap", "Docker", "runner", RunnerFiles.Script));

        Assert.Equal(script.ReplaceLineEndings("\n"), RunnerFiles.ReadScript().ReplaceLineEndings("\n"));
        Assert.Contains($"PLAN_VERSION = {new RunPlan("/", new Dictionary<string, IReadOnlyList<PlanCommand>>()).Version}\n",
            RunnerFiles.ReadScript().ReplaceLineEndings("\n"));
    }

    private static string Words(PreparedPlan prepared, string step)
    {
        return string.Join(' ', prepared.Plan.Commands(step)[0].Command);
    }

    private static RepositoryEnvironment Environment(
        IReadOnlyList<TestTarget> tests, (string Project, CoverageCollectorType Tool)[] tools, IReadOnlyList<MutationTarget> mutations)
    {
        return new RepositoryEnvironment
        {
            Answers = [new EnvironmentAnswer(EnvironmentRules.TargetFrameworkId, "net8.0", "", "", null, "")],
            Configuration = "Release",
            Filter = "Category!=Slow",
            Choices = new PlanChoices(tests, tools.ToDictionary(x => x.Project, x => x.Tool), mutations, [])
        };
    }
}
