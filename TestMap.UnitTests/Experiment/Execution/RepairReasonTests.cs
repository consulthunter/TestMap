using TestMap.Models.Configuration.Testing.Generation;
using TestMap.Models.Experiment;
using TestMap.Services.Experiment.Execution;
using ExperimentTestExecution = TestMap.Models.Experiment.TestExecution;

namespace TestMap.UnitTests.Experiment.Execution;

public sealed class RepairReasonTests
{
    [Theory]
    [Trait("Category", "Unit")]
    [InlineData(false, false, TestFailureKind.Generation, "application", RepairReason.NotApplied)]
    [InlineData(false, false, TestFailureKind.Compilation, "roslyn-pre-build", RepairReason.NotBuilt)]
    [InlineData(false, false, TestFailureKind.Compilation, "build", RepairReason.NotBuilt)]
    [InlineData(false, true, TestFailureKind.Runtime, "test", RepairReason.Failed)]
    [InlineData(false, false, TestFailureKind.Infrastructure, "execution", RepairReason.Failed)]
    [InlineData(true, true, TestFailureKind.None, null, RepairReason.PassedWithoutGain)]
    public void Of_TellsTheFourReasonsApart(
        bool passed, bool compiled, TestFailureKind kind, string? stage, RepairReason expected)
    {
        Assert.Equal(expected, RepairReasons.Of(passed, compiled, kind, stage));
    }

    [Fact]
    [Trait("Category", "Unit")]
    public void DescribePrevious_AfterAPassNamesTheMeasuresOfThePromptsPath()
    {
        var execution = new ExperimentTestExecution
        {
            TestPassed = true,
            CompilationSuccess = true,
            CoverageBefore = 0.8,
            CoverageAfter = 0.8,
            BaselineMutationScore = 41.5,
            MutationScoreAfter = null
        };

        var both = ExperimentOrchestrationService.DescribePrevious(execution, MetricsDrivenPath.CoverageAndMutation);

        Assert.Contains("80 % before, 80 % with the test", both);
        Assert.Contains("Mutation score: could not be compared.", both);
        Assert.DoesNotContain("80", ExperimentOrchestrationService.DescribePrevious(execution, null));
    }

    [Fact]
    [Trait("Category", "Unit")]
    public void DescribePrevious_AfterAFailureGivesItsMessage()
    {
        Assert.Equal("Assert.Equal() Failure", ExperimentOrchestrationService.DescribePrevious(
            new ExperimentTestExecution { CompilationSuccess = true, ErrorLogs = "Assert.Equal() Failure" }, null));
        Assert.Equal("The run ended early.", ExperimentOrchestrationService.DescribePrevious(
            new ExperimentTestExecution { CompilationSuccess = true, FailureSummary = "The run ended early." }, null));
    }

    [Fact]
    [Trait("Category", "Unit")]
    public void BuildPriorAttemptsSummary_DoesNotCallAPassingAttemptAFailure()
    {
        var summary = ExperimentOrchestrationService.BuildPriorAttemptsSummary(
        [
            Attempt(1, new ExperimentTestExecution { TestPassed = true }),
            Attempt(2, new ExperimentTestExecution { FailureKind = TestFailureKind.Runtime, ErrorLogs = "Expected 3" }),
            Attempt(3, new ExperimentTestExecution { TestPassed = true })
        ]);

        Assert.Contains("Attempt 1 (initial generation): passed, but tested nothing new", summary);
        Assert.Contains("Attempt 2 (repair 1): runtime failure", summary);
        Assert.Contains("Expected 3", summary);
        Assert.DoesNotContain("Attempt 3", summary);
        Assert.DoesNotContain("each failed", summary);
    }

    private static GenerationAttempt Attempt(int number, ExperimentTestExecution execution)
    {
        return new GenerationAttempt
        {
            AttemptNumber = number, IsRepairAttempt = number > 1, PatchApplicationOutcome = "Success", TestExecution = execution
        };
    }
}
