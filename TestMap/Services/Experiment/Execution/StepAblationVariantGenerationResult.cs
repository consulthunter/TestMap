using TestMap.Models.Configuration.Testing.Generation;

namespace TestMap.Services.Experiment.Execution;

public sealed class StepAblationVariantGenerationResult
{
    public IReadOnlyList<GenerationStepConfig> Variants { get; init; } = [];
}
