using TestMap.Models.Testing;

namespace TestMap.Rules;

/// <summary>
/// The versions of the rules. Raise a group's number when one of its rules decides differently, so that rows
/// made by different rules can be told apart. A clearer description needs no new number.
/// </summary>
public static class RuleVersions
{
    public const string Tests = "tests-2";
    public const string Environment = "environment-7";
    public const string Selection = "selection-5";
    public const string Tasks = "tasks-1";
    public const string Outcome = "outcome-2";

    /// <summary>Every version in one text, as it is saved with a run.</summary>
    public const string All = $"{Tests} {Environment} {Selection} {Tasks} {Outcome} {AssertionCounts.RulesVersion}";

    public static string For(RuleGroup group)
    {
        return group switch
        {
            RuleGroup.Tests => Tests,
            RuleGroup.Environment => Environment,
            RuleGroup.Selection => Selection,
            RuleGroup.Tasks => Tasks,
            RuleGroup.Outcome => Outcome,
            _ => throw new ArgumentOutOfRangeException(nameof(group), group, null)
        };
    }
}
