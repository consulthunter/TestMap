using TestMap.Rules;
using TestMap.Services.ProjectDiscovery;

namespace TestMap.UnitTests.Rules;

public sealed class ProjectRulesTests
{
    [Theory]
    [Trait("Category", "Unit")]
    [InlineData("true", "", "xunit", "T.M", true, "It holds tests, such as T.M.")]
    [InlineData("", "true", "TUnit", "T.M", true, "It holds tests, such as T.M.")]
    [InlineData("false", "true", "TUnit", "T.M", true, "It holds tests, such as T.M.")]
    [InlineData("", "", "xunit", "T.M", true, "It holds tests, such as T.M. Nothing sets IsTestProject, so dotnet test may leave it out.")]
    [InlineData("false", "", "xunit", "T.M", false, "The project sets IsTestProject to false.")]
    [InlineData("true", "", "xunit", null, false, "It uses xUnit, but holds no test that can run.")]
    [InlineData("true", "", "Reqnroll.xUnit", null, true, "Reqnroll.xUnit writes its tests during the build.")]
    [InlineData("", "", "SpecFlow.Contracts", null, false, "It uses xUnit, but holds no test that can run.")]
    public void TestProject_FollowsTheFinishedProjectAndItsCode(
        string isTestProject, string runsItself, string package, string? exampleTest, bool expected, string reason)
    {
        var project = new FinishedProject(
            new Dictionary<string, string>
            {
                ["IsTestProject"] = isTestProject,
                ["IsTestingPlatformApplication"] = runsItself
            },
            ["net10.0"],
            [package],
            [],
            []);

        Assert.Equal(new TestProjectAnswer(expected, reason), ProjectRules.TestProject(project, ["xUnit"], exampleTest));
    }
}
