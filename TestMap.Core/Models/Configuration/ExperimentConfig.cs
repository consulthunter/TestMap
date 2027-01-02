using System.Text.Json.Serialization;
using TestMap.Models.Configuration.Experiment;
using TestMap.Models.Configuration.Testing.Generation;
using TestMap.Models.Experiment;

namespace TestMap.Models.Configuration;

/// <summary>
/// Configuration for experiment-mode execution and shared generation selection settings.
/// </summary>
public class ExperimentConfig
{
    private double? _minCoverageThreshold;
    private double? _maxCoverageThreshold;

    /// <summary>
    /// What the models and agents are asked to do, by the name of a task (Docs/CONFIG.md#tasks). An experiment has one, and
    /// can't go on with another.
    /// </summary>
    public string Task { get; set; } = TaskNames.AddTests;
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
    /// <summary>How many to choose. With numbers in <see cref="CandidateGaps"/> it is their sum.</summary>
    public int CandidateLimit { get; set; } = 3;

    /// <summary>Which gaps a method needs, and how many methods to take of each group.</summary>
    public GapSelectionConfig CandidateGaps { get; set; } = new();

    /// <summary>
    /// For a task about test smells: which of them a test is chosen for, by the ids of
    /// <see cref="Services.StaticAnalysis.Enrichment.TestSmellKinds"/>. There is no default, because which ones are worth it is for a study to decide.
    /// </summary>
    public List<string> CandidateSmells { get; set; } = [];

    /// <summary>This and <see cref="MaxCoverageThreshold"/> say what a coverage gap is. They don't limit mutation gaps.</summary>
    public double MinCoverageThreshold
    {
        get => _minCoverageThreshold ?? 0.0;
        set => _minCoverageThreshold = value;
    }

    public double MaxCoverageThreshold
    {
        get => _maxCoverageThreshold ?? 0.99;
        set => _maxCoverageThreshold = value;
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

    /// <summary>The settings for choosing candidates that the config sets, as opposed to those that have their default.</summary>
    [JsonIgnore]
    public IEnumerable<NamedCandidateSetting> NamedCandidateSettings
    {
        get
        {
            if (CandidateSelectionStrategy != null)
                yield return new(CandidateSetting.SelectionStrategy, nameof(CandidateSelectionStrategy));
            if (_minCoverageThreshold != null)
                yield return new(CandidateSetting.CoverageThreshold, nameof(MinCoverageThreshold));
            if (_maxCoverageThreshold != null)
                yield return new(CandidateSetting.CoverageThreshold, nameof(MaxCoverageThreshold));
            if (CandidateGaps.IsNamed)
                yield return new(CandidateSetting.Gaps, nameof(CandidateGaps));
            if (CandidateSmells.Count > 0)
                yield return new(CandidateSetting.Smells, nameof(CandidateSmells));
        }
    }
}
