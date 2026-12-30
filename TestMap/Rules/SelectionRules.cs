using System.Globalization;
using TestMap.Models.Configuration;
using TestMap.Models.Experiment;
using TestMap.Services.TestGeneration.TargetSelection;

namespace TestMap.Rules;

/// <summary>
/// Which methods an experiment may choose. The other rules of this group stand beside the query and the
/// ordering they describe.
/// </summary>
public static class SelectionRules
{
    /// <param name="coverageGap">Whether the line coverage is in the range of the config. Null when it wasn't measured.</param>
    /// <param name="lineRate">The line coverage, from 0 to 1.</param>
    /// <param name="mutants">The mutants of the method in its newest baseline.</param>
    [Rule(RuleGroup.Selection, 2, "gap", "What do the tests of a method leave open?",
        Steps =
        [
            "A **coverage gap**, when its measured line coverage is between `MinCoverageThreshold` and " +
            "`MaxCoverageThreshold` (0% to 99% by default). With several measurements in the range, the newest one counts.",
            "A **mutation gap**, when a test reached one of its mutants and every test still passed, so that the mutant " +
            "survived. Its line coverage doesn't matter for this one.",
            "Without a gap that `CandidateGaps.Kinds` asks for (`both` by default, `coverage` or `mutation`), the method " +
            "can't be chosen.",
            "With a coverage gap that was asked for, it counts in the group `Coverage`, also when it has both gaps. " +
            "Otherwise it counts in the group `Mutation`."
        ],
        Notes =
        [
            "A mutant that no test reached is no mutation gap. Its line isn't covered, so it shows in the coverage.",
            "What wasn't measured is no gap, and the reason says that it wasn't. The mutants of a method weren't measured " +
            "when none of them was killed, survived, timed out or was left unreached.",
            "The newest baseline that has mutants of the method counts, with every report of that run. A mutant that one of " +
            "its reports killed didn't survive."
        ],
        Recorded = "`candidate_inventory`: `has_coverage_gap`, `has_mutation_gap` (both empty when it wasn't measured), " +
                   "`gap_group` and `gap_reason`. The result files have the first three as `coverage_gap`, `mutation_gap` and " +
                   "`gap_group`")]
    public static CandidateGaps Gaps(bool? coverageGap, double? lineRate, IReadOnlyCollection<BaselineMutant> mutants)
    {
        var outcomes = mutants
            .GroupBy(x => x.MutantId)
            .Select(x => x.Select(mutant => mutant.Status).ToHashSet(StringComparer.OrdinalIgnoreCase))
            .Where(x => x.Overlaps(["Killed", "Timeout", "Survived", "NoCoverage"]))
            .ToList();
        var survived = outcomes.Count(x => x.Contains("Survived") && !x.Overlaps(["Killed", "Timeout"]));
        bool? mutationGap = outcomes.Count == 0 ? null : survived > 0;

        var coverage = lineRate == null
            ? "its line coverage wasn't measured"
            : $"its line coverage is {(lineRate.Value * 100).ToString("0.##", CultureInfo.InvariantCulture)}%";
        var mutation = outcomes.Count == 0
            ? "its mutants weren't measured"
            : $"{survived} of its {outcomes.Count} mutant(s) were reached and survived";
        return new CandidateGaps(coverageGap, mutationGap,
            $"{(coverageGap == true ? "Coverage gap" : "No coverage gap")}: {coverage}. " +
            $"{(mutationGap == true ? "Mutation gap" : "No mutation gap")}: {mutation}.");
    }

    /// <returns>The group that the method counts in, or null when it has no gap that was asked for.</returns>
    public static GapGroup? GroupOf(CandidateGaps gaps, GapKinds kinds)
    {
        if (gaps.Coverage == true && kinds != GapKinds.Mutation) return GapGroup.Coverage;
        if (gaps.Mutation == true && kinds != GapKinds.Coverage) return GapGroup.Mutation;
        return null;
    }

    public static string NoGapReason(CandidateGaps gaps, GapKinds kinds)
    {
        return kinds == GapKinds.Both
            ? gaps.Reason
            : $"The config asks for a {kinds.ToString().ToLowerInvariant()} gap (CandidateGaps.Kinds). {gaps.Reason}";
    }

    /// <returns>Why the method can't be chosen, or an empty text when it can.</returns>
    [Rule(RuleGroup.Selection, 3, "eligible-method", "Can an experiment choose this method?",
        Steps =
        [
            "No, without a [gap](#gap) that the config asks for.",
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
