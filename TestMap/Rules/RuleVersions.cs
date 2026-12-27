using TestMap.Models.Testing;

namespace TestMap.Rules;

/// <summary>
/// The versions of the rules. Raise a group's number when one of its rules decides differently, so that rows
/// made by different rules can be told apart. A clearer description needs no new number.
/// </summary>
public static class RuleVersions
{
    public const string Environment = "environment-1";
    public const string Selection = "selection-1";
    public const string Outcome = "outcome-1";

    /// <summary>Every version in one text, as it is saved with a run.</summary>
    public const string All = $"{Environment} {Selection} {Outcome} {AssertionCounts.RulesVersion}";

    public static string For(RuleGroup group)
    {
        return group switch
        {
            RuleGroup.Environment => Environment,
            RuleGroup.Selection => Selection,
            RuleGroup.Outcome => Outcome,
            _ => throw new ArgumentOutOfRangeException(nameof(group), group, null)
        };
    }
}
