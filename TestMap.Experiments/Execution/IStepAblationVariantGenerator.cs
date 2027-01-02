using TestMap.Models.Configuration.Testing.Generation;

namespace TestMap.Experiments.Execution;

public interface IStepAblationVariantGenerator
{
    StepAblationVariantGenerationResult Generate(StepAblationConfig config, GenerationStepConfig baselineSteps);
}
