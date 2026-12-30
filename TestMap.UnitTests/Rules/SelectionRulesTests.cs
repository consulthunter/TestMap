using TestMap.Models.Configuration;
using TestMap.Models.Experiment;
using TestMap.Rules;
using TestMap.Services.TestGeneration.TargetSelection;

namespace TestMap.UnitTests.Rules;

[Trait("Category", "Unit")]
public sealed class SelectionRulesTests
{
    [Theory]
    [InlineData("Survived,Killed", true, "Mutation gap: 1 of its 2 mutant(s) were reached and survived.")]
    [InlineData("Killed,Timeout", false, "No mutation gap: 0 of its 2 mutant(s) were reached and survived.")]
    [InlineData("NoCoverage", false, "No mutation gap: 0 of its 1 mutant(s) were reached and survived.")]
    [InlineData("Ignored,CompileError", null, "No mutation gap: its mutants weren't measured.")]
    [InlineData("", null, "No mutation gap: its mutants weren't measured.")]
    public void Gaps_OnlyAReachedMutantThatSurvivedIsAMutationGap(string statuses, bool? expected, string reason)
    {
        var mutants = statuses.Split(',', StringSplitOptions.RemoveEmptyEntries)
            .Select((status, index) => new BaselineMutant(index, status)).ToList();

        var gaps = SelectionRules.Gaps(false, 1, mutants);

        Assert.Equal(expected, gaps.Mutation);
        Assert.Equal($"No coverage gap: its line coverage is 100%. {reason}", gaps.Reason);
    }

    /// <summary>A mutant can be in the report of each solution that has its file.</summary>
    [Theory]
    [InlineData("Killed", false)]
    [InlineData("NoCoverage", true)]
    public void Gaps_MutantInTwoReports_SurvivedOnlyWhenNoneKilledIt(string other, bool expected)
    {
        var gaps = SelectionRules.Gaps(null, null, [new BaselineMutant(1, "Survived"), new BaselineMutant(1, other)]);

        Assert.Equal(expected, gaps.Mutation);
        Assert.Null(gaps.Coverage);
        Assert.StartsWith("No coverage gap: its line coverage wasn't measured.", gaps.Reason);
    }

    [Theory]
    [InlineData(true, true, GapKinds.Both, GapGroup.Coverage)]
    [InlineData(false, true, GapKinds.Both, GapGroup.Mutation)]
    [InlineData(null, true, GapKinds.Both, GapGroup.Mutation)]
    [InlineData(true, null, GapKinds.Both, GapGroup.Coverage)]
    [InlineData(false, null, GapKinds.Both, null)]
    [InlineData(true, true, GapKinds.Coverage, GapGroup.Coverage)]
    [InlineData(false, true, GapKinds.Coverage, null)]
    [InlineData(true, true, GapKinds.Mutation, GapGroup.Mutation)]
    [InlineData(true, false, GapKinds.Mutation, null)]
    public void GroupOf_CountsAMethodOnce(bool? coverage, bool? mutation, GapKinds kinds, GapGroup? expected)
    {
        Assert.Equal(expected, SelectionRules.GroupOf(new CandidateGaps(coverage, mutation, "x"), kinds));
    }
}
