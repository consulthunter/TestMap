using TestMap.Experiments.Rules;
using TestMap.Experiments.Tasks;
using TestMap.Models.Configuration.Testing.Generation;
using TestMap.Models.Experiment;
using TestMap.Models.Results;
using TestMap.Models.Testing;
using TestMap.Rules;

namespace TestMap.UnitTests.Rules;

public sealed class OutcomeRulesTests
{
    [Theory]
    [Trait("Category", "Unit")]
    [InlineData("New=Passed Old=Passed", "Old=Passed", true)]
    [InlineData("New=Passed Old=NotExecuted", "Old=NotExecuted", true)]
    [InlineData("New=passed Old=Skipped", "Old=NotExecuted", true)]
    [InlineData("New=Passed Old=NotExecuted", "Old=Passed", false)]
    [InlineData("New=NotExecuted Old=Passed", "Old=Passed", false)]
    [InlineData("New=Passed Old=NotExecuted", null, true)]
    [InlineData("New=Passed Random(7)=NotExecuted", "Random(3)=NotExecuted Random(4)=Passed", true)]
    [InlineData("New=Passed Old=Failed", "Old=Failed", false)]
    [InlineData("New=Passed Old=Timeout", "Old=Passed", false)]
    [InlineData("New=Passed Old=Aborted", "Old=Passed", false)]
    [InlineData("", "Old=Passed", false)]
    public void Passed_LooksAtFailedTestsAndAtTestsThatTheBaselineDidNotSkip(string after, string? before, bool expected)
    {
        var verdict = OutcomeRules.Passed(
            new TestRunModel
            {
                Results = Outcomes(after)
                    .Select(x => new TestResultModel { TestName = x.TestName, Outcome = x.Outcome }).ToList()
            },
            before == null ? null : Outcomes(before));

        Assert.Equal(expected, verdict.Passed);
    }

    [Fact]
    [Trait("Category", "Unit")]
    public void Passed_IsFalseWhenAPartOfTheTestsDidNotRun()
    {
        var verdict = OutcomeRules.Passed(
            new TestRunModel
            {
                Results = [new TestResultModel { TestName = "New", Outcome = "Passed" }],
                FailureAnalysis = new FailureAnalysisModel { Category = "tests_not_run" }
            },
            []);

        Assert.False(verdict.Passed);
        Assert.Empty(verdict.Failed);
    }

    private static IReadOnlyList<TestOutcome> Outcomes(string text)
    {
        return text.Split(' ', StringSplitOptions.RemoveEmptyEntries)
            .Select(x => x.Split('='))
            .Select(x => new TestOutcome(x[0], x[1]))
            .ToList();
    }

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
        var (classification, actualReason) = AttemptRules.Outcome(new AttemptEvidence
        {
            Compiled = compiled,
            TestsRan = ran,
            AllTestsPassed = passed,
            Measured = measured,
            CoverageImproved = better
        });

        Assert.Equal(expected, classification.ToString());
        Assert.Equal(reason, actualReason);
    }

    [Theory]
    [Trait("Category", "Unit")]
    [InlineData(false, false, false, false, 0.0, "Compilation did not succeed.")]
    [InlineData(true, false, false, false, 0.0, "No tests were executed.")]
    [InlineData(true, true, false, false, 0.0, "One or more tests failed.")]
    [InlineData(true, true, true, false, 0.0, "Neither coverage nor the mutation score improved.")]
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
        var attempt = new AttemptEvidence
        {
            Compiled = compiled,
            TestsRan = ran,
            AllTestsPassed = passed,
            CoverageImproved = improved,
            CoverageChange = improvement
        };

        Assert.Equal(expected, AttemptRules.RejectionReason(
            attempt, new TestAcceptanceConfig { MinCoverageImprovement = 0.1 }));
    }

    [Theory]
    [Trait("Category", "Unit")]
    [InlineData(false, "", "", "No paired existing test was identified, although a test runs it.")]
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
