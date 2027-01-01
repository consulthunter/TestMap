using System.Text.RegularExpressions;
using TestMap.Models.Configuration.Testing.Generation;
using TestMap.Models.Experiment;
using TestMap.Models.Results;
using TestMap.Models.Testing;
using TestMap.Services.Tasks;

namespace TestMap.Rules;

/// <summary>What is reported about a run and about a generated test.</summary>
public static class OutcomeRules
{
    public const string UnknownFailureCategory = "unknown_failure";

    private static readonly HashSet<string> NotRun =
        new(StringComparer.OrdinalIgnoreCase) { "NotExecuted", "Skipped", "Inconclusive", "NotRunnable", "Pending" };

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

    /// <param name="before">
    /// The results of the same tests before the attempt. Null when there is no baseline: then it isn't known which tests
    /// were skipped already, and none counts as new.
    /// </param>
    [Rule(RuleGroup.Outcome, 4, "passed", "When did every test of an attempt pass?",
        Steps =
        [
            "Not when the run failed or no test ran.",
            "Not when a test failed. Every result is a failure that is neither `Passed` nor one of a test that didn't run.",
            "Not when a test was skipped that the baseline didn't skip. That can be a new test that never runs, or an old one " +
            "that the attempt switched off.",
            "Otherwise it passed."
        ],
        Notes =
        [
            "One function decides it for models and agents.",
            "**A test that the baseline skips too changes nothing.** Of a test with several cases, one skipped case in the " +
            "baseline is enough, because the arguments in its name can change from run to run.",
            "A test that failed in the baseline already still counts against an attempt, the same way for models and agents."
        ],
        Recorded = "`attempts.passed` and `attempts.outcome`. The results themselves are in `test_results`")]
    public static PassingVerdict Passed(TestRunModel run, IReadOnlyCollection<TestOutcome>? before)
    {
        var failed = run.Results.Where(x => Failed(x.Outcome)).ToList();
        var skippedBefore = before?
            .Where(x => WasSkipped(x.Outcome))
            .Select(x => MethodOf(x.TestName))
            .ToHashSet(StringComparer.Ordinal);
        var newlySkipped = skippedBefore == null
            ? []
            : run.Results
                .Where(x => WasSkipped(x.Outcome) && !skippedBefore.Contains(MethodOf(x.TestName)))
                .ToList();

        return new PassingVerdict(
            run.FailureAnalysis == null && run.Results.Count > 0 && failed.Count == 0 && newlySkipped.Count == 0,
            failed,
            newlySkipped);
    }

    public static bool Failed(string outcome)
    {
        return !outcome.Equals("Passed", StringComparison.OrdinalIgnoreCase) && !WasSkipped(outcome);
    }

    /// <summary>A test that is skipped is <c>NotExecuted</c> in a result file, and so is an inconclusive one.</summary>
    private static bool WasSkipped(string outcome)
    {
        return NotRun.Contains(outcome);
    }

    private static string MethodOf(string testName)
    {
        var arguments = testName.IndexOf('(');
        return arguments < 0 ? testName : testName[..arguments];
    }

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

/// <summary>How one test ended, without the rest of its result.</summary>
public sealed record TestOutcome(string TestName, string Outcome);

/// <param name="Failed">The tests that failed.</param>
/// <param name="NewlySkipped">The tests that were skipped, and that the baseline didn't skip.</param>
public sealed record PassingVerdict(
    bool Passed,
    IReadOnlyList<TestResultModel> Failed,
    IReadOnlyList<TestResultModel> NewlySkipped);
