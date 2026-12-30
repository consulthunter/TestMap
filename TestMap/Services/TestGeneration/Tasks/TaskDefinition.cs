using TestMap.Models.Configuration;
using TestMap.Models.Configuration.Testing.Generation;
using TestMap.Models.Experiment;
using TestMap.Services.TestGeneration.Validation;

namespace TestMap.Services.TestGeneration.Tasks;

/// <summary>Where a config may ask for a task.</summary>
[Flags]
public enum TaskUse
{
    Experiments = 1,
    GenerateTests = 2,
    Both = Experiments | GenerateTests
}

/// <summary>
/// What a task works on, what an attempt may change, and when it succeeded. It is defined once, here in the code. A config
/// only names it, so success means the same in every study, and for a model and an agent.
/// </summary>
public sealed class TaskDefinition
{
    /// <summary>The name in a config, in the database and in the result files.</summary>
    public required string Name { get; init; }

    public required TaskTargetKind Target { get; init; }
    public TaskUse Use { get; init; } = TaskUse.Both;

    /// <summary>The settings of a config that say which targets to choose, and that this task understands.</summary>
    public required IReadOnlySet<string> SelectionSettings { get; init; }

    public required IReadOnlySet<TestGenerationApproach> Approaches { get; init; }

    /// <summary>How a model's answer gets into the code, which limits what it can change.</summary>
    public required TestActionExecutorMode Executor { get; init; }

    /// <summary>What an agent is asked to do. It stands at the start of its prompt.</summary>
    public required IReadOnlyList<string> Instructions { get; init; }

    /// <summary>What an agent may change. It is told so, and what it did change is counted.</summary>
    public required IReadOnlyList<string> Constraints { get; init; }

    /// <summary>
    /// Whether the measurements show what the task is for, apart from the tests passing. Null when they can't tell.
    /// </summary>
    public required Func<TaskMeasurement, bool?> Reached { get; init; }

    /// <summary>Why <c>generate-tests</c> throws a change away, or null when it keeps it.</summary>
    public required Func<GenerationValidationResult, TestAcceptanceConfig, string?> RejectionReason { get; init; }

    /// <summary>What an attempt counts as. All reports and both kinds of generator ask this.</summary>
    public EvaluationImpactDecision Judge(bool everyTestPasses, double? coverageDelta, double? mutationScoreDelta)
    {
        return EvaluationImpactPolicy.Evaluate(
            everyTestPasses, coverageDelta, mutationScoreDelta,
            Reached(new TaskMeasurement(coverageDelta, mutationScoreDelta)));
    }
}

/// <summary>What changed from the baseline to the attempt. Null when it wasn't measured before or after.</summary>
public sealed record TaskMeasurement(double? CoverageDelta, double? MutationScoreDelta);

/// <summary>The settings that say which targets to choose. All tasks understand the others, such as the limit and the seed.</summary>
public static class SelectionSettings
{
    public const string Strategy = nameof(ExperimentConfig.CandidateSelectionStrategy);
    public const string MinCoverage = nameof(ExperimentConfig.MinCoverageThreshold);
    public const string MaxCoverage = nameof(ExperimentConfig.MaxCoverageThreshold);

    /// <returns>Those that the config sets.</returns>
    public static IEnumerable<string> SetIn(ExperimentConfig config)
    {
        if (config.CandidateSelectionStrategy.HasValue) yield return Strategy;
        if (config.MinCoverageThreshold.HasValue) yield return MinCoverage;
        if (config.MaxCoverageThreshold.HasValue) yield return MaxCoverage;
    }
}
