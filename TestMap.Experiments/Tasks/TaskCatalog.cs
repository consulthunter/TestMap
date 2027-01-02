using TestMap.Models.Configuration;
using TestMap.Models.Configuration.Testing.Generation;
using TestMap.Services.StaticAnalysis.Enrichment;

namespace TestMap.Experiments.Tasks;

/// <summary>The tasks that a config can pick, by name.</summary>
public sealed class TaskCatalog(params IReadOnlyList<ITaskDefinition> tasks)
{
    public static TaskCatalog BuiltIn { get; } = new(new AddTestsTask(), new RemoveSmellTask(), new ReduceTestsTask());

    public IReadOnlyList<ITaskDefinition> All { get; } = tasks;

    public ITaskDefinition Get(string? name)
    {
        return All.FirstOrDefault(x => x.Name.Equals(name?.Trim(), StringComparison.OrdinalIgnoreCase))
               ?? throw new InvalidOperationException(
                   $"There is no task '{name}'. Known are: {string.Join(", ", All.Select(x => $"'{x.Name}'"))}.");
    }

    /// <summary>The task of an experiment. Stops when the config names a setting that means nothing for it.</summary>
    public ITaskDefinition ForExperiment(ExperimentConfig config)
    {
        var task = Get(config.Task);
        RequireUsable(task, config.NamedCandidateSettings.Select(x => x with { Name = $"ExperimentConfig.{x.Name}" }));
        config.CandidateGaps.Validate("ExperimentConfig.CandidateGaps");
        if (task.CandidateSettings.Contains(CandidateSetting.Smells)) RequireSmells(task, config.CandidateSmells);
        return task;
    }

    /// <summary>
    /// The task of a run of <c>generate-tests</c>. It takes the coverage thresholds from the section of the experiment.
    /// </summary>
    public ITaskDefinition ForGenerateTests(TestMapConfig config)
    {
        var generation = config.TestingConfig.GenerationConfig;
        var task = Get(generation.Task);
        if (task.OnlyInExperiments)
            throw new InvalidOperationException(
                $"The task '{task.Name}' is only for experiments, and generate-tests can't do it. Choose another " +
                "TestingConfig.GenerationConfig.Task, or run an experiment.");

        RequireUsable(task,
        [
            .. generation.TargetSelection.NamesStrategy
                ? [new NamedCandidateSetting(
                    CandidateSetting.SelectionStrategy, "TestingConfig.GenerationConfig.TargetSelection.Strategy")]
                : Array.Empty<NamedCandidateSetting>(),
            .. generation.TargetSelection.CandidateGaps.IsNamed
                ? [new NamedCandidateSetting(
                    CandidateSetting.Gaps, "TestingConfig.GenerationConfig.TargetSelection.CandidateGaps")]
                : Array.Empty<NamedCandidateSetting>(),
            .. config.ExperimentConfig.NamedCandidateSettings
                .Where(x => x.Setting == CandidateSetting.CoverageThreshold)
                .Select(x => x with { Name = $"ExperimentConfig.{x.Name}" })
        ]);
        generation.TargetSelection.CandidateGaps.Validate("TestingConfig.GenerationConfig.TargetSelection.CandidateGaps");
        return task;
    }

    /// <summary>Checks the config before anything runs, so that a mistake doesn't show after the tests of a repository have run.</summary>
    public void Validate(TestMapConfig config, RunMode mode)
    {
        switch (mode)
        {
            case RunMode.Experiment:
                ForExperiment(config.ExperimentConfig);
                break;
            case RunMode.GenerateTests:
                ForGenerateTests(config);
                break;
            case RunMode.CollectTests:
                // It counts the candidates that an experiment with this config would have.
                Get(config.ExperimentConfig.Task);
                break;
        }
    }

    private static void RequireSmells(ITaskDefinition task, IReadOnlyList<string> smells)
    {
        var known = string.Join(", ", TestSmellKinds.OfATest.Keys);
        if (smells.Count == 0)
            throw new InvalidOperationException(
                $"The task '{task.Name}' needs the test smells to work on in ExperimentConfig.CandidateSmells. Known are: {known}.");

        var unknown = smells.Where(x => !TestSmellKinds.OfATest.ContainsKey(x.Trim().ToLowerInvariant())).ToList();
        if (unknown.Count == 0) return;
        var ofAClass = unknown.Contains(TestSmellKinds.OfAClass, StringComparer.OrdinalIgnoreCase)
            ? $" '{TestSmellKinds.OfAClass}' belongs to a whole class, and this task changes one test."
            : string.Empty;
        throw new InvalidOperationException(
            $"ExperimentConfig.CandidateSmells has {string.Join(" and ", unknown.Select(x => $"'{x}'"))}, which no test can " +
            $"have.{ofAClass} Known are: {known}.");
    }

    private static void RequireUsable(ITaskDefinition task, IEnumerable<NamedCandidateSetting> named)
    {
        var useless = named.Where(x => !task.CandidateSettings.Contains(x.Setting)).Select(x => x.Name).ToList();
        if (useless.Count > 0)
            throw new InvalidOperationException(
                $"The task '{task.Name}' can't use {string.Join(" and ", useless)}, because its candidates aren't chosen " +
                "by that. Remove it from the config.");
    }
}
