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
    // Each test is a method and its arguments. A question mark is one whose method isn't known.
    [InlineData("A,B|A,B|B,A", true, "names", "All 3 runs without a network found the same 2 tests.")]
    [InlineData("A(1),B|A(2),B|A(3),B", true, "methods",
        "All 3 runs without a network found the same 2 test methods, but not the same cases. Methods with other cases: 1, " +
        "and with another number of cases: 0. Among them, with the cases of each run: A (1, 1, 1).")]
    [InlineData("A(1),A(2),A(3),B(1)|A(1),B(2)|A(1),A(2),A(3),B(1)", true, "methods",
        "All 3 runs without a network found the same 2 test methods, but not the same cases. Methods with other cases: 2, " +
        "and with another number of cases: 1. Among them, with the cases of each run: A (3, 1, 3); B (1, 1, 1).")]
    [InlineData("A,B|A|A,B", false, "methods",
        "Run 2 found other test methods than run 1: 1 missing, 0 new. Among them: B.")]
    [InlineData("A(1),B|A(2)|A(3),B", false, "methods",
        "Run 2 found other test methods than run 1: 1 missing, 0 new. Among them: B.")]
    [InlineData("A|A|A,C", false, "methods",
        "Run 3 found other test methods than run 1: 0 missing, 1 new. Among them: C.")]
    [InlineData("A,?x 1|A,?x 2|A,?x 1", false, "methods",
        "Run 2 found other test methods than run 1: 1 missing, 1 new. Among them: ?x 1; ?x 2. " +
        "The result files don't say the method of 2 of them, so the whole name counted.")]
    [InlineData("A||A", false, "", "Run 2 without a network found no tests.")]
    [InlineData("||", false, "", "Run 1 without a network found no tests.")]
    [InlineData("A|A", false, "", "The tests ran only 2 of 3 times.")]
    public void Check_ComparesNamesFirstAndThenMethods(string runs, bool kept, string comparedBy, string reason)
    {
        var verdict = ImageRules.Check(runs.Split('|')
            .Select(IReadOnlyCollection<FoundTest> (run) => run
                .Split(',', StringSplitOptions.RemoveEmptyEntries)
                .Select(x => new FoundTest(x, x[0] == '?' ? x : x.Split('(')[0], x[0] != '?', "Passed"))
                .ToList())
            .ToList());

        Assert.Equal((kept, comparedBy, reason), (verdict.Kept, verdict.ComparedBy, verdict.Reason));
        Assert.Equal(comparedBy != "methods", verdict.Changed.Count == 0);
    }

    /// <summary>
    /// Each run is a list of tests. The sign at the end is the outcome: + passed, - failed, t timed out, s skipped. A star
    /// means that the method was judged, for its cases with changing names.
    /// </summary>
    [Theory]
    [Trait("Category", "Unit")]
    [InlineData("A+,B+|A+,B+|A+,B+", "")]
    [InlineData("A+,B+|A-,B+|A+,B+", "A Passed,Failed,Passed")]
    [InlineData("A-|A-|A-", "")] // it always fails
    [InlineData("As|A-|A-", "")] // skipped once, and never passed
    [InlineData("As|A+|A+", "")]
    [InlineData("As|A+|At", "A NotExecuted,Passed,Failed")]
    [InlineData("A(1)+,A(2)+|A(1)+,A(2)-|A(1)+,A(2)+", "A(2) Passed,Failed,Passed")] // the case, when its name stays
    [InlineData("A(1)+,A(2)+|A(3)+,A(4)-|A(5)+,A(6)+", "A* Passed,Failed,Passed")] // the method, when it doesn't
    [InlineData("A(1)-,A(2)+|A(3)+,A(4)-|A(5)-,A(6)+", "")] // one case fails each time
    // Only the cases whose names change are judged together. These four were hidden by one that always fails.
    [InlineData("A(1)-,A(2)-,A(4)+,A(5)+,A(6)-,A(x)-|A(1)-,A(2)+,A(4)-,A(5)-,A(6)-,A(y)-|A(1)-,A(2)-,A(4)-,A(5)+,A(6)+,A(z)-",
        "A(2) Failed,Passed,Failed; A(4) Passed,Failed,Failed; A(5) Passed,Failed,Passed; A(6) Failed,Failed,Passed")]
    [InlineData("A(1)+,A(x)+|A(1)-,A(y)+|A(1)+,A(z)+", "A(1) Passed,Failed,Passed")] // not the method for it
    [InlineData("A(1)-,A(x)+|A(1)-,A(y)-|A(1)-,A(z)+", "A* Passed,Failed,Passed")] // nor the other way round
    [InlineData("A(1)+,A(x)+|A(1)-,A(y)-|A(1)+,A(z)+", "A* Passed,Failed,Passed; A(1) Passed,Failed,Passed")]
    [InlineData("A+,A(x)-|A-,A(y)-|A+,A(z)-", "A Passed,Failed,Passed")] // a case with the name of the method
    [InlineData("A+,A(x)-|A-,A(y)+|A+,A(z)+", "A Passed,Failed,Passed; A* Failed,Passed,Passed")]
    [InlineData("A+,A-|A-,A+|A+,A-", "")] // two tests with one name, the same each time
    [InlineData("B-,A-|A+,B+|A+,B+", "A Failed,Passed,Passed; B Failed,Passed,Passed")]
    public void Flaky_IsATestThatPassesInOneRunAndFailsInAnother(string runs, string expected)
    {
        var flaky = ImageRules.Flaky(runs.Split('|')
            .Select(IReadOnlyCollection<FoundTest> (run) => run.Split(',')
                .Select(x => new FoundTest(x[..^1], x[..^1].Split('(')[0], true, x[^1] switch
                {
                    '+' => "Passed", '-' => "Failed", 't' => "Timeout", _ => "NotExecuted"
                }))
                .ToList())
            .ToList());

        Assert.Equal(expected, string.Join("; ", flaky.Select(x => $"{x.Test}{(x.ByMethod ? "*" : "")} {string.Join(",", x.Outcomes)}")));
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
            RepositoryImage = image == null ? null : (_, _, _) => image,
            Ci = ciSdk.Length == 0 ? CiReading.None : new CiReading([job], [])
        });
    }

    private static string Value(RepositoryEnvironment environment, string question)
    {
        return environment.Answers.Single(x => x.Question == question).Value;
    }

    [Theory]
    [Trait("Category", "Unit")]
    [InlineData("src/A.Tests/A.Tests.csproj", true)]
    [InlineData("Directory.Packages.props", true)]
    [InlineData("build/Common.targets", true)]
    [InlineData("src/packages.lock.json", true)]
    [InlineData("NuGet.Config", true)]
    [InlineData("global.json", true)]
    [InlineData("src/A.Tests/WidgetTests.cs", false)]
    [InlineData("src/A.Tests/data.json", false)]
    [InlineData("docs/props", false)]
    public void NeedsPackages_OnlyForFilesThatCanNameOne(string path, bool expected)
    {
        Assert.Equal(expected, ImageRules.NeedsPackages(["README.md", path]));
    }
}
