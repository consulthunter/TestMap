using TestMap.Models.Experiment;
using TestMap.Models.Testing;
using TestMap.Rules;
using TestMap.Services.TestGeneration.Execution;
using TestMap.Services.TestGeneration.Validation;

namespace TestMap.UnitTests.TestGeneration;

public sealed class GeneratedTestExecutionResultTests
{
    [Fact]
    [Trait("Category", "Unit")]
    public void ATestThatWasSkippedBeforeChangesNothing()
    {
        var result = Create([new("Old", "NotExecuted")], ("New", "Passed", null), ("Old", "NotExecuted", "Not today"));

        Assert.True(result.AllTestsPassed);
        Assert.Equal(TestFailureKind.None, result.FailureKind);
        Assert.Null(result.ErrorLogs);
    }

    [Fact]
    [Trait("Category", "Unit")]
    public void OnlyMessagesOfFailedTestsReachTheNextPrompt()
    {
        var result = Create(
            [new("Old", "NotExecuted")],
            ("New", "Failed", "Expected 3"), ("Old", "NotExecuted", "Not today"), ("Other", "Failed", null));

        Assert.False(result.AllTestsPassed);
        Assert.Equal("test_failed", result.FailureCategory);
        Assert.Equal(2, result.FailedTestCount);
        Assert.Contains("Expected 3", result.ErrorLogs);
        Assert.Contains("Other ended with the outcome Failed", result.ErrorLogs);
        Assert.DoesNotContain("Not today", result.ErrorLogs);
    }

    [Fact]
    [Trait("Category", "Unit")]
    public void ANewTestThatIsSkippedIsNoPass()
    {
        var result = Create([new("Old", "Passed")], ("New", "NotExecuted", "Later"), ("Old", "Passed", null));

        Assert.False(result.AllTestsPassed);
        Assert.Equal("test_skipped", result.FailureCategory);
        Assert.Contains("New", result.ErrorLogs);
    }

    private static GeneratedTestExecutionResult Create(
        IReadOnlyList<TestOutcome> before, params (string Name, string Outcome, string? Message)[] after)
    {
        var skip = RoslynGeneratedTestValidationResult.Skip("not needed here");
        return GeneratedTestExecutionService.CreateExecutionResult(
            "code",
            "New",
            new GeneratedTestApplicationResult { Success = true },
            new TestRunModel
            {
                Results = after.Select(x => new TestResultModel
                    { TestName = x.Name, Outcome = x.Outcome, ErrorMessage = x.Message }).ToList()
            },
            skip,
            new GeneratedTestExecutionService.AttemptMetrics(0.5, 0.6, 0.1, null, null, null),
            new GeneratedTestExecutionService.BaselineMeasurement(1, 0.5, null, before),
            null,
            null);
    }
}
