namespace TestMap.Models.Configuration.Testing.Generation;

public class MetricDrivenGuardrailsConfig
{
    public int MaxTestSmellIncrease { get; set; } = 0;
    public bool RequireMeaningfulAssertions { get; set; } = true;
    public bool AvoidImplementationDetailAssertions { get; set; } = true;
    public bool ExcludeFailedGuardrails { get; set; } = true;
}