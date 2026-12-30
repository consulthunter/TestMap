using System.ComponentModel.DataAnnotations;
using TestMap.Models.Configuration;

namespace TestMap.Persistence.Ef.Entities.Experiment;

/// <summary>
/// Something that a selection looked at for its task, and what it found out. It is a method, a test, a group of tests or a
/// bug: <see cref="SubjectKind"/> says which. No selection of an experiment replaces another one.
/// </summary>
public class CandidateInventoryEntity
{
    public int Id { get; set; }

    /// <summary>The experiment that looked at the method. Null when no experiment did, but a collection.</summary>
    public int? ExperimentRunId { get; set; }

    [MaxLength(100)] public string Task { get; set; } = TaskNames.AddTests;
    [MaxLength(20)] public string SubjectKind { get; set; } = nameof(Models.Experiment.SubjectKind.Method);

    /// <summary>What a group of tests or a bug is called. Null for a method and a test, whose id is in one of the next columns.</summary>
    [MaxLength(500)] public string? SubjectName { get; set; }

    /// <summary>The method under test. For a method it is the one that was looked at, and for a bug it can be null.</summary>
    public int? SourceMemberId { get; set; }
    public int? SourceTestMappingId { get; set; }

    /// <summary>The example test of a method, or the test that was looked at.</summary>
    public int? ExistingTestMemberId { get; set; }
    [MaxLength(500)] public string SourceMethodName { get; set; } = string.Empty;
    [MaxLength(2000)] public string SourceMethodSignature { get; set; } = string.Empty;
    [MaxLength(500)] public string ExistingTestMethodName { get; set; } = string.Empty;

    /// <summary>Null when it wasn't measured.</summary>
    public double? InitialCoverage { get; set; }

    /// <summary>Null when the coverage wasn't measured, or when the task doesn't ask for gaps. The next one likewise.</summary>
    public bool? HasCoverageGap { get; set; }
    public bool? HasMutationGap { get; set; }

    /// <summary>The group that the method counts in. Null when it has no gap that was asked for.</summary>
    [MaxLength(20)] public string? GapGroup { get; set; }

    /// <summary>Both gaps in words. Empty when the task doesn't ask for them.</summary>
    [MaxLength(500)] public string GapReason { get; set; } = string.Empty;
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
    public virtual ICollection<CandidateTestEntity> Tests { get; set; } = new List<CandidateTestEntity>();
}
