using TestMap.Rules;

namespace TestMap.Generation;

/// <summary>What the next prompt of a repair chain is told, and when the chain ends.</summary>
public static class RepairRules
{
    /// <param name="seesScores">The setting <c>ShowScoresInRepairs</c>.</param>
    /// <returns>Whether nothing is left to repair.</returns>
    [Rule(RuleGroup.Outcome, 10, "repair", "What does a repair see, and when is nothing left to repair?",
        Steps =
        [
            "**A repair sees** its last test, and what the build and the tests said about it. An agent sees the same when it runs them.",
            "**The chain ends** with the first attempt whose tests all [pass](#passed), also without a gain. Otherwise it ends " +
            "after the fifth attempt.",
            "**With `ShowScoresInRepairs` true,** the chain goes on after a pass without a [gain](#impact). The next prompt says " +
            "so, and has coverage and the mutation score before and after."
        ],
        Notes =
        [
            "Left out, the setting is false for `experiment`. Coverage and the mutation score are what a study compares, and an " +
            "agent isn't shown them either.",
            "Left out, it is true for `generate-tests`, which compares nothing and keeps only what made something better.",
            "The gaps that were found before the first attempt are in every prompt, whatever the setting says.",
            "Every attempt is measured in full either way."
        ],
        Recorded = "`showScoresInRepairs` in `experiment_matrix_work_items.effective_profile_json`")]
    public static bool IsFinished(bool passed, bool improved, bool seesScores)
    {
        return passed && (improved || !seesScores);
    }
}
