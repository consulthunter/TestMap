using TestMap.Models.Configuration.Experiment;
using TestMap.Models.Configuration.Testing.Generation;
using TestMap.Models.Experiment;

namespace TestMap.Models.Configuration;

/// <summary>
/// Configuration for experiment-mode execution and shared generation selection settings.
/// </summary>
public class ExperimentConfig
{
    /// <summary>The name of the task that all models and agents of the experiment get.</summary>
    public string Objective { get; set; } = TestGenerationObjective.TestSuiteExpansion;
    public TargetSelectionStrategy? CandidateSelectionStrategy { get; set; }
    public List<TestGenerationApproach> Approaches { get; set; } =
    [
        TestGenerationApproach.MetricsDriven
    ];
    public List<MetricsDrivenPath> MetricsPaths { get; set; } =
    [
        MetricsDrivenPath.CoverageAndMutation
    ];
    public List<GenerationBudgetMode> BudgetModes { get; set; } =
    [
        GenerationBudgetMode.PassAt1
    ];
    public bool CompareHistoryModes { get; set; }
    public List<GenerationContextMode> ContextModes { get; set; } =
    [
        GenerationContextMode.ChainedHistory
    ];
    public StepAblationConfig StepAblation { get; set; } = new();
    public double Temperature { get; set; } = 0.0;
    public List<string> IncludeProviders { get; set; } = new();
    public string? PreferredProvider { get; set; }

    /// <summary>
    /// Explicit generation-lane arms. When empty (the default), the matrix expands one arm per
    /// entry in <see cref="IncludeProviders"/> using that provider's configured model, which is
    /// the historical behaviour. When populated, arms replace that expansion entirely and
    /// <see cref="IncludeProviders"/>/<see cref="PreferredProvider"/> must be left unset — several
    /// arms may share a provider and differ only by model.
    /// </summary>
    public List<ExperimentLlmArmConfig> LlmArms { get; set; } = new();
    public int CandidateLimit { get; set; } = 3;

    /// <summary>The lowest line coverage of a method that can be chosen. 0 when it isn't set.</summary>
    public double? MinCoverageThreshold { get; set; }

    /// <summary>The highest line coverage of a method that can be chosen. 0.99 when it isn't set.</summary>
    public double? MaxCoverageThreshold { get; set; }

    public (double Min, double Max) CoverageRange()
    {
        return (MinCoverageThreshold ?? 0.0, MaxCoverageThreshold ?? 0.99);
    }

    public string? OutputPath { get; set; }
    public bool IncludeDetailedErrors { get; set; } = true;
    public int StepErrorRetries { get; set; } = 0;
    public int StepRetryDelayMs { get; set; } = 1000;
    public string? ExperimentSeriesId { get; set; }
    public CandidateCohortConfig CandidateCohort { get; set; } = new();
    public ExperimentResumeConfig Resume { get; set; } = new();
    public ExperimentEvaluationConfig Evaluation { get; set; } = new();
    public List<ExperimentToolConfig> Tools { get; set; } = new();
}
