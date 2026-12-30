using TestMap.Models.Configuration;
using TestMap.Models.Configuration.Testing.Generation;

namespace TestMap.Models.Experiment;

public class CandidateInventoryItem
{
    public int Id { get; set; }

    /// <summary>The experiment that looked at the method. Null when no experiment did, but a collection.</summary>
    public int? ExperimentRunId { get; set; }

    /// <summary>The name of the task that it was chosen for.</summary>
    public string Task { get; set; } = TaskNames.AddTests;
    public SubjectKind SubjectKind { get; set; } = SubjectKind.Method;

    /// <summary>What a group of tests or a bug is called. Null for a method and a test, which have an id of their own.</summary>
    public string? SubjectName { get; set; }

    /// <summary>The tests of a group.</summary>
    public IReadOnlyList<int> SubjectTestMemberIds { get; set; } = [];

    /// <summary>The method under test. 0 when there is none, as for a bug.</summary>
    public int SourceMemberId { get; set; }
    public int? SourceTestMappingId { get; set; }
    public int? ExistingTestMemberId { get; set; }
    public string SourceMethodName { get; set; } = string.Empty;
    public string SourceMethodSignature { get; set; } = string.Empty;
    public string ExistingTestMethodName { get; set; } = string.Empty;
    public double? InitialCoverage { get; set; }
    public CandidateGaps? Gaps { get; set; }
    public GapGroup? GapGroup { get; set; }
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
