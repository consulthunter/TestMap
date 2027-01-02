using TestMap.Rules;

namespace TestMap.Experiments.Tasks;

/// <summary>The version of a task, beside those of the rules.</summary>
public static class TaskVersions
{
    /// <summary>
    /// The versions that an experiment about a task is saved with. A task isn't in <see cref="RuleVersions.All"/>, because it changes
    /// nothing about what is collected from a repository.
    /// </summary>
    public static string For(ITaskDefinition task)
    {
        return $"{RuleVersions.All} {NameOf(task)}";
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
}
