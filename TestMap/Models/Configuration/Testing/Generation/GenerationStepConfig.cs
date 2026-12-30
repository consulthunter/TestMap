namespace TestMap.Models.Configuration.Testing.Generation;

public class GenerationStepConfig
{
    public string VariantId { get; set; } = "baseline";
    public bool EnableRoslynValidation { get; set; } = true;
    public bool EnableSpeculativePlanning { get; set; } = true;
    public bool EnableScenario { get; set; } = true;
    public bool EnableMethodName { get; set; } = true;
    public bool EnableArrangePlan { get; set; } = true;
    public bool EnableInputPlan { get; set; } = true;
    public bool EnableActionPlan { get; set; } = true;
    public bool EnableAssertionPlan { get; set; } = true;
    public bool EnableFinalTest { get; set; } = true;

    /// <summary>A copy under another name, with every setting, so that a new one can't be left out.</summary>
    public GenerationStepConfig Copy(string variantId)
    {
        var copy = (GenerationStepConfig)MemberwiseClone();
        copy.VariantId = variantId;
        return copy;
    }
}
