using TestMap.Models.Code;
using TestMap.Rules;

namespace TestMap.UnitTests.Rules;

public sealed class EnvironmentRulesTests : IDisposable
{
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
        Assert.Equal("dotnet test Sample.sln", Answer(environment, EnvironmentRules.TestCommandId).Value);
    }

    /// <summary>Each environment rule but the first has one answer, under its own name and in the page's order.</summary>
    [Fact]
    [Trait("Category", "Unit")]
    public void Decide_AnswersTheQuestionsOfTheEnvironmentRules()
    {
        var environment = EnvironmentRules.Decide(Input());

        Assert.Equal(
            RuleCatalog.All.Where(x => x.Rule.Group == RuleGroup.Environment).Skip(1).Select(x => x.Rule.Id),
            environment.Answers.Select(x => x.Question));
    }

    [Fact]
    [Trait("Category", "Unit")]
    public void Decide_WithACi_TakesItBeforeTheFilesAndTheDefaults()
    {
        File.WriteAllText(Path.Combine(_repository, "global.json"), """{ "sdk": { "version": "8.0.100" } }""");
        var answers = new Dictionary<string, string>
        {
            [EnvironmentRules.OperatingSystemId] = EnvironmentRules.Windows,
            [EnvironmentRules.SdkId] = "9.0.x",
            [EnvironmentRules.RuntimeId] = "9.0",
            [EnvironmentRules.TargetFrameworkId] = "net9.0",
            [EnvironmentRules.TestCommandId] = "dotnet test --configuration Release"
        };

        var environment = EnvironmentRules.Decide(new EnvironmentInput
        {
            RepositoryDirectory = _repository,
            Solutions = ["Sample.sln"],
            Projects = [Project("tests/A.Tests/A.Tests.csproj", ["net8.0"])],
            Ci = answers.ToDictionary(
                x => x.Key,
                x => new EnvironmentAnswer(x.Key, x.Value, EnvironmentSources.Ci, ".github/workflows/build.yml", 12, "ci"))
        });

        Assert.All(environment.Answers, answer =>
        {
            Assert.Equal(EnvironmentSources.Ci, answer.Source);
            Assert.Equal(answers[answer.Question], answer.Value);
            Assert.Equal(12, answer.Line);
        });
        Assert.True(environment.RequiresWindows);
        Assert.Equal("net9.0", environment.TargetFramework);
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

        var answer = EnvironmentRules.Sdk(Input());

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

        var answer = EnvironmentRules.Sdk(Input());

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
            .Where(x => File.ReadAllText(x).Contains("FROM mcr.microsoft.com/dotnet/"))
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

        Assert.Equal("net10.0", EnvironmentRules.TargetFramework(Input(project)).Value);
    }

    public void Dispose()
    {
        Directory.Delete(_repository, true);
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
