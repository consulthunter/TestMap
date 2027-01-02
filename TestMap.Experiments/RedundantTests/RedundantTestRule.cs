using TestMap.Rules;

namespace TestMap.Experiments.RedundantTests;

/// <param name="Id">The test method.</param>
/// <param name="Name">With its class. It decides the order of tests that do the same.</param>
/// <param name="NotJudged">Why nothing is said about this test. Null when something is.</param>
/// <param name="CanReplace">Whether this test can take the place of another one.</param>
public sealed record TestToJudge(int Id, string Name, string? NotJudged = null, bool CanReplace = true);

/// <summary>What the tests did to one mutant in one report.</summary>
/// <param name="Reached">The tests that ran it. Those that killed it are among them.</param>
/// <param name="Killed">The tests that failed because of it.</param>
/// <param name="WasTested">False for one that Stryker found tests for and then left out.</param>
/// <param name="IsStatic">In code that runs once for all tests, so which of them reached it means nothing.</param>
/// <param name="ReachedProblem">Why a test that ran it can be missing. Null when none is.</param>
/// <param name="KilledProblem">The same for one that killed it.</param>
public sealed record MutantTests(
    IReadOnlyCollection<int> Reached, IReadOnlyCollection<int> Killed, bool WasTested = true, bool IsStatic = false,
    string? ReachedProblem = null, string? KilledProblem = null);

public enum RedundancyVerdict
{
    NotJudged,
    Needed,
    PossiblyRedundant
}

/// <param name="Reason">Why it isn't judged. Empty otherwise.</param>
/// <param name="CanGo">Whether it is in the one set that can go together.</param>
/// <param name="ReplacedBy">
/// The tests that together do to the mutants what this one does. For one that can go, all of them stay.
/// </param>
/// <param name="OnlyItKills">How many mutants no other test kills.</param>
/// <param name="OnlyItReaches">How many mutants no other test runs.</param>
public sealed record TestRedundancy(
    TestToJudge Test, RedundancyVerdict Verdict, string Reason, bool CanGo, IReadOnlyList<TestToJudge> ReplacedBy,
    int Killed, int Reached, int OnlyItKills, int OnlyItReaches);

/// <summary>Finds the tests that do nothing to the mutants that the others don't do.</summary>
public static class RedundantTestRule
{
    public const string NoMutant = "It reaches no mutant that was tested.";

    [Rule(RuleGroup.Tests, 5, "redundant-test", "Which tests add nothing to the others?",
        Steps =
        [
            "Not judged: the test is [flaky](#flaky-test), or didn't pass in the baseline.",
            "**Needed:** it is the only one that kills a mutant, or the only one that runs it.",
            "Not judged: it runs no mutant that was tested.",
            "Not judged: it runs a mutant whose list of tests isn't whole. Stryker doesn't say which test found a mutant that " +
            "made the tests run too long, and a test that isn't found in the code can't be named.",
            "**Possibly redundant:** every mutant that it kills is also killed by another test, and every mutant that it runs is " +
            "also run by another one.",
            "**The set that can go together:** the possibly redundant tests are looked at in a fixed order, and each one goes when " +
            "the rule still holds without those that went before it. First those that kill the fewest mutants, then those that run " +
            "the fewest, then the last one by name."
        ],
        Notes =
        [
            "Being redundant belongs to a set. Each of two equal tests is redundant by itself, and only one of them can go.",
            "A test that is flaky or didn't pass takes the place of no other.",
            "Of a mutant in code that runs once for all tests (static), only the tests that killed it count. Stryker can't tell who " +
            "ran it, and one that made the tests run too long doesn't count.",
            "A mutant counts once for each report that it is in, so that no report of the repository loses one.",
            "It says nothing about code without mutants, and nothing about what a test tells its reader. A line that only this " +
            "test covers and that has no mutant isn't noticed.",
            "About two in a hundred killing tests are missing from Stryker's lists by accident. So a test that is needed for a " +
            "single mutant may not be.",
            "Without a saved image of the repository nobody knows which tests are flaky, and the command says so.",
            "The same is asked about a generated test: needed means that it does something that no test of the repository did, " +
            "and possibly redundant that it repeats them. An attempt has only the mutants of its target method, or of its file."
        ],
        Recorded = "the file that [`redundant-tests`](../components/measurements.md#redundant-tests) writes")]
    public static IReadOnlyList<TestRedundancy> Judge(
        IReadOnlyList<TestToJudge> tests, IReadOnlyList<MutantTests> mutants)
    {
        var lists = new Lists(tests, mutants);
        var found = tests.ToDictionary(x => x.Id, test => JudgeOne(test, lists));

        // One after the other: without one that went, its mutants have one test less, and the next one may have become needed.
        var gone = new HashSet<int>();
        foreach (var test in found.Values
                     .Where(x => x.Verdict == RedundancyVerdict.PossiblyRedundant && x.Test.CanReplace)
                     .OrderBy(x => x.Killed)
                     .ThenBy(x => x.Reached)
                     .ThenByDescending(x => x.Test.Name, StringComparer.Ordinal)
                     .ThenByDescending(x => x.Test.Id)
                     .Select(x => x.Test))
            if (lists.IsDoneByOthers(test.Id))
            {
                lists.Remove(test.Id);
                gone.Add(test.Id);
            }

        var before = new Lists(tests, mutants);
        var stay = tests.Where(x => x.CanReplace && !gone.Contains(x.Id)).ToList();
        var all = tests.Where(x => x.CanReplace).ToList();
        return tests
            .Select(x => found[x.Id])
            .Select(x => x.Verdict != RedundancyVerdict.PossiblyRedundant
                ? x
                : x with
                {
                    CanGo = gone.Contains(x.Test.Id),
                    ReplacedBy = before.FindReplacements(x.Test.Id, gone.Contains(x.Test.Id) ? stay : all)
                })
            .ToList();
    }

    private static TestRedundancy JudgeOne(TestToJudge test, Lists lists)
    {
        var (onlyItKills, onlyItReaches) = lists.CountOwn(test.Id);
        var (verdict, reason) =
            test.NotJudged != null ? (RedundancyVerdict.NotJudged, test.NotJudged)
            : onlyItKills + onlyItReaches > 0 ? (RedundancyVerdict.Needed, string.Empty)
            : !lists.ReachesATestedMutant(test.Id) ? (RedundancyVerdict.NotJudged, NoMutant)
            : lists.FindProblem(test.Id) is { } problem ? (RedundancyVerdict.NotJudged, problem)
            : (RedundancyVerdict.PossiblyRedundant, string.Empty);
        return new TestRedundancy(
            test, verdict, reason, false, [], lists.CountKilled(test.Id), lists.CountReached(test.Id), onlyItKills, onlyItReaches);
    }

    /// <summary>Something that has to stay done: a mutant to kill, or one to run.</summary>
    private sealed record Duty(int Mutant, bool IsKill);

    /// <summary>Who does what, and how many of them are left that can take the place of another one.</summary>
    private sealed class Lists
    {
        private readonly IReadOnlyList<MutantTests> _mutants;
        private readonly Dictionary<int, TestToJudge> _tests;
        private readonly ILookup<int, Duty> _duties;
        private readonly HashSet<int>[] _killers;
        private readonly HashSet<int>[] _runners;

        public Lists(IReadOnlyList<TestToJudge> tests, IReadOnlyList<MutantTests> mutants)
        {
            _mutants = mutants;
            _tests = tests.ToDictionary(x => x.Id);
            _killers = mutants.Select(x => x.Killed.Where(CanReplace).ToHashSet()).ToArray();
            _runners = mutants.Select(x => x.Reached.Union(x.Killed).Where(CanReplace).ToHashSet()).ToArray();
            _duties = mutants
                .SelectMany((mutant, index) => mutant.Killed.Distinct().Select(test => (test, new Duty(index, true)))
                    .Concat(mutant.IsStatic
                        ? []
                        : mutant.Reached.Union(mutant.Killed).Select(test => (test, new Duty(index, false)))))
                .ToLookup(x => x.test, x => x.Item2);
        }

        public int CountKilled(int test) => _duties[test].Count(x => x.IsKill);

        public int CountReached(int test) => _duties[test].Count(x => !x.IsKill);

        public (int Kills, int Runs) CountOwn(int test)
        {
            // Where a test can be missing in the list, this one may not be the only one.
            var own = _duties[test]
                .Where(x => (x.IsKill ? _mutants[x.Mutant].KilledProblem : _mutants[x.Mutant].ReachedProblem) == null)
                .Where(x => !IsDoneByAnother(x, test))
                .ToList();
            return (own.Count(x => x.IsKill), own.Count(x => !x.IsKill));
        }

        public bool ReachesATestedMutant(int test) =>
            _duties[test].Any(x => x.IsKill || _mutants[x.Mutant].WasTested);

        public string? FindProblem(int test) =>
            _duties[test].Select(x => _mutants[x.Mutant]).Where(x => !x.IsStatic)
                .Select(x => x.ReachedProblem ?? x.KilledProblem).FirstOrDefault(x => x != null);

        public bool IsDoneByOthers(int test) => _duties[test].All(x => IsDoneByAnother(x, test));

        public void Remove(int test)
        {
            foreach (var duty in _duties[test]) By(duty).Remove(test);
        }

        /// <summary>Few tests that together do all that this one does: again and again the one that does most of what is left.</summary>
        public IReadOnlyList<TestToJudge> FindReplacements(int test, IReadOnlyList<TestToJudge> among)
        {
            var allowed = among.Select(x => x.Id).Where(x => x != test).ToHashSet();
            var left = _duties[test].ToHashSet();
            var does = new Dictionary<int, int>();
            foreach (var other in left.SelectMany(x => By(x)).Where(allowed.Contains))
                does[other] = does.GetValueOrDefault(other) + 1;

            var chosen = new List<TestToJudge>();
            while (left.Count > 0 && does.Count > 0)
            {
                var best = does
                    .OrderByDescending(x => x.Value)
                    .ThenBy(x => _tests[x.Key].Name, StringComparer.Ordinal)
                    .ThenBy(x => x.Key)
                    .First();
                if (best.Value == 0) break;

                chosen.Add(_tests[best.Key]);
                foreach (var duty in left.Where(x => By(x).Contains(best.Key)).ToList())
                {
                    left.Remove(duty);
                    foreach (var other in By(duty).Where(does.ContainsKey)) does[other]--;
                }
            }

            return chosen;
        }

        private bool CanReplace(int test) => _tests.TryGetValue(test, out var found) && found.CanReplace;

        private bool IsDoneByAnother(Duty duty, int test)
        {
            var by = By(duty);
            return by.Count > (by.Contains(test) ? 1 : 0);
        }

        private HashSet<int> By(Duty duty) => (duty.IsKill ? _killers : _runners)[duty.Mutant];
    }
}
