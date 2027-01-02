using TestMap.Experiments.RedundantTests;
using static TestMap.Experiments.RedundantTests.RedundancyVerdict;

namespace TestMap.UnitTests.RedundantTests;

[Trait("Category", "Unit")]
public sealed class RedundantTestRuleTests
{
    /// <summary>The made-up project: A and B are equal, C does less than they do, and D is the only one for one mutant.</summary>
    [Fact]
    public void EqualTests_OneThatDoesLess_AndANeededOne()
    {
        var found = Judge(
            [Test("A"), Test("B"), Test("C"), Test("D")],
            Killed("AB", by: "AB"), Survived("ABC"), Killed("ABCD", by: "ABCD"), Killed("D", by: "D"));

        Assert.Equal([PossiblyRedundant, PossiblyRedundant, PossiblyRedundant, Needed], found.Select(x => x.Verdict));
        // Any one of the equal tests can go, and only one of them: the last one by name.
        Assert.Equal(["B", "C"], found.Where(x => x.CanGo).Select(x => x.Test.Name));
        Assert.Equal(["B", "A", "A", ""], found.Select(Replacements));
        Assert.Equal((2, 3, 0, 0), Numbers(found[0]));
        Assert.Equal((2, 2, 1, 1), Numbers(found[3]));
    }

    [Fact]
    public void TheWholeSet_CanGoTogether()
    {
        var tests = new[] { Test("A"), Test("B"), Test("C"), Test("D"), Test("E"), Test("F") };
        MutantTests[] mutants =
        [
            Killed("ABC", by: "AB"), Killed("BCD", by: "CD"), Killed("DEF", by: "EF"), Survived("AF"), Killed("ACE", by: "ACE"),
            Survived("BD"), Timeout("AB")
        ];

        var gone = Judge(tests, mutants).Where(x => x.CanGo).Select(x => x.Test.Id).ToHashSet();

        Assert.NotEmpty(gone);
        Assert.All(mutants, mutant =>
        {
            Assert.Contains(mutant.Reached, x => !gone.Contains(x));
            if (mutant.Killed.Count > 0) Assert.Contains(mutant.Killed, x => !gone.Contains(x));
        });
        // And the set is as large as it can be in its order: each of the others has something of its own now.
        var left = tests.Where(x => !gone.Contains(x.Id)).ToList();
        Assert.DoesNotContain(
            Judge(left, [.. mutants.Select(x => x with
            {
                Reached = x.Reached.Where(y => !gone.Contains(y)).ToList(), Killed = x.Killed.Where(y => !gone.Contains(y)).ToList()
            })]),
            x => x.Verdict == PossiblyRedundant);
    }

    [Fact]
    public void AReplacement_CanBeSeveralTests_AndOnlyThoseThatStay()
    {
        var found = Judge(
            [Test("All"), Test("Left"), Test("Right"), Test("Small")],
            new MutantTests([Id("All"), Id("Left")], [Id("All"), Id("Left")]),
            new MutantTests([Id("All"), Id("Right")], [Id("All"), Id("Right")]),
            new MutantTests([Id("Left")], [Id("Left")]),
            new MutantTests([Id("Right")], [Id("Right")]),
            new MutantTests([Id("All"), Id("Small")], []),
            new MutantTests([Id("All"), Id("Small"), Id("Right")], []));

        // Small goes first, so nothing but All runs its mutant any more, and All has to stay.
        Assert.Equal(["Small"], found.Where(x => x.CanGo).Select(x => x.Test.Name));
        Assert.Equal("All", Replacements(found[3]));
        Assert.Equal(PossiblyRedundant, found[0].Verdict);
        Assert.Equal("Right, Left, Small", Replacements(found[0]));
    }

    /// <summary>Running a mutant that survives is a reason to stay too, because it is covered code.</summary>
    [Fact]
    public void ATestThatOnlyRunsAMutantByItself_IsNeeded()
    {
        var found = Judge([Test("A"), Test("B")], Killed("AB", by: "AB"), Survived("A"));

        Assert.Equal([Needed, PossiblyRedundant], found.Select(x => x.Verdict));
        Assert.Equal((1, 2, 0, 1), Numbers(found[0]));
    }

    [Theory]
    [InlineData("flaky", "It is flaky.")]
    [InlineData("nothing", RedundantTestRule.NoMutant)]
    [InlineData("left out", RedundantTestRule.NoMutant)]
    [InlineData("timeout", "Nobody knows which test did it.")]
    [InlineData("other test", "There is another test.")]
    public void WhatIsNotJudged_HasAReason(string what, string reason)
    {
        var (test, mutant) = what switch
        {
            "flaky" => (Test("A") with { NotJudged = reason, CanReplace = false }, Killed("AB", by: "AB")),
            "nothing" => (Test("A"), Killed("B", by: "B")),
            "left out" => (Test("A"), Survived("AB") with { WasTested = false }),
            "timeout" => (Test("A"), Timeout("AB")),
            _ => (Test("A"), Killed("AB", by: "AB") with { ReachedProblem = reason })
        };

        var found = Judge([test, Test("B")], mutant);

        Assert.Equal((NotJudged, reason, false), (found[0].Verdict, found[0].Reason, found[0].CanGo));
    }

    /// <summary>A flaky test may pass when it shouldn't, so it isn't what another test is given up for.</summary>
    [Fact]
    public void ATestThatCannotReplace_LeavesTheOtherOneNeeded()
    {
        var found = Judge([Test("A"), Test("B") with { NotJudged = "flaky", CanReplace = false }], Killed("AB", by: "AB"));

        Assert.Equal([Needed, NotJudged], found.Select(x => x.Verdict));
    }

    /// <summary>What is certain is said also when a list isn't whole: nobody else runs this mutant.</summary>
    [Fact]
    public void TheOnlyTestOfAMutantThatTimedOut_IsNeeded()
    {
        var found = Judge([Test("A"), Test("B")], Timeout("A"), Killed("AB", by: "AB"));

        Assert.Equal([Needed, PossiblyRedundant], found.Select(x => x.Verdict));
        Assert.Equal((1, 2, 0, 1), Numbers(found[0]));
    }

    /// <summary>Stryker runs all tests on a static mutant, so only who killed it counts.</summary>
    [Fact]
    public void AStaticMutant_CountsForThoseThatKillIt()
    {
        var mutant = new MutantTests([Id("A"), Id("B"), Id("C")], [Id("A")], IsStatic: true, KilledProblem: null);

        var found = Judge([Test("A"), Test("B"), Test("C")], mutant, Survived("BC"), Timeout("ABC") with { IsStatic = true });

        Assert.Equal([Needed, PossiblyRedundant, PossiblyRedundant], found.Select(x => x.Verdict));
        Assert.Equal((1, 0, 1, 0), Numbers(found[0]));
    }

    /// <summary>For a generated test the question is the same, and it takes the place of none of the repository's.</summary>
    [Fact]
    public void AGeneratedTest_IsComparedWithTheRepositorys()
    {
        var found = Judge(
            [
                Test("A") with { NotJudged = "" }, Test("New") with { CanReplace = false }, Test("Repeats") with { CanReplace = false }
            ],
            new MutantTests([Id("A"), Id("New"), Id("Repeats")], [Id("A"), Id("New"), Id("Repeats")]),
            new MutantTests([Id("New")], [Id("New")]),
            new MutantTests([Id("New"), Id("A")], [Id("New")]));

        Assert.Equal([NotJudged, Needed, PossiblyRedundant], found.Select(x => x.Verdict));
        Assert.Equal((3, 3, 2, 1), Numbers(found[1]));
        Assert.Equal(("A", false), (Replacements(found[2]), found[2].CanGo));
    }

    private static IReadOnlyList<TestRedundancy> Judge(IReadOnlyList<TestToJudge> tests, params MutantTests[] mutants)
    {
        return RedundantTestRule.Judge(tests, mutants);
    }

    private static int Id(string name) => name.Length == 1 ? name[0] : name.Sum(x => x * 7) + name[0];

    private static TestToJudge Test(string name) => new(Id(name), name);

    private static MutantTests Killed(string run, string by) => new([.. run.Select(x => (int)x)], [.. by.Select(x => (int)x)]);

    private static MutantTests Survived(string run) => Killed(run, "");

    private static MutantTests Timeout(string run) =>
        Survived(run) with { KilledProblem = "Nobody knows which test did it." };

    private static string Replacements(TestRedundancy found) => string.Join(", ", found.ReplacedBy.Select(x => x.Name));

    private static (int, int, int, int) Numbers(TestRedundancy found) =>
        (found.Killed, found.Reached, found.OnlyItKills, found.OnlyItReaches);
}
