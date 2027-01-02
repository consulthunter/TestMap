using TestMap.Generation.Agents;
using TestMap.Models.AgentTools;
using TestMap.Models.Experiment;

namespace TestMap.Experiments.Measurement;

internal static class ToolAttemptMeasurement
{
    /// <summary>Writes what came back from an agent to its attempt, before it is measured.</summary>
    public static void Take(this ToolAttempt attempt, AgentPatch patch)
    {
        attempt.RunStatus = patch.Status;
        (attempt.ValidationOutcome, attempt.ObservedOutcome) = patch.Status switch
        {
            ToolRunStatus.Completed => (ToolValidationOutcome.NotEvaluated, ToolObservedOutcome.ChangedNotValidated),
            ToolRunStatus.CompletedNoChange => (ToolValidationOutcome.NotEvaluated, ToolObservedOutcome.NoChange),
            ToolRunStatus.TimedOut => (ToolValidationOutcome.TimedOut, ToolObservedOutcome.TimedOut),
            _ => (ToolValidationOutcome.ToolFailed, ToolObservedOutcome.ToolFailed)
        };
        attempt.Notes = patch.RunProblem ?? string.Empty;
        attempt.ImageName = patch.ImageName;
        attempt.ExitCode = patch.ExitCode;
        attempt.ToolVersion = patch.ToolVersion;
        attempt.CompletedAt = patch.CompletedAt;
        attempt.ElapsedSeconds = patch.WritingTime.TotalSeconds;
        attempt.GenerationDurationSeconds = patch.WritingTime.TotalSeconds;
        attempt.EstimatedPromptTokens = patch.EstimatedPromptTokens;
        attempt.ReportedModel = patch.ReportedModel;
        attempt.InputTokens = patch.Tokens.Input;
        attempt.OutputTokens = patch.Tokens.Output;
        attempt.UsageStatus = patch.Tokens.Status;
        attempt.UsageSource = patch.Tokens.Source ?? string.Empty;
        attempt.UsagePolicyVersion = patch.Tokens.PolicyVersion;
        attempt.UsageAvailable = patch.Tokens.Status == TokenUsageVocabulary.CompleteReported;
        attempt.ChangedFilesCount = patch.ChangedFiles.Count;
        attempt.ProductionFilesChanged = patch.ChangedFiles.Count(IsProductionFile);
        attempt.TestFilesChanged = patch.ChangedFiles.Count(IsTestFile);
        attempt.ProjectFilesChanged = patch.ChangedFiles.Count(IsProjectFile);
        attempt.DeletedFilesCount = patch.DeletedFiles;
    }

    /// <summary>Writes what was measured to the attempt of an agent.</summary>
    /// <param name="outcome">What the attempt counts as, from the task.</param>
    public static void Take(this ToolAttempt attempt, PatchMeasurement measured, GeneratedTestClassification outcome)
    {
        attempt.PostAttemptTestRunId = measured.TestRunId;
        attempt.Checks = measured.Checks;
        attempt.Compiled = measured.Compiled;
        attempt.TestsRan = measured.TestsRan;
        attempt.FailureKind = measured.FailureKind;
        attempt.FailureStage = measured.FailureStage;
        attempt.FailureCategory = measured.FailureCategory;
        attempt.FailureSummary = measured.FailureSummary;
        attempt.Errors = measured.Errors;
        attempt.CoverageBefore = measured.Metrics.CoverageBefore;
        attempt.CoverageAfter = measured.Metrics.CoverageAfter;
        attempt.CoverageDelta = measured.Metrics.CoverageDelta;
        attempt.CoverageMeasurementStatus = measured.Metrics.CoverageStatus;
        attempt.MutationScoreBefore = measured.Metrics.MutationScoreBefore;
        attempt.MutationScoreAfter = measured.Metrics.MutationScoreAfter;
        attempt.MutationScoreDelta = measured.Metrics.MutationScoreDelta;
        attempt.MutationMeasurementStatus = measured.Metrics.MutationStatus;
        attempt.ImpactMeasurementStatus = measured.Metrics.ImpactStatus;
        attempt.MeasurementPolicyVersion = measured.TestRunId == null ? string.Empty : EvaluationImpactPolicy.Version;
        attempt.ValidationOutcome = measured switch
        {
            { Passed: true } => ToolValidationOutcome.Passed,
            { Compiled: false } => ToolValidationOutcome.BuildFailed,
            { Compiled: true, FailureKind: not TestFailureKind.Infrastructure } => ToolValidationOutcome.TestsFailed,
            _ => ToolValidationOutcome.NotEvaluated
        };
        attempt.ObservedOutcome = Enum.Parse<ToolObservedOutcome>(outcome.ToString());
    }

    internal static bool IsTestFile(string path)
    {
        var normalized = path.Replace('\\', '/');
        return normalized.Contains("test", StringComparison.OrdinalIgnoreCase) &&
               normalized.EndsWith(".cs", StringComparison.OrdinalIgnoreCase);
    }

    internal static bool IsProductionFile(string path)
    {
        return path.EndsWith(".cs", StringComparison.OrdinalIgnoreCase) && !IsTestFile(path);
    }

    internal static bool IsProjectFile(string path)
    {
        return path.EndsWith(".csproj", StringComparison.OrdinalIgnoreCase) ||
               path.EndsWith(".sln", StringComparison.OrdinalIgnoreCase) ||
               path.EndsWith(".props", StringComparison.OrdinalIgnoreCase) ||
               path.EndsWith(".targets", StringComparison.OrdinalIgnoreCase);
    }
}
