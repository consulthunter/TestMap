using TestMap.Experiments.Tasks;
using TestMap.Models.Configuration.Testing.Generation;
using TestMap.Models.Experiment;
using TestMap.Rules;

namespace TestMap.Experiments.Rules;

/// <summary>What an attempt to add tests is worth.</summary>
public static class AttemptRules
{
    [Rule(RuleGroup.Outcome, 5, "outcome", "What does an attempt to add tests count as?",
        Steps =
        [
            "`ValidationFailed`: the test didn't compile.",
            "`ValidatedEvidencePositive`: every test of its project passes, and coverage or the mutation score got " +
            "better.",
            "`FailedEvidencePositive`: one of these got better, but not every test passes.",
            "`ValidatedLowImpact`: every test passes, and neither got better.",
            "`ValidatedImpactUnknown`: every test passes, and neither could be measured.",
            "`ValidationFailed`: everything else, such as a failing test without a gain, or no test that ran."
        ],
        Notes =
        [
            "The rule [impact](#impact) says what better means.",
            "All tests of the test project run, not only the new one.",
            "The rule [passed](#passed) says when every test passes. Both judge models and agents the same way.",
            "This is the rule of the task `add-tests`. Another [task](#tasks) has its own, with the same labels: there " +
            "\"evidence positive\" means that the attempt did what that task asks for."
        ],
        Recorded = "`attempts.outcome`")]
    public static TaskVerdict Outcome(AttemptEvidence attempt)
    {
        if (!attempt.Compiled)
            return new(GeneratedTestClassification.ValidationFailed, "The test didn't compile.");

        var improved = attempt.CoverageImproved || attempt.MutationScoreImproved;
        var allPassed = attempt.TestsRan && attempt.AllTestsPassed;
        if (allPassed && improved)
            return new(GeneratedTestClassification.ValidatedEvidencePositive,
                "Every test passes, and coverage or the mutation score got better.");

        if (attempt.TestsRan && improved)
            return new(GeneratedTestClassification.FailedEvidencePositive,
                "Coverage or the mutation score got better, but not every test passes.");

        if (allPassed && attempt.Measured)
            return new(GeneratedTestClassification.ValidatedLowImpact,
                "Every test passes, and neither coverage nor the mutation score got better.");

        if (allPassed)
            return new(GeneratedTestClassification.ValidatedImpactUnknown,
                "Every test passes, and neither coverage nor the mutation score could be measured.");

        return new(GeneratedTestClassification.ValidationFailed,
            attempt.TestsRan ? "Not every test passes." : "No test ran.");
    }

    /// <returns>Why the test is thrown away, or null when it is kept.</returns>
    [Rule(RuleGroup.Outcome, 7, "acceptance", "When does `generate-tests` keep a test?",
        Steps =
        [
            "It compiles (`RequireCompilationSuccess`).",
            "Tests ran (`RequireTestsToRun`).",
            "Every test [passes](#passed) (`RequireAllTestsPass`).",
            "Coverage got better by more than `MinCoverageImprovement`, or the mutation score got better. With " +
            "`RequireCoverageImprovement` true only coverage counts, and with false this isn't asked."
        ],
        Notes =
        [
            "Each step can be switched off in the config, under `GenerationConfig.Acceptance`. All are on by default.",
            "An experiment keeps no test. There the [outcome](#outcome) counts."
        ],
        Recorded = "the log. A test that is kept is committed to a branch of its own in the working copy")]
    public static string? RejectionReason(AttemptEvidence attempt, TestAcceptanceConfig config)
    {
        if (config.RequireCompilationSuccess && !attempt.Compiled)
            return "Compilation did not succeed.";
        if (config.RequireTestsToRun && !attempt.TestsRan)
            return "No tests were executed.";
        if (config.RequireAllTestsPass && !attempt.AllTestsPassed)
            return "One or more tests failed.";
        if (config.RequireCoverageImprovement == false) return null;
        if (config.RequireCoverageImprovement == null && attempt.MutationScoreImproved) return null;
        if (!attempt.CoverageImproved)
            return config.RequireCoverageImprovement == true
                ? "Coverage did not improve."
                : "Neither coverage nor the mutation score improved.";

        return attempt.CoverageChange > config.MinCoverageImprovement
            ? null
            : "Coverage did not improve enough.";
    }
}
