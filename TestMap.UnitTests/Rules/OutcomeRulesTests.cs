using TestMap.Models.Configuration.Testing.Generation;
using TestMap.Models.Experiment;
using TestMap.Rules;
using TestMap.Services.TestGeneration.Validation;

namespace TestMap.UnitTests.Rules;

public sealed class OutcomeRulesTests
{
    [Theory]
    [Trait("Category", "Unit")]
    [InlineData(false, false, false, false, false, "ValidationFailed", "The test didn't compile.")]
    [InlineData(true, false, false, false, false, "ValidationFailed", "No test ran.")]
    [InlineData(true, true, false, true, false, "ValidationFailed", "Not every test passes.")]
    [InlineData(true, true, false, true, true, "FailedEvidencePositive",
        "Coverage or the mutation score got better, but not every test passes.")]
    [InlineData(true, true, true, true, true, "ValidatedEvidencePositive",
        "Every test passes, and coverage or the mutation score got better.")]
    [InlineData(true, true, true, true, false, "ValidatedLowImpact",
        "Every test passes, and neither coverage nor the mutation score got better.")]
    [InlineData(true, true, true, false, false, "ValidatedImpactUnknown",
        "Every test passes, and neither coverage nor the mutation score could be measured.")]
    public void Outcome_SaysWhatTheAttemptCountsAsAndWhy(
        bool compiled,
        bool ran,
        bool passed,
        bool measured,
        bool better,
        string expected,
        string reason)
    {
        var (classification, actualReason) = OutcomeRules.Outcome(new GenerationValidationResult
        {
            CompilationSucceeded = compiled,
            TestsExecuted = ran,
            AllTestsPassed = passed,
            ImpactEvaluable = measured,
            CoverageImproved = better,
            HasUsefulMetricSignal = better
        });

        Assert.Equal(expected, classification.ToString());
        Assert.Equal(reason, actualReason);
    }

    [Theory]
    [Trait("Category", "Unit")]
    [InlineData(false, false, false, false, 0.0, "Compilation did not succeed.")]
    [InlineData(true, false, false, false, 0.0, "No tests were executed.")]
    [InlineData(true, true, false, false, 0.0, "One or more tests failed.")]
    [InlineData(true, true, true, false, 0.0, "Coverage did not improve.")]
    [InlineData(true, true, true, true, 0.05, "Coverage did not improve enough.")]
    [InlineData(true, true, true, true, 0.2, null)]
    public void RejectionReason_NamesTheFirstStepThatStopsATest(
        bool compiled,
        bool ran,
        bool passed,
        bool improved,
        double improvement,
        string? expected)
    {
        var validation = new GenerationValidationResult
        {
            CompilationSucceeded = compiled,
            TestsExecuted = ran,
            AllTestsPassed = passed,
            CoverageImproved = improved,
            CoverageImprovement = improvement
        };

        Assert.Equal(expected, OutcomeRules.RejectionReason(
            validation, new TestAcceptanceConfig { MinCoverageImprovement = 0.1 }));
    }

    [Theory]
    [Trait("Category", "Unit")]
    [InlineData(false, "", "", "No paired existing test was identified.")]
    [InlineData(true, "", "", "No baseline test run was found.")]
    [InlineData(true, "run", "", "The paired test was not found in baseline results.")]
    [InlineData(true, "run", "Failed", "The paired test outcome was 'Failed', not 'Passed'.")]
    [InlineData(true, "run", "passed", "")]
    public void IneligibilityReason_NamesTheFirstStepThatStopsAMethod(
        bool hasTest,
        string baselineRunId,
        string outcome,
        string expected)
    {
        Assert.Equal(expected, SelectionRules.IneligibilityReason(hasTest, baselineRunId, outcome));
    }

    [Fact]
    [Trait("Category", "Unit")]
    public void AttemptAccessPath_ReadsBackWhatWasSaved()
    {
        var path = new AttemptAccessPath("Private", "ViaPublicCaller", "4>7", 2, 1);

        Assert.Equal(path, AttemptAccessPath.FromJson(path.ToJson()));
        Assert.Equal(AttemptAccessPath.Empty, AttemptAccessPath.FromJson(string.Empty));
    }
}
