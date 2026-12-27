namespace TestMap.Services.TestGeneration.Acceptance;

public sealed class GenerationAcceptanceResult
{
    public bool Accepted { get; init; }
    public string Reason { get; init; } = string.Empty;
}
