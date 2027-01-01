using TestMap.Models.Configuration.AiProviders;
using TestMap.Services.TestGeneration.Providers.Abstractions;

namespace TestMap.Models.Configuration.Testing.Generation;

public class GenerationConfig
{
    /// <summary>What <c>generate-tests</c> asks the model to do, by the name of a task (Docs/CONFIG.md#tasks).</summary>
    public string Task { get; set; } = TaskNames.AddTests;
    public AiProvider Provider { get; set; } = AiProvider.OpenAi;
    public AiProviderMode Mode { get; set; } = AiProviderMode.Chat;
    public TestGenerationApproach Strategy { get; set; } = TestGenerationApproach.MetricsDriven;
    public MetricsDrivenPath MetricsPath { get; set; } = MetricsDrivenPath.CoverageAndMutation;
    public TestActionExecutorMode Executor { get; set; } = TestActionExecutorMode.BasicExtension;
    public GenerationBudgetMode BudgetMode { get; set; } = GenerationBudgetMode.PassAt1RepairAt5;

    /// <summary>
    /// Whether a repair is told coverage and the mutation score, and goes on after a pass without a gain. Left out, only the
    /// repairs of <c>generate-tests</c> are.
    /// </summary>
    public bool? ShowScoresInRepairs { get; set; }
    public double Temperature { get; set; } = 0.0;
    public int StepErrorRetries { get; set; } = 0;
    public int StepRetryDelayMs { get; set; } = 1000;
    public GenerationContextMode ContextMode { get; set; } = GenerationContextMode.ChainedHistory;
    public GenerationStepConfig Steps { get; set; } = new();
    public TargetSelectionConfig TargetSelection { get; set; } = new();
    public TestBootstrapConfig Bootstrap { get; set; } = new();
    public TestAcceptanceConfig Acceptance { get; set; } = new();
    public GenerationProducerConfig Producer { get; set; } = new();
}
