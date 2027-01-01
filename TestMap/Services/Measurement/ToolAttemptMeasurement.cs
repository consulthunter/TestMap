using TestMap.Models.AgentTools;
using TestMap.Models.Experiment;

namespace TestMap.Services.Measurement;

public static class ToolAttemptMeasurement
{
    /// <summary>Writes what was measured to the attempt of an agent.</summary>
    /// <param name="outcome">What the attempt counts as, from the task.</param>
    public static void Take(this ToolAttempt attempt, PatchMeasurement measured, GeneratedTestClassification outcome)
    {
        attempt.PostAttemptTestRunId = measured.TestRunId;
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
}
