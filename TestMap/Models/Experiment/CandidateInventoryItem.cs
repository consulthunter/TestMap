using TestMap.Models.Configuration.Testing.Generation;

namespace TestMap.Models.Experiment;

public class CandidateInventoryItem
{
    public int Id { get; set; }

    /// <summary>The experiment that looked at the method. Null when no experiment did, but a collection.</summary>
    public int? ExperimentRunId { get; set; }

    /// <summary>The name of the task that it was looked at for.</summary>
    public string Objective { get; set; } = TestGenerationObjective.TestSuiteExpansion;
    public TaskTargetKind TargetKind { get; set; } = TaskTargetKind.Method;
    public string TargetName { get; set; } = string.Empty;
    public List<int> TargetTestMemberIds { get; set; } = [];

    /// <summary>Null when the target isn't a method.</summary>
    public int? SourceMemberId { get; set; }
    public int? SourceTestMappingId { get; set; }
    public int? ExistingTestMemberId { get; set; }
    public string SourceMethodName { get; set; } = string.Empty;
    public string SourceMethodSignature { get; set; } = string.Empty;
    public string ExistingTestMethodName { get; set; } = string.Empty;
    public double InitialCoverage { get; set; }
    public double ComplexityScore { get; set; }
    public TargetSelectionStrategy SelectionStrategy { get; set; } = TargetSelectionStrategy.Existing;
    public bool IsExperimentEligible { get; set; }
    public string IneligibilityReason { get; set; } = string.Empty;
    public double? MetricDrivenScore { get; set; }
    public double? ExpectedMetricDelta { get; set; }
    public string MetricGuardrailStatus { get; set; } = string.Empty;
    public string MetricSelectionReason { get; set; } = string.Empty;
    public CandidateTestState TestState { get; set; } = CandidateTestState.Unknown;
    public CandidateActionKind RecommendedAction { get; set; } = CandidateActionKind.None;
    public string TestStateReason { get; set; } = string.Empty;
    public DateTime SelectionTime { get; set; }
    public int? BaselineTestRunId { get; set; }
    public string ContextEvidenceKind { get; set; } = "None";
    public string ContextEvidenceSummary { get; set; } = string.Empty;
    public string AccessPathStrategy { get; set; } = string.Empty;
    public string TraceJson { get; set; } = "{}";
}
