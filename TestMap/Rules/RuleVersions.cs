using TestMap.Models.Testing;
using TestMap.Services.Tasks;

namespace TestMap.Rules;

/// <summary>
/// The versions of the rules. Raise a group's number when one of its rules decides differently, so that rows
/// made by different rules can be told apart. A clearer description needs no new number.
/// </summary>
public static class RuleVersions
{
    public const string Tests = "tests-2";
    public const string Environment = "environment-7";
    public const string Selection = "selection-6";
    public const string Outcome = "outcome-3";

    /// <summary>Every version in one text, as it is saved with a run.</summary>
    public const string All = $"{Tests} {Environment} {Selection} {Outcome} {AssertionCounts.RulesVersion}";

    /// <summary>
    /// The versions that an experiment about a task is saved with. A task isn't in <see cref="All"/>, because it changes
    /// nothing about what is collected from a repository.
    /// </summary>
    public static string For(ITaskDefinition task)
    {
        return $"{All} {NameOf(task)}";
    }

    /// <summary>Whether an experiment that was saved with these versions had the task as it is now.</summary>
    public static bool HasTask(string versions, ITaskDefinition task)
    {
        return versions.Split(' ').Contains(NameOf(task));
    }

    /// <summary>A task with its version, such as <c>add-tests-1</c>.</summary>
    public static string NameOf(ITaskDefinition task)
    {
        return $"{task.Name}-{task.Version}";
    }

    public static string For(RuleGroup group)
    {
        return group switch
        {
            RuleGroup.Tests => Tests,
            RuleGroup.Environment => Environment,
            RuleGroup.Selection => Selection,
            RuleGroup.Outcome => Outcome,
            _ => throw new ArgumentOutOfRangeException(nameof(group), group, null)
        };
    }
}
