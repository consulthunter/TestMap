using TestMap.Experiments.Tasks;
using TestMap.Models.Experiment;
using TestMap.Rules;

namespace TestMap.Experiments.Rules;

/// <summary>Which tests can be changed by a task, and what such a change is worth.</summary>
public static class TestChangeRules
{
    // The conditions, by the names that they are saved under.
    public const string SmellGone = "smell-gone";
    public const string NoNewSmell = "no-new-smell";
    public const string TestsKept = "tests-kept";
    public const string AssertionsKept = "assertions-kept";
    public const string OnlyTestClass = "only-test-class";
    public const string LinesKept = "lines-kept";
    public const string MutantsKept = "mutants-kept";

    /// <returns>Why an experiment can't choose this test, or an empty text when it can.</returns>
    [Rule(RuleGroup.Selection, 8, "smell-candidate", "Which tests can have a smell removed?",
        Steps =
        [
            "**It has a smell** that `ExperimentConfig.CandidateSmells` names, and the baseline found it. The setting has no default.",
            "**It is linked to a method** of production code ([links](../components/measurements.md#links-from-tests-to-methods)). " +
            "Of several, the one counts that is called directly, over the fewest steps, and of whose mutants the test runs most. " +
            "The attempt is measured with the project of that method.",
            "**It passed** in the run of the baseline, with every case.",
            "**It isn't [flaky](#flaky-test)** as far as the check runs of the image show."
        ],
        Notes =
        [
            "A smell that a whole class has (`lack-of-cohesion`) can't be chosen, because one test can't remove it.",
            "Which smells are worth removing is for a study to decide. Count them in the repositories first " +
            "([how](../CONFIG.md#removing-a-test-smell)), and look at some by hand.",
            "A repository that runs in the shared image has no check runs, so nobody knows whether its tests are flaky."
        ],
        Recorded = "`candidate_inventory`")]
    public static string IneligibilityReason(
        bool isLinked, string baselineRunId, string outcome, bool isFlaky)
    {
        if (!isLinked) return "No link from the test to a method of production code was found, so nothing could be measured.";
        if (string.IsNullOrWhiteSpace(baselineRunId)) return "No baseline test run is available.";
        if (string.IsNullOrWhiteSpace(outcome)) return "The test was not found in the latest baseline results.";
        if (!outcome.Equals("Passed", StringComparison.OrdinalIgnoreCase))
            return $"The test outcome was '{outcome}' in the baseline.";
        return isFlaky ? "The test is flaky: it passed in one check run of the image and failed in another." : string.Empty;
    }

    [Rule(RuleGroup.Outcome, 11, "smell-outcome", "When is a test smell removed?",
        Steps =
        [
            "`ValidationFailed`: the code didn't compile, or no test ran.",
            "`FailedEvidencePositive`: not every test [passes](#passed), and the smell is gone.",
            "`ValidationFailed`: not every test passes, and the smell is still there.",
            "`ValidatedLowImpact`: every test passes, and at least one of the conditions below doesn't hold.",
            "`ValidatedImpactUnknown`: every test passes, no condition is broken, and at least one couldn't be looked at.",
            "`ValidatedEvidencePositive`: every test passes, and all conditions hold.",
            "**`smell-gone`:** neither the test nor a new test has one of the chosen smells that the test had.",
            "**`no-new-smell`:** no changed test has a kind of smell that it didn't have, no new test has one that the changed test " +
            "didn't have.",
            "**`tests-kept`:** the test is still there under its name, and so is every other test of the project.",
            "**`assertions-kept`:** the test and the new ones together still have an assertion, if it had one.",
            "**`only-test-class`:** no code or project file but that of the test changed.",
            "**`lines-kept`:** every line of production code that the tests ran before is still run.",
            "**`mutants-kept`:** every mutant that was killed before, or that made the tests run too long, still is."
        ],
        Notes =
        [
            "Each condition is saved by itself, with a number before and after where it has one, so a study can also count them " +
            "in another way. `assertions-kept` allows fewer assertions: what they checked is what the mutants show, and the " +
            "numbers say how many went.",
            "XNoseNext decides whether the smell is there. The [table of smells](../components/measurements.md#test-smells) says " +
            "what it looks at, and the prompts say the same. A smell that moves into a helper method isn't seen there any more.",
            "`lack-of-cohesion` of a whole class isn't looked at, because any change of a test can tip it.",
            "Lines and mutants are those of the project of the method that the test is measured with. What the test also runs in " +
            "other projects isn't compared.",
            "A flaky line or mutant of another test can break a condition without the change being at fault. Names in " +
            "`attempt_checks.detail` help to look at it.",
            "Coverage and the mutation score of the attempt are recorded as for every task, and decide nothing here."
        ],
        Recorded = "`attempts.outcome`, and `attempt_checks` with a row for each condition")]
    public static TaskVerdict Outcome(AttemptEvidence attempt)
    {
        return Judge(attempt, SmellGone, "The smell is gone", "the smell is still there");
    }

    /// <param name="goal">The condition that says whether the attempt did what it was for.</param>
    internal static TaskVerdict Judge(AttemptEvidence attempt, string goal, string reached, string missed)
    {
        if (!attempt.Compiled)
            return new(GeneratedTestClassification.ValidationFailed, "The code didn't compile.");
        if (!attempt.TestsRan)
            return new(GeneratedTestClassification.ValidationFailed, "No test ran.");

        if (!attempt.AllTestsPassed)
            return attempt.Checks.Any(x => x.Name == goal && x.Held == true)
                ? new(GeneratedTestClassification.FailedEvidencePositive, $"{reached}, but not every test passes.")
                : new(GeneratedTestClassification.ValidationFailed, $"Not every test passes, and {missed}.");

        var broken = attempt.Checks.Where(x => x.Held == false).Select(x => x.Name).ToList();
        if (broken.Count > 0)
            return new(GeneratedTestClassification.ValidatedLowImpact,
                $"Every test passes, but this doesn't hold: {string.Join(", ", broken)}.");

        var unknown = attempt.Checks.Where(x => x.Held == null).Select(x => x.Name).ToList();
        if (unknown.Count > 0 || attempt.Checks.Count == 0)
            return new(GeneratedTestClassification.ValidatedImpactUnknown,
                $"Every test passes, but this isn't known: {(unknown.Count > 0 ? string.Join(", ", unknown) : "any condition")}.");

        return new(GeneratedTestClassification.ValidatedEvidencePositive,
            $"{reached}, every test passes, and nothing was lost.");
    }
}
