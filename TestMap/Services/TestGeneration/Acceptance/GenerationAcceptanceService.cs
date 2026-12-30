using TestMap.Models.Configuration.Testing.Generation;
using TestMap.Services.TestGeneration.Tasks;
using TestMap.Services.TestGeneration.Validation;

namespace TestMap.Services.TestGeneration.Acceptance;

public sealed class GenerationAcceptanceService : IGenerationAcceptanceService
{
    public GenerationAcceptanceResult Evaluate(
        GenerationValidationResult validation,
        TestAcceptanceConfig config,
        TaskDefinition task)
    {
        var rejection = task.RejectionReason(validation, config);

        return new GenerationAcceptanceResult
        {
            Accepted = rejection == null,
            Reason = rejection ?? "Accepted."
        };
    }
}
