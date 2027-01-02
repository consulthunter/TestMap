namespace TestMap.Models.AgentTools;

using TestMap.Models.Experiment;

public sealed class ToolAttempt
{
    public int Id { get; set; }
    public int ExperimentRunId { get; set; }
    public int? MatrixWorkItemId { get; set; }
    public int CandidateMethodId { get; set; }
    public int AttemptNumber { get; set; } = 1;
    public int? TargetedBaselineId { get; set; }

    /// <summary>
    /// Test run id from the post-attempt build/test measurement on the modified workspace.
    /// Null when measurement was not performed or was skipped.
    /// </summary>
    public int? PostAttemptTestRunId { get; set; }
    public double? CoverageBefore { get; set; }
    public double? CoverageAfter { get; set; }
    public double? CoverageDelta { get; set; }
    public string CoverageMeasurementStatus { get; set; } = "NotMeasured";
    public double? MutationScoreBefore { get; set; }
    public double? MutationScoreAfter { get; set; }
    public double? MutationScoreDelta { get; set; }
    public string MutationMeasurementStatus { get; set; } = "NotMeasured";
    public string ImpactMeasurementStatus { get; set; } = "NotMeasured";
    public string MeasurementPolicyVersion { get; set; } = string.Empty;
    public string ToolId { get; set; } = string.Empty;
    public ToolRunStatus RunStatus { get; set; } = ToolRunStatus.Planned;
    public ToolValidationOutcome ValidationOutcome { get; set; } = ToolValidationOutcome.NotEvaluated;
    public ToolObservedOutcome ObservedOutcome { get; set; } = ToolObservedOutcome.NotEvaluated;

    /// <summary>Null when it wasn't measured, or when that failed before the build ended.</summary>
    public bool? Compiled { get; set; }
    public bool TestsRan { get; set; }
    public TestFailureKind FailureKind { get; set; } = TestFailureKind.None;
    public string? FailureStage { get; set; }
    public string? FailureCategory { get; set; }
    public string? FailureSummary { get; set; }

    /// <summary>What the build or the tests said about the patch.</summary>
    public string? Errors { get; set; }
    public string ImageName { get; set; } = string.Empty;
    public string WorkspaceIntegrityStatus { get; set; } = string.Empty;
    public string ArtifactPath { get; set; } = string.Empty;
    public DateTime StartedAt { get; set; }
    public DateTime? CompletedAt { get; set; }
    public double ElapsedSeconds { get; set; }
    public double GenerationDurationSeconds { get; set; }
    public double ValidationDurationSeconds { get; set; }
    public double TotalAttemptDurationSeconds { get; set; }
    public int TimeoutSeconds { get; set; }
    public int? ExitCode { get; set; }
    public string ToolVersion { get; set; } = string.Empty;

    /// <summary>The model that the agent's own log names. Empty when the log names none.</summary>
    public string ReportedModel { get; set; } = string.Empty;
    public bool UsageAvailable { get; set; }
    public string UsageSource { get; set; } = string.Empty;
    public string UsageStatus { get; set; } = TokenUsageVocabulary.Missing;
    public string? UsagePolicyVersion { get; set; }
    public int? InputTokens { get; set; }
    public int? OutputTokens { get; set; }
    public int? TotalTokens => TokenUsageVocabulary.DeriveTotal(InputTokens, OutputTokens);
    public int? EstimatedPromptTokens { get; set; }
    public int ChangedFilesCount { get; set; }
    public int ProductionFilesChanged { get; set; }
    public int TestFilesChanged { get; set; }
    public int ProjectFilesChanged { get; set; }
    public int DeletedFilesCount { get; set; }
    public string Notes { get; set; } = string.Empty;

    /// <summary>The conditions that the task has besides passing tests. Empty when it has none, or nothing was measured.</summary>
    public IReadOnlyList<AttemptCheck> Checks { get; set; } = [];
}
