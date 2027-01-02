using TestMap.Experiments.Rules;
using TestMap.Models.Code;
using TestMap.Rules;

namespace TestMap.UnitTests.Rules;

public sealed class EnvironmentRulesTests : IDisposable
{
    private const string Workflow = "build.yml";

    private static readonly CiTestCommand Command = new() { Place = new CiPlace(Workflow, 9) };

    private static readonly CiTestJob Job = new()
    {
        Name = "test",
        System = "linux",
        SystemPlace = new CiPlace(Workflow, 3),
        SdkPlace = new CiPlace(Workflow, 6),
        RunsOnChanges = true,
        Commands = [Command]
    };

    /// <summary>What TestMap decides by itself, also when it follows a CI job.</summary>
    private static readonly string[] NotFromCi =
    [
        EnvironmentRules.RuntimeId, PlanRules.CoverageToolId, PlanRules.MutationTargetsId, ImageRules.ImageId,
        ImageRules.DotNetId
    ];

    private readonly string _repository = Directory.CreateTempSubdirectory("testmap-environment-").FullName;

    [Fact]
    [Trait("Category", "Unit")]
    public void Decide_WithNothingInTheRepository_AnswersEveryQuestionWithItsDefault()
    {
        var environment = EnvironmentRules.Decide(Input());

        Assert.All(environment.Answers, answer =>
        {
            Assert.Equal(EnvironmentSources.Default, answer.Source);
            Assert.Empty(answer.File);
            Assert.Null(answer.Line);
            Assert.NotEmpty(answer.Reason);
        });
        Assert.False(environment.RequiresWindows);
        Assert.Null(environment.TargetFramework);
        Assert.Empty(environment.Choices.Tests);
    }

    /// <summary>
    /// Each environment rule has one answer, under its own name and in the page's order. The last five are
    /// asked elsewhere, once something runs.
    /// </summary>
    [Fact]
    [Trait("Category", "Unit")]
    public void Decide_AnswersTheQuestionsOfTheEnvironmentRules()
    {
        var environment = EnvironmentRules.Decide(Input());

        Assert.Equal(
            RuleCatalog.All.Where(x => x.Rule.Group == RuleGroup.Environment).SkipLast(6).Select(x => x.Rule.Id),
            environment.Answers.Select(x => x.Question));
    }

    [Fact]
    [Trait("Category", "Unit")]
    public void Decide_WithACiJob_TakesItBeforeTheFilesAndTheDefaults()
    {
        var project = Project("tests/A.Tests/A.Tests.csproj", ["net8.0", "net9.0"]);

        var environment = EnvironmentRules.Decide(Input(
            Job with
            {
                Sdks = ["9.0.x"],
                Commands = [Command with { Framework = "net8.0", Configuration = "Release", Filter = "Category!=Slow" }]
            },
            project));

        Assert.All(environment.Answers.Where(x => !NotFromCi.Contains(x.Question)), answer =>
        {
            Assert.Equal(EnvironmentSources.Ci, answer.Source);
            Assert.Equal(Workflow, answer.File);
        });
        Assert.Equal(3, Answer(environment, EnvironmentRules.OperatingSystemId).Line);
        Assert.Equal("9.0.x", Answer(environment, EnvironmentRules.SdkId).Value);
        Assert.Equal(6, Answer(environment, EnvironmentRules.SdkId).Line);
        Assert.Equal("net8.0", environment.TargetFramework);
        Assert.Equal("Release", environment.Configuration);
        Assert.Equal("Category!=Slow", environment.Filter);
        var command = Answer(environment, EnvironmentRules.TestCommandId);
        Assert.Equal(9, command.Line);
        Assert.Equal(
            "dotnet test Sample.sln --framework net8.0 --configuration Release --filter \"Category!=Slow\"",
            command.Value);
    }

    /// <summary>A CI on Windows or macOS alone is no reason to need it. The reason says that Linux is a try.</summary>
    [Theory]
    [Trait("Category", "Unit")]
    [InlineData("windows", false, "linux", "The CI tests only on Windows (build.yml, line 3), so this is a try.")]
    [InlineData("windows", true, "windows", "The job runs on Windows, and A.Tests.csproj sets UseWPF.")]
    [InlineData("macos", false, "linux", "The CI tests only on macOS (build.yml, line 3), so this is a try.")]
    [InlineData("", false, "linux", "The system of the CI job can't be told (build.yml, line 3).")]
    [InlineData("linux", true, "linux", "The job runs on Linux.")]
    public void OperatingSystem_WithACiJob_TriesLinuxFirst(string ci, bool needsWindows, string expected, string reason)
    {
        var project = Project("A.Tests.csproj", ["net10.0"]);
        if (needsWindows)
        {
            project.BuildMetadata.WindowsRequirement = WindowsRequirementType.Required;
            project.BuildMetadata.WindowsRequirementReason = "sets UseWPF";
        }

        var environment = EnvironmentRules.Decide(Input(Job with { System = ci }, project));

        var answer = Answer(environment, EnvironmentRules.OperatingSystemId);
        Assert.Equal(expected, answer.Value);
        Assert.EndsWith(reason, answer.Reason);
    }

    [Theory]
    [Trait("Category", "Unit")]
    [InlineData(false, EnvironmentSources.Ci, "10.0.x")]
    [InlineData(true, EnvironmentSources.GlobalJson, "8.0.100")]
    public void Sdk_WithSeveralInTheCi_LetsTheGlobalJsonPick(bool hasGlobalJson, string source, string value)
    {
        if (hasGlobalJson)
            File.WriteAllText(Path.Combine(_repository, "global.json"), """{ "sdk": { "version": "8.0.100" } }""");

        var environment = EnvironmentRules.Decide(Input(
            Job with { Sdks = ["8.0.x", "10.0.x"] },
            Project("A.Tests.csproj", ["net10.0"])));

        var answer = Answer(environment, EnvironmentRules.SdkId);
        Assert.Equal(source, answer.Source);
        Assert.Equal(value, answer.Value);
        Assert.Contains("8.0.x, 10.0.x", answer.Reason);
    }

    [Fact]
    [Trait("Category", "Unit")]
    public void TargetFramework_OfTheCiThatAProjectDoesNotList_FallsBackAndSaysSo()
    {
        var environment = EnvironmentRules.Decide(Input(
            Job with { Commands = [Command with { Framework = "net6.0" }] },
            Project("A.Tests.csproj", ["net10.0"])));

        var answer = Answer(environment, EnvironmentRules.TargetFrameworkId);
        Assert.Equal("net10.0", answer.Value);
        Assert.Equal(EnvironmentSources.ProjectFile, answer.Source);
        Assert.Contains("The CI job tests net6.0, which not every test project lists (build.yml, line 9).", answer.Reason);
    }

    [Theory]
    [Trait("Category", "Unit")]
    [InlineData(WindowsRequirementType.Unknown, false)]
    [InlineData(WindowsRequirementType.NotRequired, false)]
    [InlineData(WindowsRequirementType.LikelyRequired, true)]
    [InlineData(WindowsRequirementType.Required, true)]
    public void OperatingSystem_WithProjectRequirement_ReturnsExpectedSystem(
        WindowsRequirementType requirement,
        bool windows)
    {
        var project = Project("src/App/App.csproj", ["net10.0"], isTest: false);
        project.BuildMetadata.WindowsRequirement = requirement;
        project.BuildMetadata.WindowsRequirementReason = "sets UseWPF";
        project.BuildMetadata.WindowsRequirementLine = 4;

        var environment = EnvironmentRules.Decide(Input(project, Project("A.Tests.csproj", ["net10.0"])));

        Assert.Equal(windows, environment.RequiresWindows);
        var answer = Answer(environment, EnvironmentRules.OperatingSystemId);
        Assert.Equal(windows ? EnvironmentRules.Windows : EnvironmentRules.Linux, answer.Value);
        if (!windows) return;
        Assert.Equal(EnvironmentSources.ProjectFile, answer.Source);
        Assert.Equal("src/App/App.csproj", answer.File);
        Assert.Equal(4, answer.Line);
        Assert.Equal("The project sets UseWPF.", answer.Reason);
    }

    [Fact]
    [Trait("Category", "Unit")]
    public void Sdk_WithGlobalJson_NamesTheVersionAndItsLine()
    {
        File.WriteAllText(
            Path.Combine(_repository, "global.json"),
            """
            {
              // Some repositories comment on it.
              "sdk": {
                "version": "8.0.100",
                "rollForward": "latestFeature"
              }
            }
            """);

        var answer = Answer(EnvironmentRules.Decide(Input()), EnvironmentRules.SdkId);

        Assert.Equal("8.0.100", answer.Value);
        Assert.Equal(EnvironmentSources.GlobalJson, answer.Source);
        Assert.Equal("global.json", answer.File);
        Assert.Equal(4, answer.Line);
        Assert.Contains("latestFeature", answer.Reason);
    }

    [Theory]
    [Trait("Category", "Unit")]
    [InlineData("""{ "msbuild-sdks": { "Some.Sdk": "1.0.0" } }""")]
    [InlineData("not json")]
    public void Sdk_WithGlobalJsonThatNamesNoVersion_IsTheNewestInTheImage(string content)
    {
        File.WriteAllText(Path.Combine(_repository, "global.json"), content);

        var answer = Answer(EnvironmentRules.Decide(Input()), EnvironmentRules.SdkId);

        Assert.Equal(EnvironmentRules.NewestInImage, answer.Value);
        Assert.Equal(EnvironmentSources.Default, answer.Source);
    }

    /// <summary>The rule on the runtime rests on this line of the images.</summary>
    [Fact]
    [Trait("Category", "Unit")]
    public void Runtime_TheImagesRollForwardToTheNewest()
    {
        var images = Directory.GetFiles(Path.Combine(RepositoryRoot.Path, "TestMap", "Docker"), "Dockerfile",
                SearchOption.AllDirectories)
            .Where(x => File.ReadAllText(x).Contains("FROM mcr.microsoft.com/dotnet/") &&
                        // Nothing runs in the image with the agents itself.
                        !File.ReadAllText(x).Contains("FROM scratch"))
            .ToList();

        Assert.Equal(3, images.Count);
        Assert.All(images, image => Assert.Contains("DOTNET_ROLL_FORWARD=latestMajor", File.ReadAllText(image)));
    }

    [Fact]
    [Trait("Category", "Unit")]
    public void TargetFramework_WithSharedFrameworks_IsTheNewestSharedOne()
    {
        var first = Project("tests/A.Tests/A.Tests.csproj", ["net8.0", "net10.0"]);
        first.BuildMetadata.BuildTargetsLine = 3;
        var environment = EnvironmentRules.Decide(Input(
            first,
            Project("tests/B.Tests/B.Tests.csproj", ["net6.0", "net8.0", "net10.0", "net48"]),
            Project("src/Library/Library.csproj", ["netstandard2.0"], isTest: false)));

        Assert.Equal("net10.0", environment.TargetFramework);
        var answer = Answer(environment, EnvironmentRules.TargetFrameworkId);
        Assert.Equal("tests/A.Tests/A.Tests.csproj", answer.File);
        Assert.Equal(3, answer.Line);
        Assert.Equal("The newest framework that all 2 test projects list.", answer.Reason);
        Assert.Equal(
            "dotnet test Sample.sln --framework net10.0",
            Answer(environment, EnvironmentRules.TestCommandId).Value);
    }

    /// <summary>
    /// What the tests run as, then what the build takes for that, then the newest. An integration test asks the build itself.
    /// </summary>
    [Theory]
    [Trait("Category", "Unit")]
    [InlineData("net9.0", "net472;net8.0;net9.0;net10.0", "net9.0")]
    [InlineData("net9.0", "net472;net8.0;net10.0", "net8.0")]
    [InlineData("net9.0", "net462;net472", "net472")]
    [InlineData("net472", "net461;net462;net46", "net462")]
    [InlineData(EnvironmentRules.EveryFramework, "net472;net8.0;net10.0", "net10.0")]
    [InlineData("net9.0", "", "")]
    public void ProjectFramework_FollowsTheTests(string ofTests, string listed, string expected)
    {
        var frameworks = listed.Split(';', StringSplitOptions.RemoveEmptyEntries).ToList();

        Assert.Equal(expected, EnvironmentRules.ProjectFramework(new CSharpProjectModel([], [], frameworks), ofTests));
    }

    [Fact]
    [Trait("Category", "Unit")]
    public void TargetFramework_WithNoSharedFramework_GivesNone()
    {
        var environment = EnvironmentRules.Decide(Input(
            Project("A.Tests.csproj", ["net8.0"]),
            Project("B.Tests.csproj", ["net10.0"])));

        Assert.Null(environment.TargetFramework);
        Assert.Equal(EnvironmentRules.EveryFramework, Answer(environment, EnvironmentRules.TargetFrameworkId).Value);
        Assert.Equal("dotnet test Sample.sln", Answer(environment, EnvironmentRules.TestCommandId).Value);
    }

    [Fact]
    [Trait("Category", "Unit")]
    public void TargetFramework_PrefersTheProjectFileToWhatTheWorkspaceLoaded()
    {
        var project = new CSharpProjectModel(
            [], [], ["net6.0"],
            new ProjectBuildMetadataModel { IsTestProject = true, BuildTargets = ["net8.0", "net10.0"] },
            filePath: Path.Combine(_repository, "A.Tests.csproj"));

        Assert.Equal("net10.0", EnvironmentRules.Decide(Input(project)).TargetFramework);
    }

    public void Dispose()
    {
        Directory.Delete(_repository, true);
    }

    /// <summary>A job that covers every project.</summary>
    private EnvironmentInput Input(CiTestJob job, params CSharpProjectModel[] projects)
    {
        var paths = projects.Select(x => Path.GetRelativePath(_repository, x.FilePath).Replace('\\', '/')).ToList();
        return new EnvironmentInput
        {
            RepositoryDirectory = _repository,
            Solutions = ["Sample.sln"],
            Projects = projects,
            Ci = new CiReading([job with { Commands = job.Commands.Select(x => x with { Target = "Sample.sln", Projects = paths }).ToList() }], [])
        };
    }

    private EnvironmentInput Input(params CSharpProjectModel[] projects)
    {
        return new EnvironmentInput
        {
            RepositoryDirectory = _repository,
            Solutions = ["Sample.sln"],
            Projects = projects
        };
    }

    private CSharpProjectModel Project(string file, List<string> frameworks, bool isTest = true)
    {
        return new CSharpProjectModel(
            [], [], frameworks,
            new ProjectBuildMetadataModel { IsTestProject = isTest, BuildTargets = frameworks },
            filePath: Path.Combine(_repository, file));
    }

    private static EnvironmentAnswer Answer(RepositoryEnvironment environment, string question)
    {
        return environment.Answers.Single(x => x.Question == question);
    }
}
