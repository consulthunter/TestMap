using TestMap.Models.Experiment;
using System.ComponentModel.DataAnnotations;

namespace TestMap.Persistence.Ef.Entities.Experiment;

/// <summary>
/// A target that a selection looked at, which is a method for most tasks, and what it found out. No selection of an experiment replaces another one.
/// </summary>
public class CandidateInventoryEntity
{
    public int Id { get; set; }

    /// <summary>The experiment that looked at it. Null when no experiment did, but a collection.</summary>
    public int? ExperimentRunId { get; set; }

    /// <summary>The name of the task.</summary>
    [MaxLength(100)] public string Objective { get; set; } = string.Empty;
    [MaxLength(50)] public string TargetKind { get; set; } = nameof(TaskTargetKind.Method);

    /// <summary>The compiler's id of the method or test, or the name of the group or bug.</summary>
    [MaxLength(2000)] public string TargetName { get; set; } = string.Empty;

    /// <summary>The method. Null when the target is something else.</summary>
    public int? SourceMemberId { get; set; }
    public int? SourceTestMappingId { get; set; }
    public int? ExistingTestMemberId { get; set; }
    [MaxLength(500)] public string SourceMethodName { get; set; } = string.Empty;
    [MaxLength(2000)] public string SourceMethodSignature { get; set; } = string.Empty;
    [MaxLength(500)] public string ExistingTestMethodName { get; set; } = string.Empty;
    public double InitialCoverage { get; set; }
    public double ComplexityScore { get; set; }
    [MaxLength(100)] public string SelectionStrategy { get; set; } = string.Empty;
    public bool IsExperimentEligible { get; set; }
    public string IneligibilityReason { get; set; } = string.Empty;
    public double? MetricDrivenScore { get; set; }
    public double? ExpectedMetricDelta { get; set; }
    [MaxLength(50)] public string MetricGuardrailStatus { get; set; } = string.Empty;
    public string MetricSelectionReason { get; set; } = string.Empty;
    [MaxLength(50)] public string TestState { get; set; } = string.Empty;
    [MaxLength(50)] public string RecommendedAction { get; set; } = string.Empty;
    public string TestStateReason { get; set; } = string.Empty;
    public DateTime SelectionTime { get; set; }
    public int? BaselineTestRunId { get; set; }
    [MaxLength(100)] public string ContextEvidenceKind { get; set; } = "None";
    public string ContextEvidenceSummary { get; set; } = string.Empty;
    [MaxLength(100)] public string AccessPathStrategy { get; set; } = string.Empty;
    public string TraceJson { get; set; } = "{}";
    public virtual SourceTestMappingEntity? SourceTestMapping { get; set; }

    /// <summary>The test, or the tests of the group. None for a method and for a bug.</summary>
    public virtual ICollection<CandidateTargetTestEntity> TargetTests { get; set; } = new List<CandidateTargetTestEntity>();
}
