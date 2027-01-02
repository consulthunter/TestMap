using TestMap.Experiments.Tasks;
using TestMap.Models.Experiment;
using TestMap.Rules;

namespace TestMap.Experiments.Rules;

/// <param name="Id">A test that can go.</param>
/// <param name="ReplacedBy">The tests of its class that take its place. Each of them stays.</param>
public sealed record RedundantTest(int Id, IReadOnlyList<int> ReplacedBy);

/// <summary>Which tests are made smaller together, and what such a change is worth.</summary>
public static class TestGroupRules
{
    // The conditions, by the names that they are saved under. Three more are those of TestChangeRules.
    public const string GroupSmaller = "group-smaller";
    public const string OtherTestsKept = "other-tests-kept";

    // Numbers that are saved beside them and decide nothing.
    public const string TestCases = "test-cases";
    public const string TestFileLines = "test-file-lines";
    public const string RunningTime = "running-time-ms";

    private static readonly HashSet<string> Conditions =
    [
        GroupSmaller, OtherTestsKept, TestChangeRules.OnlyTestClass, TestChangeRules.LinesKept, TestChangeRules.MutantsKept
    ];

    /// <summary>Puts the tests that belong together into groups.</summary>
    [Rule(RuleGroup.Selection, 9, "test-group", "Which tests are a group that can become smaller?",
        Steps =
        [
            "**It starts from the set that can go together** ([redundant tests](#redundant-test)) in the newest baseline.",
            "**With each such test** come the tests of its class that take its place.",
            "**Two that share a test** are one group, and so on, until no two groups share one.",
            "**It is linked to a method** of production code. The one counts that most of its tests are linked to, and then the same " +
            "as for a [smell](#smell-candidate). The attempt is measured with the project of that method."
        ],
        Notes =
        [
            "A test of another class that takes a place isn't in the group. It has to stay as it is, so it goes on taking it.",
            "A group can have one test alone, when all that take its place are in other classes. Then removing it is the only way.",
            "Flaky tests, and those that didn't pass in the baseline, are in no group.",
            "The name of a group is its class and its tests. A saved list finds it again by that, so another commit, in which the " +
            "group has other tests, doesn't have it."
        ],
        Recorded = "`candidate_inventory`, and its tests in `candidate_tests`")]
    public static IReadOnlyList<IReadOnlyList<int>> Group(IReadOnlyList<RedundantTest> redundant)
    {
        var groups = new List<HashSet<int>>();
        foreach (var test in redundant)
        {
            HashSet<int> own = [test.Id, .. test.ReplacedBy];
            foreach (var other in groups.Where(x => x.Overlaps(own)).ToList())
            {
                own.UnionWith(other);
                groups.Remove(other);
            }

            groups.Add(own);
        }

        return groups.Select(x => (IReadOnlyList<int>)x.Order().ToList()).ToList();
    }

    public static string IneligibilityReason(bool isLinked)
    {
        return isLinked
            ? string.Empty
            : "No link from a test of the group to a method of production code was found, so nothing could be measured.";
    }

    [Rule(RuleGroup.Outcome, 12, "group-outcome", "When is a group of tests smaller without a loss?",
        Steps =
        [
            "`ValidationFailed`: the code didn't compile, or no test ran.",
            "`FailedEvidencePositive`: not every test [passes](#passed), and the group is smaller.",
            "`ValidationFailed`: not every test passes, and the group isn't smaller.",
            "`ValidatedLowImpact`: every test passes, and at least one of the conditions below doesn't hold.",
            "`ValidatedImpactUnknown`: every test passes, no condition is broken, and at least one couldn't be looked at.",
            "`ValidatedEvidencePositive`: every test passes, and all conditions hold.",
            "**`group-smaller`:** the tests of the group that are still there and all new tests are together fewer test methods than " +
            "the group had.",
            "**`other-tests-kept`:** every other test of the project is still there, with the same code.",
            "**`only-test-class`:** no code or project file but that of the group changed.",
            "**`lines-kept`:** every line of production code that the tests ran before is still run.",
            "**`mutants-kept`:** every mutant that was killed before, or that made the tests run too long, still is."
        ],
        Notes =
        [
            "Three tests that become one with three cases are fewer methods and not fewer cases. So three numbers are saved beside " +
            "the conditions, and decide nothing: `test-cases` of the group, `test-file-lines` (without empty lines), and " +
            "`running-time-ms` of the group, which differs between two runs of the same code.",
            "An attempt without tests in place of the group can succeed, when every test of it can go.",
            "What a test told its reader isn't measured, and neither is code without mutants: a check that no mutant notices can go " +
            "unseen.",
            "What is said about lines, mutants and flaky tests under [smell-outcome](#smell-outcome) is true here too."
        ],
        Recorded = "`attempts.outcome`, and `attempt_checks` with a row for each condition and number")]
    public static TaskVerdict Outcome(AttemptEvidence attempt)
    {
        return TestChangeRules.Judge(
            attempt with { Checks = attempt.Checks.Where(x => Conditions.Contains(x.Name)).ToList() },
            GroupSmaller, "The group is smaller", "the group isn't smaller");
    }
}
