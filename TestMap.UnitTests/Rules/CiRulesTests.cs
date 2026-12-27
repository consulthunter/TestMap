using TestMap.Models.Code;
using TestMap.Rules;

namespace TestMap.UnitTests.Rules;

public sealed class CiRulesTests
{
    private const string First = "tests/A.Tests/A.Tests.csproj";
    private const string Second = "tests/B.Tests/B.Tests.csproj";

    private static readonly string Repository = Path.Combine(Path.GetTempPath(), "testmap-ci-rules");

    [Fact]
    [Trait("Category", "Unit")]
    public void Job_ThatLeavesOutTestProjects_IsFollowedCountedAndWarnedAbout()
    {
        const string third = "tests/C.Tests/C.Tests.csproj";
        var unread = Command(third) with { Projects = [], Problem = "it stands in a loop" };

        var environment = EnvironmentRules.Decide(Input(
            [Job("unit", Command(Second) with { Configuration = "Release" }, unread)], First, Second, third));

        Assert.Equal("Release", environment.Configuration);
        Assert.Equal([First, third], environment.NotRunByCi);
        Assert.StartsWith("The job unit runs 1 of 3 test projects.", environment.Answers[0].Reason);
        var count = environment.Answers[1];
        Assert.Equal(CiRules.TestProjectsId, count.Question);
        Assert.Equal("1 of 3", count.Value);
        Assert.Equal(EnvironmentSources.Ci, count.Source);
        Assert.Equal("build.yml", count.File);
        Assert.Equal(9, count.Line);
        Assert.Equal(
            $"The job leaves out {First}, {third}. The baseline runs every test project, with the job's settings. " +
            "Not read: build.yml, line 9: it stands in a loop.",
            count.Reason);
        Assert.Contains("The CI job unit runs only 1 of 3 test projects.", environment.Warning);
        Assert.Contains(third, environment.Warning);
    }

    [Fact]
    [Trait("Category", "Unit")]
    public void Job_ThatRunsNoFoundTestProject_IsNotFollowed()
    {
        var environment = EnvironmentRules.Decide(Input([Job("samples", Command("samples/S.csproj"))], First, Second));

        Assert.Equal(CiRules.NoJob, environment.Answers[0].Value);
        Assert.Equal(
            "build.yml, line 9: the job runs none of the test projects that TestMap found.",
            environment.Answers[0].Reason);
        Assert.Equal("0 of 2", environment.Answers[1].Value);
        Assert.Equal(EnvironmentSources.Default, environment.Answers[1].Source);
        Assert.Null(environment.Warning);
    }

    [Fact]
    [Trait("Category", "Unit")]
    public void Job_ThatRunsMoreTestProjects_WinsOverOneOnLinux()
    {
        var some = Job("some", Command(First));
        var all = Job("all", Command(First), Command(Second)) with { System = "windows", RunsOnChanges = false };

        var environment = EnvironmentRules.Decide(Input([some, all], First, Second));

        Assert.Equal("all", environment.Answers[0].Value);
        Assert.Equal("2 of 2", environment.Answers[1].Value);
        Assert.Null(environment.Warning);
    }

    [Fact]
    [Trait("Category", "Unit")]
    public void Job_WithACommandForEachProject_IsFollowed()
    {
        var choice = CiRules.Job(Input(
            [Job("test", Command(First) with { Filter = "Category!=Slow" }, Command(Second))], First, Second));

        Assert.Equal("test", choice.Answer.Value);
        Assert.Equal(EnvironmentSources.Ci, choice.Answer.Source);
        Assert.Equal("build.yml", choice.Answer.File);
        Assert.Equal(9, choice.Answer.Line);
        Assert.Empty(choice.Filter);
        Assert.Contains("different filters", choice.Answer.Reason);
    }

    /// <summary>Each job is better than the one after it, for the reason that its name gives.</summary>
    [Fact]
    [Trait("Category", "Unit")]
    public void Job_OfSeveral_IsTheFirstInTheOrderOfTheRule()
    {
        var best = Job("best", Command(First) with { Framework = "net10.0" }) with
        {
            Sdks = ["10.0.x"], SdkPlace = new CiPlace("build.yml", 5)
        };
        List<CiTestJob> ordered =
        [
            best,
            best with { Name = "older sdk", Sdks = ["10.0.100"] },
            best with { Name = "older framework", Commands = [Command(First) with { Framework = "net8.0" }] },
            best with { Name = "no sdk", Sdks = [] },
            best with { Name = "filter", Commands = [Command(First) with { Filter = "Category!=Slow" }] },
            best with { Name = "condition", HasOpenCondition = true },
            best with { Name = "release", RunsOnChanges = false },
            best with { Name = "windows", System = "windows" }
        ];

        while (ordered.Count > 0)
        {
            Assert.Equal(ordered[0].Name, CiRules.Job(Input(Enumerable.Reverse(ordered).ToList(), First)).Answer.Value);
            ordered.RemoveAt(0);
        }
    }

    [Fact]
    [Trait("Category", "Unit")]
    public void Job_WithoutOne_GivesTheProblemsAndThenTheNotes()
    {
        var input = new EnvironmentInput
        {
            RepositoryDirectory = Repository,
            Solutions = ["Sample.sln"],
            Projects = [Project(First)],
            Ci = new CiReading(
                [Job("test", Command(First) with { Projects = [], Problem = "it stands in a loop" })],
                Enumerable.Range(1, 7).Select(x => $"Note {x}.").ToList())
        };

        Assert.Equal(
            "build.yml, line 9: it stands in a loop. Note 1. Note 2. Note 3. Note 4. Note 5. And 2 more.",
            CiRules.Job(input).Answer.Reason);
    }

    [Theory]
    [Trait("Category", "Unit")]
    [InlineData("10.0.x", "8.0.x", "10.0.x", "9.0.x")]
    [InlineData("8.x", "8.0.x", "8.x")]
    [InlineData("8.0.4xx", "8.0.4xx", "8.0.303")]
    [InlineData("8.0.x", "8.0.x", "8.0.404")]
    [InlineData("")]
    public void NewestSdk_ComparesTheVersionsAsWritten(string expected, params string[] versions)
    {
        Assert.Equal(expected, CiRules.NewestSdk(versions));
    }

    private static CiTestJob Job(string name, params CiTestCommand[] commands)
    {
        return new CiTestJob
        {
            Name = name,
            System = "linux",
            SystemPlace = new CiPlace("build.yml", 3),
            RunsOnChanges = true,
            Commands = commands
        };
    }

    private static CiTestCommand Command(string project)
    {
        return new CiTestCommand { Place = new CiPlace("build.yml", 9), Projects = [project] };
    }

    private static EnvironmentInput Input(IReadOnlyList<CiTestJob> jobs, params string[] projects)
    {
        return new EnvironmentInput
        {
            RepositoryDirectory = Repository,
            Solutions = ["Sample.sln"],
            Projects = projects.Select(Project).ToList(),
            Ci = new CiReading(jobs, [])
        };
    }

    private static CSharpProjectModel Project(string file)
    {
        return new CSharpProjectModel(
            [], [], ["net8.0", "net10.0"],
            new ProjectBuildMetadataModel { IsTestProject = true, BuildTargets = ["net8.0", "net10.0"] },
            filePath: Path.Combine(Repository, file));
    }
}
