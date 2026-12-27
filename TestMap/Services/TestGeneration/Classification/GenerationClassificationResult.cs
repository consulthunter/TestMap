using TestMap.Models.Experiment;

namespace TestMap.Services.TestGeneration.Classification;

public sealed class GenerationClassificationResult
{
    public GeneratedTestClassification Classification { get; init; }
    public string Reason { get; init; } = string.Empty;
}
