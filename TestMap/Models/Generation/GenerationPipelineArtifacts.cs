namespace TestMap.Models.Generation;

public sealed class GenerationPipelineArtifacts
{
    public string? Scenario { get; set; }
    public string? MethodName { get; set; }
    public ArrangePlan? ArrangePlan { get; set; }
    public InputPlan? InputPlan { get; set; }
    public ActionPlan? ActionPlan { get; set; }
    public AssertionPlan? AssertionPlan { get; set; }
}
