using System.ComponentModel.DataAnnotations;

namespace TestMap.Persistence.Ef.Entities.Experiment;

public static class AttemptKind
{
    public const string Model = "Model";
    public const string Agent = "Agent";
}

/// <summary>
/// One try of a model or an agent. Its settings are those of its item, and its tests and steps have tables of their own.
/// A column that means nothing for one of the two kinds is null there.
/// </summary>
public class AttemptEntity
{
    public int Id { get; set; }
    [MaxLength(16)] public string Kind { get; set; } = AttemptKind.Model;

    /// <summary>Null when the item was started again, and then has other attempts.</summary>
    public int? ExperimentMatrixWorkItemId { get; set; }
    public int CandidateMethodId { get; set; }
    public int AttemptNumber { get; set; }

    /// <summary>The attempt that this one repairs.</summary>
    public int? ParentAttemptId { get; set; }

    // What it was given.
    public int? BaselineTestRunId { get; set; }
    public string? AccessPathJson { get; set; }
    public int? TimeoutSeconds { get; set; }
    [MaxLength(300)] public string? ImageName { get; set; }

    // What it used.
    [MaxLength(200)] public string? ToolVersion { get; set; }

    /// <summary>The model that the agent's log names. The one that was asked for is a setting of the item.</summary>
    [MaxLength(200)] public string? ReportedModel { get; set; }
    public int? InputTokens { get; set; }
    public int? OutputTokens { get; set; }
    [MaxLength(50)] public string UsageStatus { get; set; } = string.Empty;
    [MaxLength(200)] public string? UsageSource { get; set; }
    [MaxLength(100)] public string? UsagePolicyVersion { get; set; }
    public DateTime StartedAt { get; set; }

    /// <summary>Null when it stopped halfway. Such an attempt has no result.</summary>
    public DateTime? EndedAt { get; set; }
    public double? GenerationSeconds { get; set; }
    public double? ValidationSeconds { get; set; }
    public double? TotalSeconds { get; set; }

    // How it ended.
    [MaxLength(50)] public string Status { get; set; } = string.Empty;
    public int? ExitCode { get; set; }
    [MaxLength(50)] public string WorkspaceIntegrityStatus { get; set; } = string.Empty;

    /// <summary>Null when it didn't get as far as a build.</summary>
    public bool? Compiled { get; set; }

    /// <summary>Null when no test ran.</summary>
    public bool? Passed { get; set; }
    [MaxLength(100)] public string? Outcome { get; set; }
    [MaxLength(50)] public string? FailureKind { get; set; }
    [MaxLength(100)] public string? FailureStage { get; set; }
    [MaxLength(100)] public string? FailureCategory { get; set; }
    public string? FailureSummary { get; set; }
    public string? ErrorMessage { get; set; }

    // The scores. A change is only comparable when its status says "Paired".
    public int? TestRunId { get; set; }
    public double? CoverageBefore { get; set; }
    public double? CoverageAfter { get; set; }
    [MaxLength(50)] public string CoverageMeasurementStatus { get; set; } = string.Empty;
    public double? MutationScoreBefore { get; set; }
    public double? MutationScoreAfter { get; set; }
    [MaxLength(50)] public string MutationMeasurementStatus { get; set; } = string.Empty;
    [MaxLength(50)] public string? MeasurementPolicyVersion { get; set; }

    // What it made.

    /// <summary>The model's last answer, from which the test was taken: a patch as JSON, or C#.</summary>
    public string? Answer { get; set; }
    [MaxLength(100)] public string? PatchApplicationOutcome { get; set; }
    public string? ModifiedFilePath { get; set; }
    public string? ModifiedFileContents { get; set; }

    /// <summary>The folder with the agent's logs and its patch.</summary>
    public string? ArtifactPath { get; set; }
    public int? ChangedFilesCount { get; set; }
    public int? ProductionFilesChanged { get; set; }
    public int? TestFilesChanged { get; set; }
    public int? ProjectFilesChanged { get; set; }
    public int? DeletedFilesCount { get; set; }

    public virtual ExperimentMatrixWorkItemEntity? ExperimentMatrixWorkItem { get; set; }
    public virtual CandidateMethodEntity? CandidateMethod { get; set; }
    public virtual ICollection<AttemptStepEntity> Steps { get; set; } = new List<AttemptStepEntity>();
    public virtual ICollection<AttemptTestEntity> Tests { get; set; } = new List<AttemptTestEntity>();
    public virtual ICollection<AttemptCheckEntity> Checks { get; set; } = new List<AttemptCheckEntity>();
}
