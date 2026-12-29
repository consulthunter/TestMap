using System.Text.RegularExpressions;
using TestMap.Models.Configuration.Testing.Generation;
using TestMap.Models.Experiment;
using TestMap.Models.Results;
using TestMap.Services.TestGeneration.Validation;

namespace TestMap.Rules;

/// <summary>What is reported about a run and about a generated test.</summary>
public static class OutcomeRules
{
    public const string UnknownFailureCategory = "unknown_failure";

    /// <returns>The cause of a failed run, or null when there is nothing to read.</returns>
    [Rule(RuleGroup.Outcome, 1, "failed-run", "Why did a run fail?",
        Steps =
        [
            "The first entry of the table under [Known failure messages](#known-failure-messages) with a message " +
            "in the log gives the stage and the category.",
            "Otherwise the stage is `unknown` and the category `unknown_failure`."
        ],
        Notes =
        [
            "The log is read only when a run gave no test result, or when a step before the tests failed. A test " +
            "that ran and failed isn't a failed run.",
            "The command of every test run is in the log, with the name of the collector. So a test run without a result and " +
            "without another known message is sorted as `coverage_collection_failure`, not as unknown."
        ],
        Recorded = "`test_runs.failure_analysis`, with the line that matched")]
    public static FailureAnalysisModel? FailedRun(string? logs, string? processDiagnostics = null)
    {
        var combined = string.Join(
            Environment.NewLine,
            new[] { logs, processDiagnostics }.Where(x => !string.IsNullOrWhiteSpace(x)));

        if (string.IsNullOrWhiteSpace(combined)) return null;

        foreach (var failure in KnownFailures.All)
        {
            var matched = failure.Messages
                .Where(message => combined.Contains(message, StringComparison.OrdinalIgnoreCase))
                .ToList();

            if (matched.Count == 0) continue;

            return new FailureAnalysisModel
            {
                Stage = failure.Stage,
                Category = failure.Category,
                Summary = failure.Summary,
                RemediationSuggestion = failure.Remediation,
                Source = failure.Source,
                MatchedPatterns = matched,
                Evidence = ExtractEvidence(combined, matched[0])
            };
        }

        return new FailureAnalysisModel
        {
            Stage = "unknown",
            Category = UnknownFailureCategory,
            Summary = "The container run failed, but no known failure pattern matched the available diagnostics.",
            RemediationSuggestion =
                "Inspect the stored docker log and add its message to KnownFailures if this failure is recurring.",
            Source = "unknown",
            Evidence = ExtractEvidence(combined, "error")
        };
    }

    [Rule(RuleGroup.Outcome, 4, "outcome", "What does an attempt count as?",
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
            "An agent's attempt gets the same labels from `ToolPostAttemptMeasurementService.Classify`, with one " +
            "difference in what passing means: there a skipped test is fine, and for a model's test it counts as " +
            "not passed."
        ],
        Recorded = "`generated_test_executions.test_classification` and `classification_reason`. For an agent " +
                   "`tool_attempts.observed_outcome`")]
    public static (GeneratedTestClassification Classification, string Reason) Outcome(
        GenerationValidationResult validation)
    {
        if (!validation.CompilationSucceeded)
            return (GeneratedTestClassification.ValidationFailed, "The test didn't compile.");

        var allPassed = validation.TestsExecuted && validation.AllTestsPassed;
        if (allPassed && validation.HasUsefulMetricSignal)
            return (GeneratedTestClassification.ValidatedEvidencePositive,
                "Every test passes, and coverage or the mutation score got better.");

        if (validation.TestsExecuted && validation.HasUsefulMetricSignal)
            return (GeneratedTestClassification.FailedEvidencePositive,
                "Coverage or the mutation score got better, but not every test passes.");

        if (allPassed && validation.ImpactEvaluable)
            return (GeneratedTestClassification.ValidatedLowImpact,
                "Every test passes, and neither coverage nor the mutation score got better.");

        if (allPassed)
            return (GeneratedTestClassification.ValidatedImpactUnknown,
                "Every test passes, and neither coverage nor the mutation score could be measured.");

        return (GeneratedTestClassification.ValidationFailed,
            validation.TestsExecuted ? "Not every test passes." : "No test ran.");
    }

    /// <returns>Why the test is thrown away, or null when it is kept.</returns>
    [Rule(RuleGroup.Outcome, 6, "acceptance", "When does `generate-tests` keep a test?",
        Steps =
        [
            "It compiles (`RequireCompilationSuccess`).",
            "Tests ran (`RequireTestsToRun`).",
            "Every test passes (`RequireAllTestsPass`).",
            "Coverage got better, and by more than `MinCoverageImprovement` (`RequireCoverageImprovement`)."
        ],
        Notes =
        [
            "Each step can be switched off in the config, under `GenerationConfig.Acceptance`. All are on by default.",
            "An experiment keeps no test. There the [outcome](#outcome) counts."
        ],
        Recorded = "the log. A test that is kept is committed in the working copy")]
    public static string? RejectionReason(GenerationValidationResult validation, TestAcceptanceConfig config)
    {
        if (config.RequireCompilationSuccess && !validation.CompilationSucceeded)
            return "Compilation did not succeed.";
        if (config.RequireTestsToRun && !validation.TestsExecuted)
            return "No tests were executed.";
        if (config.RequireAllTestsPass && !validation.AllTestsPassed)
            return "One or more tests failed.";
        if (!config.RequireCoverageImprovement) return null;
        if (!validation.CoverageImproved)
            return "Coverage did not improve.";

        return validation.CoverageImprovement > config.MinCoverageImprovement
            ? null
            : "Coverage did not improve enough.";
    }

    private static string ExtractEvidence(string content, string message)
    {
        var lines = content.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries);
        var matchedLine = lines.FirstOrDefault(line => line.Contains(message, StringComparison.OrdinalIgnoreCase));
        if (!string.IsNullOrWhiteSpace(matchedLine)) return matchedLine.Trim();

        var generic = lines.FirstOrDefault(line =>
            Regex.IsMatch(line, "error|failed|abort|exception", RegexOptions.IgnoreCase));
        return generic?.Trim() ?? string.Empty;
    }
}
