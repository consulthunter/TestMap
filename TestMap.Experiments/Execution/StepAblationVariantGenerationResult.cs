using TestMap.Models.Configuration.Testing.Generation;

namespace TestMap.Experiments.Execution;

public sealed class StepAblationVariantGenerationResult
{
    public IReadOnlyList<GenerationStepConfig> Variants { get; init; } = [];
}
