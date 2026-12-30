using TestMap.Models.AgentTools;
using TestMap.Models.Experiment;
using TestMap.Persistence.Ef.Entities.Experiment;

namespace TestMap.Persistence.Ef.Mapping.Experiment;

/// <summary>Writes the attempts of models and of agents to the same table, and what they have in common to the same columns.</summary>
public static class AttemptMappingExtensions
{
    public static AttemptEntity ToEntity(this GenerationAttempt attempt)
    {
        var entity = new AttemptEntity
        {
            Id = attempt.Id,
            Kind = AttemptKind.Model,
            ExperimentMatrixWorkItemId = attempt.ExperimentMatrixWorkItemId,
            CandidateMethodId = attempt.CandidateMethodId,
            AttemptNumber = attempt.AttemptNumber,
            ParentAttemptId = attempt.ParentAttemptId,
            AccessPathJson = EmptyToNull(attempt.AccessPathJson),
            StartedAt = NowIfUnset(attempt.StartedAt),
            UsageStatus = attempt.UsageStatus,
            WorkspaceIntegrityStatus = attempt.WorkspaceIntegrityStatus,
            Status = nameof(ToolRunStatus.Running),
            CoverageMeasurementStatus = NotMeasured,
            MutationMeasurementStatus = NotMeasured
        };
        if (attempt.CompletedAt == null) return entity;

        var execution = attempt.TestExecution;
        var failureKind = attempt.FailureKind != TestFailureKind.None
            ? attempt.FailureKind
            : execution?.FailureKind
              ?? (string.IsNullOrWhiteSpace(attempt.ErrorMessage) ? TestFailureKind.None : TestFailureKind.Unknown);

        entity.EndedAt = attempt.CompletedAt;
        entity.InputTokens = attempt.InputTokens;
        entity.OutputTokens = attempt.OutputTokens;
        entity.UsageSource = EmptyToNull(attempt.UsageSource);
        entity.UsagePolicyVersion = EmptyToNull(attempt.UsagePolicyVersion);
        entity.GenerationSeconds = attempt.GenerationDurationSeconds;
        entity.ValidationSeconds = attempt.ValidationDurationSeconds;
        entity.TotalSeconds = attempt.TotalDurationSeconds;
        entity.Status = StatusOf(attempt);
        entity.Outcome = (execution?.Classification ?? TestClassification.ValidationFailed).ToString();
        entity.FailureKind = failureKind == TestFailureKind.None ? null : failureKind.ToString();
        entity.FailureStage = EmptyToNull(attempt.FailureStage ?? execution?.FailureStage);
        entity.FailureCategory = EmptyToNull(attempt.FailureCategory ?? execution?.FailureCategory);
        entity.FailureSummary = EmptyToNull(execution?.FailureSummary);
        entity.ErrorMessage = EmptyToNull(execution?.ErrorLogs)
                              ?? EmptyToNull(execution?.CompilationErrors)
                              ?? EmptyToNull(execution?.RuntimeErrors)
                              ?? EmptyToNull(execution?.AssertionErrors)
                              ?? EmptyToNull(attempt.ErrorMessage);
        entity.PatchApplicationOutcome = EmptyToNull(attempt.PatchApplicationOutcome);
        entity.ModifiedFilePath = attempt.ModifiedFilePath;
        entity.ModifiedFileContents = attempt.ModifiedFileContents;
        if (execution == null) return entity;

        entity.Compiled = execution.CompilationSuccess ? true
            : execution.FailureKind == TestFailureKind.Compilation ? false : null;
        entity.Passed = execution is { CompilationSuccess: true, TestsExecuted: true } ? execution.TestPassed : null;
        entity.BaselineTestRunId = execution.BaselineTestRunId;
        entity.TestRunId = execution.TestRunId;
        entity.Answer = EmptyToNull(execution.GeneratedTestCode);
        entity.CoverageBefore = execution.CoverageBefore;
        entity.CoverageAfter = execution.CoverageAfter;
        entity.MutationScoreBefore = execution.BaselineMutationScore;
        entity.MutationScoreAfter = execution.MutationScoreAfter;
        if (execution.TestRunId == null) return entity;

        entity.CoverageMeasurementStatus = StatusOf(
            execution.CoverageBefore, execution.CoverageAfter, execution.CoverageImprovement);
        entity.MutationMeasurementStatus = StatusOf(
            execution.BaselineMutationScore, execution.MutationScoreAfter, execution.MutationScoreImprovement);
        entity.MeasurementPolicyVersion = EvaluationImpactPolicy.Version;
        return entity;
    }

    public static AttemptEntity ToEntity(this ToolAttempt attempt)
    {
        var entity = new AttemptEntity
        {
            Id = attempt.Id,
            Kind = AttemptKind.Agent,
            ExperimentMatrixWorkItemId = attempt.MatrixWorkItemId,
            CandidateMethodId = attempt.CandidateMethodId,
            AttemptNumber = attempt.AttemptNumber,
            BaselineTestRunId = attempt.TargetedBaselineId,
            TestRunId = attempt.PostAttemptTestRunId,
            TimeoutSeconds = attempt.TimeoutSeconds,
            ImageName = EmptyToNull(attempt.ImageName),
            ToolVersion = EmptyToNull(attempt.ToolVersion),
            ReportedModel = EmptyToNull(attempt.ReportedModel),
            InputTokens = attempt.InputTokens,
            OutputTokens = attempt.OutputTokens,
            UsageStatus = attempt.UsageStatus,
            UsageSource = EmptyToNull(attempt.UsageSource),
            UsagePolicyVersion = EmptyToNull(attempt.UsagePolicyVersion),
            StartedAt = NowIfUnset(attempt.StartedAt),
            EndedAt = attempt.CompletedAt,
            Status = attempt.RunStatus.ToString(),
            ExitCode = attempt.ExitCode,
            WorkspaceIntegrityStatus = attempt.WorkspaceIntegrityStatus,
            Compiled = attempt.ValidationOutcome switch
            {
                ToolValidationOutcome.Passed or ToolValidationOutcome.TestsFailed => true,
                ToolValidationOutcome.BuildFailed => false,
                _ => null
            },
            Passed = attempt.ValidationOutcome switch
            {
                ToolValidationOutcome.Passed => true,
                ToolValidationOutcome.TestsFailed => false,
                _ => null
            },
            Outcome = attempt.ObservedOutcome == ToolObservedOutcome.NotEvaluated
                ? null
                : attempt.ObservedOutcome.ToString(),
            ErrorMessage = EmptyToNull(attempt.Notes),
            CoverageBefore = attempt.CoverageBefore,
            CoverageAfter = attempt.CoverageAfter,
            CoverageMeasurementStatus = attempt.CoverageMeasurementStatus,
            MutationScoreBefore = attempt.MutationScoreBefore,
            MutationScoreAfter = attempt.MutationScoreAfter,
            MutationMeasurementStatus = attempt.MutationMeasurementStatus,
            MeasurementPolicyVersion = EmptyToNull(attempt.MeasurementPolicyVersion),
            ArtifactPath = EmptyToNull(attempt.ArtifactPath)
        };
        if (attempt.CompletedAt == null) return entity;

        entity.GenerationSeconds = attempt.GenerationDurationSeconds;
        entity.ValidationSeconds = attempt.ValidationDurationSeconds;
        entity.TotalSeconds = attempt.TotalAttemptDurationSeconds;
        entity.ChangedFilesCount = attempt.ChangedFilesCount;
        entity.ProductionFilesChanged = attempt.ProductionFilesChanged;
        entity.TestFilesChanged = attempt.TestFilesChanged;
        entity.ProjectFilesChanged = attempt.ProjectFilesChanged;
        entity.DeletedFilesCount = attempt.DeletedFilesCount;
        return entity;
    }

    public static AttemptStepEntity ToEntity(this GenerationStep step, int attemptId)
    {
        var start = NowIfUnset(step.StartedAt);
        return new AttemptStepEntity
        {
            AttemptId = attemptId,
            StepOrder = (int)step.StepType,
            StepName = step.StepType.ToString(),
            Status = step.Status.ToString(),
            SkipReason = EmptyToNull(step.SkipReason),
            StartedAt = start,
            EndedAt = step.CompletedAt ?? start.AddSeconds(Math.Max(0, step.DurationSeconds)),
            Prompt = EmptyToNull(step.Prompt),
            Response = EmptyToNull(step.Response),
            Success = step.Success,
            ErrorMessage = EmptyToNull(step.ErrorMessage),
            InputTokens = step.InputTokens,
            OutputTokens = step.OutputTokens,
            UsageStatus = step.UsageStatus,
            UsageSource = EmptyToNull(step.UsageSource),
            UsagePolicyVersion = EmptyToNull(step.UsagePolicyVersion)
        };
    }

    public static AttemptStepEntity ToEntity(this ToolStep step, int attemptId, int order)
    {
        return new AttemptStepEntity
        {
            AttemptId = attemptId,
            StepOrder = order,
            StepName = step.Name,
            Status = nameof(GenerationStepStatus.Executed),
            Prompt = EmptyToNull(step.Prompt),
            Response = EmptyToNull(step.Response),
            Success = step.Success,
            UsageStatus = TokenUsageVocabulary.Missing
        };
    }

    private const string NotMeasured = "NotMeasured";

    /// <summary>What the comparison of the two runs says: a missing change means that they measured something else.</summary>
    private static string StatusOf(double? before, double? after, double? change)
    {
        return (before, after) switch
        {
            (null, null) => "MissingBoth",
            (null, _) => "MissingBaseline",
            (_, null) => "MissingPost",
            _ => change == null ? "ScopeMismatch" : "Paired"
        };
    }

    private static string StatusOf(GenerationAttempt attempt)
    {
        if (attempt.TestExecution == null)
            return string.IsNullOrWhiteSpace(attempt.ErrorMessage) ? "Completed" : "Failed";

        return attempt.TestExecution.FailureKind switch
        {
            TestFailureKind.None => "Completed",
            TestFailureKind.Generation => "GenerationFailed",
            TestFailureKind.Compilation => "CompilationFailed",
            TestFailureKind.Runtime => "RuntimeFailed",
            TestFailureKind.Assertion => "AssertionFailed",
            TestFailureKind.Infrastructure => "InfrastructureFailed",
            _ => "Failed"
        };
    }

    private static DateTime NowIfUnset(DateTime time) => time == default ? DateTime.UtcNow : time;

    private static string? EmptyToNull(string? value) => string.IsNullOrWhiteSpace(value) ? null : value;
}
