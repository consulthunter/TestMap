namespace TestMap.Rules;

/// <summary>
/// Which methods an experiment may choose. The other two rules of this group stand beside the query and the
/// ordering they describe.
/// </summary>
public static class SelectionRules
{
    /// <returns>Why the method can't be chosen, or an empty text when it can.</returns>
    [Rule(RuleGroup.Selection, 2, "eligible-method", "Can an experiment choose this method?",
        Steps =
        [
            "No, when no existing test was found for it.",
            "No, when the repository's own tests haven't been run yet.",
            "No, when the existing test isn't in the results of that run.",
            "No, when the existing test didn't pass there.",
            "Otherwise yes."
        ],
        Notes =
        [
            "The newest run of the repository's own tests counts, never one that measured an attempt. A test with several " +
            "cases, such as a theory, passed only when every case passed."
        ],
        Recorded = "`candidate_inventory.is_experiment_eligible`, with the reason in `ineligibility_reason`")]
    public static string IneligibilityReason(bool hasExistingTest, string baselineRunId, string existingTestOutcome)
    {
        if (!hasExistingTest) return "No paired existing test was identified.";
        if (string.IsNullOrWhiteSpace(baselineRunId)) return "No baseline test run was found.";
        if (string.IsNullOrWhiteSpace(existingTestOutcome)) return "The paired test was not found in baseline results.";
        if (!string.Equals(existingTestOutcome, "Passed", StringComparison.OrdinalIgnoreCase))
            return $"The paired test outcome was '{existingTestOutcome}', not 'Passed'.";

        return string.Empty;
    }
}
