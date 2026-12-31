using TestMap.Services.StaticAnalysis;

namespace TestMap.UnitTests.StaticAnalysis;

public sealed class StaticAnalysisWorkspaceTests
{
    /// <summary>
    /// Another time a feed can answer, so what was read without its packages isn't kept. A package that doesn't exist, or
    /// one for Windows, is as missing the next time.
    /// </summary>
    [Theory]
    [Trait("Category", "Unit")]
    [InlineData("a.csproj : error NU1301: Unable to load the service index for source https://feed.example/index.json.", true)]
    [InlineData("error : Unable to load the service index for source https://feed.example/index.json.", true)]
    [InlineData("a.csproj : error NU1101: Unable to find package Gone. No packages exist with this id in source(s): nuget.org", false)]
    [InlineData("error NETSDK1100: To build a project targeting Windows on this operating system, set EnableWindowsTargeting.", false)]
    [InlineData("", false)]
    public void IsUnreachable_OnlyWhenAFeedDoesNotAnswer(string output, bool expected)
    {
        Assert.Equal(expected, StaticAnalysisWorkspace.IsUnreachable(output));
    }
}
