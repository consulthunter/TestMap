using TestMap.Models.Configuration;
using TestMap.Models.Configuration.Testing.Generation;

namespace TestMap.Services.TestGeneration.Tasks;

/// <summary>Every task that a config can name.</summary>
public sealed class TaskCatalog(IReadOnlyList<TaskDefinition> tasks)
{
    public static TaskCatalog BuiltIn { get; } = new([AddTestsTask.Definition]);

    /// <param name="name">In any of the spellings that a config allows: <c>TestSuiteExpansion</c> or <c>test-suite-expansion</c>.</param>
    public TaskDefinition Get(string? name)
    {
        return tasks.FirstOrDefault(x => string.Equals(
                   x.Name, name?.Trim().Replace("-", string.Empty), StringComparison.OrdinalIgnoreCase))
               ?? throw new InvalidOperationException(
                   $"There is no task '{name}'. Objective can be: {string.Join(", ", tasks.Select(x => x.Name))}.");
    }

    /// <summary>The task that a config names, when it can be used there and with the other settings.</summary>
    /// <param name="selection">The settings that say which targets to choose.</param>
    public TaskDefinition Require(
        string? name, TaskUse use, IEnumerable<TestGenerationApproach> approaches, ExperimentConfig selection)
    {
        var task = Get(name);
        if (!task.Use.HasFlag(use))
            throw new InvalidOperationException(use == TaskUse.GenerateTests
                ? $"The task '{task.Name}' is only for experiments, so generate-tests can't use it."
                : $"The task '{task.Name}' is only for generate-tests, so an experiment can't use it.");

        foreach (var approach in approaches)
            if (!task.Approaches.Contains(approach))
                throw new InvalidOperationException(
                    $"Generation approach '{approach}' is not supported for the task '{task.Name}'.");

        var unusable = SelectionSettings.SetIn(selection).Except(task.SelectionSettings).ToList();
        if (unusable.Count > 0)
            throw new InvalidOperationException(
                $"The task '{task.Name}' can't use {string.Join(", ", unusable)}. Remove it from the config, or choose " +
                "another task.");
        return task;
    }

    /// <summary>
    /// Stops a run whose config names a task that it can't have, before the tests of a repository run. Commands that have no
    /// task ignore it.
    /// </summary>
    public void RequireConfigured(TestMapConfig config, RunMode mode)
    {
        var experiment = config.ExperimentConfig;
        var generation = config.TestingConfig.GenerationConfig;
        if (mode == RunMode.Experiment)
            Require(experiment.Objective, TaskUse.Experiments, experiment.Approaches, experiment);
        else if (mode == RunMode.GenerateTests)
            Require(
                generation.Objective, TaskUse.GenerateTests, [generation.Strategy],
                new ExperimentConfig
                {
                    CandidateSelectionStrategy = generation.TargetSelection.Strategy,
                    MinCoverageThreshold = experiment.MinCoverageThreshold,
                    MaxCoverageThreshold = experiment.MaxCoverageThreshold
                });
    }
}
