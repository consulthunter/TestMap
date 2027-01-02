using TestMap.Models.Configuration.AiProviders;
using TestMap.Models.Configuration.Testing.Generation;
using TestMap.Models.Experiment;
using TestMap.Models.Testing;

namespace TestMap.Experiments.Reporting;

public sealed class ExperimentResultFileRow
{
    /// <summary>
    /// 5.0 has the count and strength of the assertions in place of 4.0's tracing of them. 5.1 leaves out what prompts
    /// said about the branches of the method and how to build its inputs. 5.2 names the saved list of methods and its checksum, in place of ids in one database.
    /// 5.3 names the task in place of the objective, what it worked on, and whether it succeeded.
    /// 5.4 says which gaps the method had, and the group that it counts in.
    /// 5.5 has the conditions of a task that has a test changed.
    /// </summary>
    public const string CurrentSchemaVersion = "5.5";

    public string ResultsSchemaVersion { get; init; } = CurrentSchemaVersion;
    public string RowKind { get; init; } = "attempt";
    public string AttemptId { get; init; } = string.Empty;
    public int ExperimentRunId { get; init; }
    public string ExperimentRunUid { get; init; } = string.Empty;
    public string ExperimentSeriesId { get; init; } = string.Empty;
    public string CandidateList { get; init; } = string.Empty;
    public string CandidateListSha256 { get; init; } = string.Empty;
    public string ProducerLane { get; init; } = "testmap";
    public string ToolId { get; init; } = string.Empty;
    public string ToolRunStatus { get; init; } = string.Empty;
    public string ToolValidationOutcome { get; init; } = string.Empty;
    public string ToolArtifactPath { get; init; } = string.Empty;
    public int ToolChangedFilesCount { get; init; }
    public int ToolProductionFilesChanged { get; init; }
    public int ToolTestFilesChanged { get; init; }
    public int ToolProjectFilesChanged { get; init; }
    public int ToolDeletedFilesCount { get; init; }
    public int? ToolAttemptId { get; init; }
    public int? ToolAttemptTargetedBaselineId { get; init; }
    public int? ToolPostAttemptTestRunId { get; init; }
    public string RepoUrl { get; init; } = string.Empty;
    public string RepoOwner { get; init; } = string.Empty;
    public string RepoName { get; init; } = string.Empty;
    public string CommitHash { get; init; } = string.Empty;
    public string TargetId { get; init; } = string.Empty;
    public string RepositoryIdentity { get; init; } = string.Empty;
    public string RequestedCommit { get; init; } = string.Empty;
    public string ResolvedCommit { get; init; } = string.Empty;
    public string TargetManifestSha256 { get; init; } = string.Empty;
    public string TargetSourceSha256 { get; init; } = string.Empty;
    public string ProvenancePolicyVersion { get; init; } = string.Empty;
    public string WorkspaceIntegrityStatus { get; init; } = string.Empty;
    public DateTime RunDate { get; init; }

    /// <summary>The name of the task.</summary>
    public string Task { get; init; } = string.Empty;
    public SubjectKind SubjectKind { get; init; } = SubjectKind.Method;

    /// <summary>What a group of tests or a bug is called. The columns of the method and of its test name the others.</summary>
    public string SubjectName { get; init; } = string.Empty;

    /// <summary>What the method's tests left open when it was chosen. Null when it wasn't measured, or doesn't matter for the task.</summary>
    public bool? CoverageGap { get; init; }
    public bool? MutationGap { get; init; }

    /// <summary>The group that the method counts in, so that it counts once.</summary>
    public GapGroup? GapGroup { get; init; }
    public string TargetSelectionStrategy { get; init; } = string.Empty;
    public TestGenerationApproach GenerationApproach { get; init; }
    public MetricsDrivenPath? MetricsPath { get; init; }
    public int? SourceMethodMaintainabilityIndex { get; init; }
    public int? SourceMethodCyclomaticComplexity { get; init; }
    public int? SourceMethodClassCoupling { get; init; }
    public int? SourceMethodDepthOfInheritance { get; init; }
    public int? SourceMethodSourceLinesOfCode { get; init; }
    public int? SourceMethodExecutableLinesOfCode { get; init; }
    public int? BaselineTestMaintainabilityIndex { get; init; }
    public int? BaselineTestCyclomaticComplexity { get; init; }
    public int? BaselineTestClassCoupling { get; init; }
    public int? BaselineTestDepthOfInheritance { get; init; }
    public int? BaselineTestSourceLinesOfCode { get; init; }
    public int? BaselineTestExecutableLinesOfCode { get; init; }
    public int? GeneratedTestMaintainabilityIndex { get; init; }
    public int? GeneratedTestCyclomaticComplexity { get; init; }
    public int? GeneratedTestClassCoupling { get; init; }
    public int? GeneratedTestDepthOfInheritance { get; init; }
    public int? GeneratedTestSourceLinesOfCode { get; init; }
    public int? GeneratedTestExecutableLinesOfCode { get; init; }
    public string BaselineTestSmells { get; init; } = string.Empty;
    public string GeneratedTestSmells { get; init; } = string.Empty;
    public AiProvider Provider { get; init; }
    public string Model { get; init; } = string.Empty;
    public GenerationContextMode ContextMode { get; init; }
    public GenerationBudgetMode BudgetMode { get; init; }
    public string AblationVariantId { get; init; } = string.Empty;
    public string StepsIncluded { get; init; } = string.Empty;
    public string SourceMemberVisibility { get; init; } = string.Empty;
    public string AccessStrategy { get; init; } = string.Empty;
    public string AccessPathMemberIds { get; init; } = string.Empty;
    public int TestMappingCount { get; init; }
    public int SetupBindingCount { get; init; }
    public int AttemptNumber { get; init; }
    public int? RepairAttemptNumber { get; init; }
    public int SourceMemberId { get; init; }
    public string SourceMethodName { get; init; } = string.Empty;
    public string SourceMethodSignature { get; init; } = string.Empty;
    public double? SourceMethodBaselineCoverage { get; init; }
    public double SourceMethodComplexity { get; init; }
    public string BaselineTestState { get; init; } = string.Empty;
    public string BaselineTestMethod { get; init; } = string.Empty;
    public string GeneratedTestMethodName { get; init; } = string.Empty;
    public bool GeneratedTestCompiled { get; init; }
    public bool GeneratedTestExecuted { get; init; }
    public bool GeneratedTestPassed { get; init; }
    public double? CoverageBefore { get; init; }
    public double? CoverageAfter { get; init; }
    public double? CoverageDelta { get; init; }
    public double? MutationScoreBefore { get; init; }
    public double? MutationScoreAfter { get; init; }
    public double? MutationScoreDelta { get; init; }
    public bool? MutantKilled { get; init; }
    public string OutcomeClassification { get; init; } = string.Empty;

    /// <summary>Whether the attempt did what its task asks for. The columns from validated_success on are about coverage and mutants alone.</summary>
    public bool TaskSucceeded { get; init; }

    /// <summary>The conditions of a task that has a test changed, each with yes, no or unknown. Empty for adding tests.</summary>
    public string TaskChecks { get; init; } = string.Empty;
    public bool ValidatedSuccess { get; init; }
    public bool ValidatedEvidencePositive { get; init; }
    public bool ValidatedLowImpact { get; init; }
    public bool ImpactEvaluable { get; init; }
    public bool MetricImproved { get; init; }
    public bool? PositiveImpact { get; init; }
    public bool ProducedChange { get; init; }
    public string CoverageMeasurementStatus { get; init; } = string.Empty;
    public string MutationMeasurementStatus { get; init; } = string.Empty;
    public string ImpactMeasurementStatus { get; init; } = string.Empty;
    public string ImpactAttribution { get; init; } = "attempt_level";
    public string MeasurementPolicyVersion { get; init; } = EvaluationImpactPolicy.Version;

    /// <summary>All assertions of the test, or of all tests of the attempt; null when they weren't read.</summary>
    public int? AssertionCount { get; init; }
    public AssertionStrength? AssertionStrength { get; init; }

    /// <summary>How many of them check what, as "value=2;error=1".</summary>
    public string? AssertionKinds { get; init; }
    public AssertionBasis? AssertionBasis { get; init; }

    public string ToolObservedOutcome { get; init; } = string.Empty;
    public string FailureKind { get; init; } = string.Empty;
    public string FailureStage { get; init; } = string.Empty;
    public string FailureCategory { get; init; } = string.Empty;
    public string FailureSummary { get; init; } = string.Empty;
    public bool RoslynValidationSucceeded { get; init; } = true;
    public bool RoslynValidationSkipped { get; init; }
    public int RoslynDiagnosticsBeforeCount { get; init; }
    public int RoslynDiagnosticsAfterCount { get; init; }
    public int NewRoslynDiagnosticsCount { get; init; }
    public string NewRoslynDiagnostics { get; init; } = string.Empty;
    public bool UsageAvailable { get; init; }
    public string UsageStatus { get; init; } = "missing";
    public string UsageSource { get; init; } = string.Empty;
    public string UsagePolicyVersion { get; init; } = string.Empty;
    public int? InputTokens { get; init; }
    public int? OutputTokens { get; init; }
    public int? EstimatedPromptTokens { get; init; }
    public int? TotalTokens { get; init; }
    public int? CumulativeInputTokens { get; init; }
    public int? CumulativeOutputTokens { get; init; }
    public int? CumulativeTokens { get; init; }
    public double GenerationDurationSeconds { get; init; }
    public double ValidationDurationSeconds { get; init; }
    public double TotalAttemptDurationSeconds { get; init; }
    public double? BaselineTestExecutionTimeMs { get; init; }
    public double? GeneratedTestExecutionTimeMs { get; init; }
    public string PromptVersion { get; init; } = string.Empty;
    public int GenerationAttemptId { get; init; }
    public int? TestExecutionId { get; init; }
    public int? GeneratedTestMemberId { get; init; }
    public int? TestResultId { get; init; }
    public string ResumeStableKey { get; init; } = string.Empty;
}
