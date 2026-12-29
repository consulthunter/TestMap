using TestMap.Models.Code;
using TestMap.Models.Testing;
using TestMap.Services.TestExecution;

namespace TestMap.UnitTests.TestExecution;

public sealed class BuildTestRunRequestTests
{
    [Theory]
    [Trait("Category", "Unit")]
    [InlineData(true)]
    [InlineData(false)]
    public void CreateMutationReportScope_ForTargetedIteration_ReturnsSourceProjectScope(bool isMutationBaseline)
    {
        var request = BuildTestRunRequest.CreateIteration(
            "tests/Sample.Tests/Sample.Tests.csproj",
            "net10.0",
            new TargetMemberDescriptor(1, "DoWork", "void DoWork()", "Sample", "Sample.cs", 1, 2),
            "src/Sample/Sample.csproj",
            experimentRunId: 42,
            isMutationBaseline);

        var scope = request.CreateMutationReportScope();

        Assert.Equal("SourceProject", scope.ScopeKind);
        Assert.Equal(isMutationBaseline, scope.IsBaseline);
        Assert.Equal(
            isMutationBaseline ? TestReportRole.TargetedBaseline : TestReportRole.AttemptMeasurement,
            scope.ReportRole);
        Assert.Equal(42, scope.ExperimentRunId);
        Assert.Equal(Path.GetFullPath("src/Sample/Sample.csproj"), scope.SourceProjectPath);
        Assert.Equal(Path.GetFullPath("tests/Sample.Tests/Sample.Tests.csproj"), scope.TestProjectPath);
        Assert.Equal("net10.0", scope.TargetFramework);
    }

    [Fact]
    [Trait("Category", "Unit")]
    public void CreateMutationReportScope_ForCoverageOnlyIteration_ReturnsSolutionBaselineScope()
    {
        var request = BuildTestRunRequest.CreateIteration(
            "tests/Sample.Tests/Sample.Tests.csproj",
            "net10.0",
            new TargetMemberDescriptor(1, "DoWork", "void DoWork()", "Sample", "Sample.cs", 1, 2));

        var scope = request.CreateMutationReportScope();

        Assert.Equal("Solution", scope.ScopeKind);
        Assert.True(scope.IsBaseline);
        Assert.Equal(TestReportRole.RepositoryBaseline, scope.ReportRole);
    }

    [Fact]
    public void CreateCoverageReportScope_ForTargetedBaseline_PreservesComparableScope()
    {
        var request = BuildTestRunRequest.CreateIteration(
            "tests/Sample.Tests/Sample.Tests.csproj",
            "net10.0",
            new TargetMemberDescriptor(1, "DoWork", "void DoWork()", "Sample", "Sample.cs", 1, 2),
            "src/Sample/Sample.csproj",
            experimentRunId: 42,
            isMutationBaseline: true);

        var scope = request.CreateCoverageReportScope();

        Assert.Equal("SourceProject", scope.ScopeKind);
        Assert.Equal(TestReportRole.TargetedBaseline, scope.ReportRole);
        Assert.Equal("src/Sample/Sample.csproj", scope.SourceProjectPath);
        Assert.Equal("tests/Sample.Tests/Sample.Tests.csproj", scope.TestProjectPath);
        Assert.Equal("net10.0", scope.TargetFramework);
    }
}
