namespace TestMap.Services.TestGeneration.Validation;

public sealed class RoslynPreBuildDecision
{
    public bool ShouldBuild { get; init; }
    public GenerationValidationFailureClass? FailureClass { get; init; }
    public string Reason { get; init; } = string.Empty;
}
