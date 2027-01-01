using TestMap.Experiments.Tasks;
using TestMap.Models.Configuration.Testing.Generation;
using TestMap.Models.Experiment;

namespace TestMap.UnitTests.TestGeneration;

public sealed class GenerationDecisionServicesTests
{
    [Fact]
    [Trait("Category", "Unit")]
    public void Acceptance_RejectsWhenRequiredCoverageDeltaIsMissing()
    {
        var reason = new AddTestsTask().RejectionReason(
            new AttemptEvidence
            {
                Compiled = true,
                TestsRan = true,
                AllTestsPassed = true,
                CoverageImproved = true,
                CoverageChange = 0.01
            },
            new TestAcceptanceConfig
            {
                RequireCompilationSuccess = true,
                RequireTestsToRun = true,
                RequireAllTestsPass = true,
                RequireCoverageImprovement = true,
                MinCoverageImprovement = 0.05
            });

        Assert.Equal("Coverage did not improve enough.", reason);
    }

    /// <summary>By default a test that kills a mutant is kept too, when the coverage was complete already.</summary>
    [Theory]
    [Trait("Category", "Unit")]
    [InlineData(null, false, true, null)]
    [InlineData(null, true, false, null)]
    [InlineData(null, false, false, "Neither coverage nor the mutation score improved.")]
    [InlineData(true, false, true, "Coverage did not improve.")]
    [InlineData(true, true, false, null)]
    [InlineData(false, false, false, null)]
    public void Acceptance_WantsWhatTheConfigAsksFor(
        bool? requireCoverage, bool coverageImproved, bool mutationScoreImproved, string? expected)
    {
        var attempt = new AttemptEvidence
        {
            Compiled = true, TestsRan = true, AllTestsPassed = true, Measured = true,
            CoverageImproved = coverageImproved, CoverageChange = coverageImproved ? 0.1 : 0,
            MutationScoreImproved = mutationScoreImproved, MutationScoreChange = mutationScoreImproved ? 5 : 0
        };

        Assert.Equal(expected, new AddTestsTask().RejectionReason(
            attempt, new TestAcceptanceConfig { RequireCoverageImprovement = requireCoverage }));
    }

    [Fact]
    [Trait("Category", "Unit")]
    public void Acceptance_AcceptsWhenConfiguredRequirementsPass()
    {
        var reason = new AddTestsTask().RejectionReason(
            new AttemptEvidence
            {
                Compiled = true,
                TestsRan = true,
                AllTestsPassed = true,
                CoverageImproved = true,
                CoverageChange = 0.06
            },
            new TestAcceptanceConfig
            {
                RequireCompilationSuccess = true,
                RequireTestsToRun = true,
                RequireAllTestsPass = true,
                RequireCoverageImprovement = true,
                MinCoverageImprovement = 0.05
            });

        Assert.Null(reason);
    }

    [Theory]
    [Trait("Category", "Unit")]
    [InlineData(false, false, false, false, GeneratedTestClassification.ValidationFailed)]
    [InlineData(true, true, true, true, GeneratedTestClassification.ValidatedEvidencePositive)]
    [InlineData(true, true, false, true, GeneratedTestClassification.FailedEvidencePositive)]
    [InlineData(true, true, true, false, GeneratedTestClassification.ValidatedLowImpact)]
    [InlineData(true, false, false, false, GeneratedTestClassification.ValidationFailed)]
    public void Classification_MapsValidationFactsToGeneratedTestClassification(
        bool compiled,
        bool testsExecuted,
        bool passed,
        bool metricSignal,
        GeneratedTestClassification expected)
    {
        var verdict = new AddTestsTask().Judge(new AttemptEvidence
        {
            Compiled = compiled,
            TestsRan = testsExecuted,
            AllTestsPassed = passed,
            MutationScoreImproved = metricSignal,
            Measured = true
        });

        Assert.Equal(expected, verdict.Outcome);
        Assert.Equal(passed && metricSignal, verdict.Succeeded);
    }

    [Fact]
    [Trait("Category", "Unit")]
    public void Classification_PassingWithoutComparableMetrics_IsImpactUnknown()
    {
        var verdict = new AddTestsTask().Judge(new AttemptEvidence
        {
            Compiled = true,
            TestsRan = true,
            AllTestsPassed = true,
            Measured = false
        });

        Assert.Equal(GeneratedTestClassification.ValidatedImpactUnknown, verdict.Outcome);
    }
}
