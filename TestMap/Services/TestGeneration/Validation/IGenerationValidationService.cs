using TestMap.Models.Configuration.Testing.Generation;
using TestMap.Services.TestGeneration.Execution;
using TestMap.Services.TestGeneration.TargetSelection;

using TestMap.Services.TestGeneration.Tasks;

namespace TestMap.Services.TestGeneration.Validation;

public interface IGenerationValidationService
{
    GenerationValidationResult Validate(
        GeneratedTestExecutionResult execution,
        CandidateMethodContext context,
        MetricsDrivenPath? metricsPath,
        TaskDefinition task);
}
