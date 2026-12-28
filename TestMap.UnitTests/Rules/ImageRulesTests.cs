using TestMap.Models.Code;
using TestMap.Rules;

namespace TestMap.UnitTests.Rules;

public sealed class ImageRulesTests : IDisposable
{
    private const string Name = "testmap4/repo/a/b:0123";

    private readonly string _repository = Directory.CreateTempSubdirectory("testmap-image-rules-").FullName;

    public void Dispose()
    {
        Directory.Delete(_repository, true);
    }

    [Theory]
    [Trait("Category", "Unit")]
    // asked by global.json, installed by the CI, frameworks of the tests -> SDKs, runtimes
    [InlineData("", "", "net10.0", "10.0.405", "")]
    [InlineData("", "8.0.x", "net8.0", "8.0.428", "")]
    [InlineData("", "8.x", "net8.0", "8.0.428", "")]
    [InlineData("", "8.0.404", "net8.0", "8.0.404", "")]
    [InlineData("8.0.100", "8.0.x", "net8.0", "8.0.100", "")]
    [InlineData("9.0.0", "10.0.301", "net10.0", "10.0.301", "")]
    [InlineData("5.0", "8.0.x", "net8.0", "8.0.428", "")]
    [InlineData("9.0.0", "", "net9.0", "9.0.321", "")]
    [InlineData("", "8.0.x", "net10.0", "8.0.428,10.0.405", "")]
    [InlineData("", "9.0.x", "net6.0,net8.0", "9.0.321", "8.0.428,6.0.428")]
    [InlineData("10.0.100-rc.2.25502.107", "", "net10.0", "10.0.100-rc.2.25502.107", "")]
    [InlineData("", "5.0.x", "net5.0", "10.0.405", "")]
    [InlineData("", "", "net48,netstandard2.0,netcoreapp3.1", "10.0.405", "")]
    [InlineData("", "", "net8.0-android", "10.0.405", "8.0.428")]
    // Text that is no version never becomes one.
    [InlineData("8.0.100; curl x", "", "net8.0", "8.0.428", "")]
    [InlineData("latest", "", "net10.0", "10.0.405", "")]
    public void DotNet_TakesWhatTheRepositoryAsksForAndWhatItsTestsNeed(
        string globalJson, string ci, string frameworks, string sdks, string runtimes)
    {
        if (globalJson.Length > 0)
            File.WriteAllText(
                Path.Combine(_repository, "global.json"), $$"""{ "sdk": { "version": "{{globalJson}}" } }""");

        var versions = Decide(ci, frameworks.Split(',')).ImageDotNet!;

        Assert.Equal(sdks, string.Join(",", versions.Sdks));
        Assert.Equal(runtimes, string.Join(",", versions.RuntimesOf));
        Assert.All(versions.Sdks.Concat(versions.RuntimesOf), x => Assert.True(ImageRules.IsExactSdk(x)));
        Assert.NotEmpty(versions.Reason);
    }

    [Fact]
    [Trait("Category", "Unit")]
    public void Image_WithoutAName_IsTheSharedOneAndChangesNoOtherAnswer()
    {
        var environment = Decide("8.0.x", ["net8.0"], image: null);

        Assert.Null(environment.ImageDotNet);
        Assert.Equal(ImageRules.SharedImage, Value(environment, ImageRules.ImageId));
        Assert.Equal(EnvironmentRules.NewestInImage, Value(environment, EnvironmentRules.RuntimeId));
    }

    [Fact]
    [Trait("Category", "Unit")]
    public void Image_WithAName_IsTheRepositorysOwnAndTestsRunOnTheirOwnRuntime()
    {
        var environment = Decide("8.0.x", ["net8.0"]);

        Assert.Equal(Name, Value(environment, ImageRules.ImageId));
        Assert.Equal("SDK 8.0.428", Value(environment, ImageRules.DotNetId));
        Assert.Equal(EnvironmentRules.OwnRuntime, Value(environment, EnvironmentRules.RuntimeId));
    }

    [Fact]
    [Trait("Category", "Unit")]
    public void Image_OfARepositoryThatNeedsWindows_IsTheSharedOne()
    {
        var environment = Decide(string.Empty, ["net10.0"], needsWindows: true);

        Assert.True(environment.RequiresWindows);
        Assert.Null(environment.ImageDotNet);
        Assert.Contains("needs Windows", environment.Answers.Single(x => x.Question == ImageRules.ImageId).Reason);
    }

    [Theory]
    [Trait("Category", "Unit")]
    [InlineData("a,b|a,b|b,a", true, "All 3 runs without a network found the same 2 tests.")]
    [InlineData("a,b|a|a,b", false, "Run 2 found other tests than run 1: 1 missing, 0 new. Among them: b.")]
    [InlineData("a|a|a,c", false, "Run 3 found other tests than run 1: 0 missing, 1 new. Among them: c.")]
    [InlineData("a,b|a,c|a,b", false, "Run 2 found other tests than run 1: 1 missing, 1 new. Among them: b; c.")]
    [InlineData("a||a", false, "Run 2 without a network found no tests.")]
    [InlineData("||", false, "Run 1 without a network found no tests.")]
    [InlineData("a|a", false, "The tests ran only 2 of 3 times.")]
    public void Check_KeepsOnlyThreeRunsWithTheSameTests(string runs, bool kept, string reason)
    {
        var verdict = ImageRules.Check(runs.Split('|')
            .Select(IReadOnlySet<string> (x) => x.Split(',', StringSplitOptions.RemoveEmptyEntries).ToHashSet())
            .ToList());

        Assert.Equal(new ImageVerdict(kept, reason), verdict);
    }

    private RepositoryEnvironment Decide(
        string ciSdk, string[] frameworks, string? image = Name, bool needsWindows = false)
    {
        var project = new CSharpProjectModel([], [], [.. frameworks], new ProjectBuildMetadataModel
        {
            IsTestProject = true,
            BuildTargets = [.. frameworks],
            WindowsRequirement = needsWindows ? WindowsRequirementType.Required : WindowsRequirementType.NotRequired
        }, filePath: Path.Combine(_repository, "A.Tests.csproj"));
        var job = new CiTestJob
        {
            Name = "test",
            System = "linux",
            SystemPlace = new CiPlace("build.yml", 3),
            SdkPlace = new CiPlace("build.yml", 6),
            RunsOnChanges = true,
            Sdks = [ciSdk],
            Commands = [new CiTestCommand { Place = new CiPlace("build.yml", 9), Projects = ["A.Tests.csproj"] }]
        };
        return EnvironmentRules.Decide(new EnvironmentInput
        {
            RepositoryDirectory = _repository,
            Solutions = ["A.sln"],
            Projects = [project],
            RepositoryImage = image,
            Ci = ciSdk.Length == 0 ? CiReading.None : new CiReading([job], [])
        });
    }

    private static string Value(RepositoryEnvironment environment, string question)
    {
        return environment.Answers.Single(x => x.Question == question).Value;
    }
}
