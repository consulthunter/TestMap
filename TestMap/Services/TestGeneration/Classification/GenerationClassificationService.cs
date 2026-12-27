using TestMap.Rules;
using TestMap.Services.TestGeneration.Validation;

namespace TestMap.Services.TestGeneration.Classification;

public sealed class GenerationClassificationService : IGenerationClassificationService
{
    public GenerationClassificationResult Classify(GenerationValidationResult validation)
    {
        var (classification, reason) = OutcomeRules.Outcome(validation);

        return new GenerationClassificationResult
        {
            Classification = classification,
            Reason = reason
        };
    }
}
