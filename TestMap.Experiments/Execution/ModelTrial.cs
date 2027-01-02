using TestMap.Experiments.Measurement;
using TestMap.Experiments.Selection;
using TestMap.Experiments.Tasks;
using TestMap.Generation;
using TestMap.Generation.Prompts;
using TestMap.Models.Code;
using TestMap.Models.Experiment;
using TestMap.Models.Targets;
using TestMap.Persistence.Ef.Repositories.Experiment;
using TestMap.Services.StaticAnalysis.Assertions;
using TestMap.Services.TestExecution.Machine;
using ExperimentTestExecution = TestMap.Models.Experiment.TestExecution;

namespace TestMap.Experiments.Execution;

/// <summary>Measures the patches of a model in an experiment, and keeps what is known about each as an attempt.</summary>
/// <param name="describe">Starts the record of an attempt, with the model and the settings that it is made with.</param>
/// <param name="showScores">Whether repairs are told coverage and the mutation score.</param>
/// <param name="change">The test that the task has changed. Null when it only adds tests.</param>
internal sealed class ModelTrial(
    IPatchMeasurementService measurement,
    IAttemptMetricComparisonService comparison,
    GenerationAttemptRepository repository,
    AssertionStrengthAnalyzer assertions,
    ICheckoutWatch checkout,
    ITaskDefinition task,
    CandidateMethodContext candidate,
    int? experimentRunId,
    int? baselineTestRunId,
    bool showScores,
    TestChange? change,
    Func<PatchAttempt, GenerationAttempt> describe) : IPatchTrial<ModelPatch>
{
    private readonly List<GenerationAttempt> _attempts = [];
    private WorkStopwatch? _stopwatch;

    /// <summary>In the order in which they were made. They are measured, and not saved yet.</summary>
    public IReadOnlyList<GenerationAttempt> Attempts => _attempts;

    public async Task<PatchPlace> StartAsync(PatchAttempt attempt, CancellationToken cancellationToken)
    {
        await checkout.StartAttemptAsync(attempt.Number, cancellationToken);
        var record = describe(attempt);
        if (attempt.RepairOf is { } repaired)
        {
            var parent = _attempts.Single(x => x.AttemptNumber == repaired);
            record.IsRepairAttempt = true;
            record.ParentAttemptId = parent.Id > 0 ? parent.Id : null;
            record.ParentAttemptNumber = repaired;
        }

        // It gets its id before its test is analyzed, because what the test adds is saved under that id. The row has no end
        // until the attempt is saved, and nothing counts it before that.
        if (record.CandidateMethodId > 0) record.Id = await repository.StartAsync(record, cancellationToken);
        _attempts.Add(record);
        _stopwatch = checkout.StartStopwatch();
        return new PatchPlace();
    }

    public async Task<PatchFeedback> TryAsync(ModelPatch patch, CancellationToken cancellationToken)
    {
        var attempt = _attempts[^1];
        PatchMeasurement measured;
        try
        {
            Take(attempt, patch);
            if (patch is { TestCode: null, Problem: { } problem })
            {
                measured = PatchMeasurement.Of(problem);
                attempt.ErrorMessage = problem.Summary;
                attempt.TestExecution = WithoutAnswer(problem.Summary);
            }
            else
            {
                var measuring = checkout.StartStopwatch();
                measured = await MeasureAsync(patch, attempt, cancellationToken);
                attempt.Checks = measured.Checks;
                attempt.TestExecution = Describe(patch, measured);
                measuring.Stop();
                attempt.ValidationDurationSeconds = (patch.ApplyingTime + measuring.Elapsed).TotalSeconds;
            }
        }
        finally
        {
            _stopwatch!.Stop();
            attempt.CompletedAt = DateTime.UtcNow;
            attempt.TotalDurationSeconds = _stopwatch.Elapsed.TotalSeconds;
        }

        var found = await checkout.LookAfterAttemptAsync(attempt.AttemptNumber, cancellationToken);
        attempt.WorkspaceIntegrityStatus = found.Status.ToString();
        if (!found.Status.IsVerified())
        {
            measured = PatchMeasurement.Of(new PatchProblem(
                TestFailureKind.Infrastructure, "workspace-integrity", found.Status.ToString(), found.Details));
            TakeBrokenCheckout(attempt, attempt.TestExecution, found);
        }

        await checkout.RestoreAsync(attempt.AttemptNumber, cancellationToken);
        return measured.ToFeedback(showScores);
    }

    private async Task<PatchMeasurement> MeasureAsync(
        ModelPatch patch, GenerationAttempt attempt, CancellationToken cancellationToken)
    {
        if (patch.Problem is { } problem)
        {
            var failed = PatchMeasurement.Of(problem);
            // An attempt that got as far as the test file, and isn't measured, has the values before it all the same.
            return problem.Stage is "application" or "roslyn-pre-build"
                ? failed with { Metrics = await GetBaselineAsync(cancellationToken) }
                : failed;
        }

        var measured = await measurement.MeasureAsync(
            new PatchToMeasure
            {
                Candidate = candidate,
                Origin = MemberAnalysisOrigin.LlmAttempt(attempt.Id > 0 ? attempt.Id : null),
                BaselineTestRunId = baselineTestRunId,
                ExperimentRunId = experimentRunId,
                Change = change
            },
            cancellationToken);
        return measured.Metrics.ImpactStatus == AttemptMetricComparison.NotMeasured.ImpactStatus
            ? measured with { Metrics = await GetBaselineAsync(cancellationToken) }
            : measured;
    }

    private Task<AttemptMetricComparison> GetBaselineAsync(CancellationToken cancellationToken)
    {
        return comparison.CompareAsync(candidate.Method.MemberId, baselineTestRunId, null, cancellationToken);
    }

    private ExperimentTestExecution Describe(ModelPatch patch, PatchMeasurement measured)
    {
        var name = patch.TestMethodName ?? string.Empty;
        var test = measured.FindTest(name);
        var result = ToTestExecution(measured, task.Judge(measured.Evidence).Outcome);
        result.GeneratedTestCode = patch.TestCode;
        result.GeneratedTestMethodName = patch.TestMethodName;
        result.RoslynValidationSucceeded = patch.Check?.Succeeded ?? true;
        result.RoslynValidationSkipped = patch.Check?.Skipped ?? false;
        result.RoslynDiagnosticsBeforeCount = patch.Check?.Before.Diagnostics.Count ?? 0;
        result.RoslynDiagnosticsAfterCount = patch.Check?.After.Diagnostics.Count ?? 0;
        result.NewRoslynDiagnosticsCount = patch.Check?.NewDiagnostics.Count ?? 0;
        result.NewRoslynDiagnostics = patch.Check?.DescribeNewDiagnostics() ?? string.Empty;
        result.ExecutionTimeMs = measured.TimeOf(name) is { } time ? (long)Math.Round(time) : null;
        result.BaselineTestRunId = baselineTestRunId;
        result.MemberId = test?.MemberId;
        // The assertions of a test that couldn't be read as part of its project come from its text.
        result.Assertions = test?.Assertions ??
                            (patch.TestCode is { } code && assertions.AnalyzeText(code, name) is { } counts
                                ? new TestAssertions(counts, AssertionBasis.Text)
                                : null);
        result.PatchApplicationOutcome = patch.ApplicationOutcome;
        result.AppliedUsingCount = patch.AddedUsings;
        result.AppliedHelperCount = patch.AddedHelpers;
        return result;
    }

    private static void Take(GenerationAttempt attempt, ModelPatch patch)
    {
        attempt.GenerationDurationSeconds = patch.WritingTime.TotalSeconds;
        attempt.PatchApplicationOutcome = patch.ApplicationOutcome;
        attempt.ModifiedFilePath = patch.FilePath;
        attempt.ModifiedFileContents = patch.FileContents;
        attempt.UsageStatus = patch.Tokens.Status;
        attempt.UsageSource = patch.Tokens.Source;
        attempt.UsagePolicyVersion = patch.Tokens.PolicyVersion;
        if (patch.Answer is not { } answer) return;

        attempt.GenerationSteps = answer.Steps.Select(ToStep).ToList();
        attempt.InputTokens = patch.Tokens.Input;
        attempt.OutputTokens = patch.Tokens.Output;
        attempt.TotalTokensUsed = answer.TotalTokens;
    }

    /// <summary>What was measured, as the attempt of a model keeps it.</summary>
    internal static ExperimentTestExecution ToTestExecution(PatchMeasurement measured, GeneratedTestClassification outcome)
    {
        return new ExperimentTestExecution
        {
            CompilationSuccess = measured.Compiled == true,
            TestsExecuted = measured.TestsRan,
            TestPassed = measured.Passed,
            CoverageBefore = measured.Metrics.CoverageBefore,
            CoverageAfter = measured.Metrics.CoverageAfter,
            CoverageImprovement = measured.Metrics.CoverageDelta,
            CoverageMeasurementStatus = measured.Metrics.CoverageStatus,
            BaselineMutationScore = measured.Metrics.MutationScoreBefore,
            MutationScoreAfter = measured.Metrics.MutationScoreAfter,
            MutationScoreImprovement = measured.Metrics.MutationScoreDelta,
            MutationMeasurementStatus = measured.Metrics.MutationStatus,
            ImpactMeasurementStatus = measured.Metrics.ImpactStatus,
            Classification = MapClassification(outcome),
            FailureKind = measured.FailureKind,
            FailureStage = measured.FailureStage,
            FailureCategory = measured.FailureCategory,
            FailureSummary = measured.FailureSummary,
            StructuredErrors = measured.StructuredErrors,
            ErrorLogs = measured.Errors,
            TestRunId = measured.TestRunId
        };
    }

    private static ExperimentTestExecution WithoutAnswer(string? problem)
    {
        return new ExperimentTestExecution
        {
            FailureKind = TestFailureKind.Generation,
            ErrorLogs = problem,
            FailureStage = "generation",
            FailureCategory = nameof(TestFailureKind.Generation),
            FailureSummary = problem
        };
    }

    private static void TakeBrokenCheckout(
        GenerationAttempt attempt, ExperimentTestExecution execution, WorkspaceIntegrityObservation found)
    {
        attempt.ErrorMessage = found.Details;
        execution.TestPassed = false;
        execution.Classification = TestClassification.ValidationFailed;
        attempt.FailureKind = execution.FailureKind = TestFailureKind.Infrastructure;
        attempt.FailureStage = execution.FailureStage = "workspace-integrity";
        attempt.FailureCategory = execution.FailureCategory = found.Status.ToString();
        execution.FailureSummary = found.Details;
    }

    private static TestClassification MapClassification(
        GeneratedTestClassification classification)
    {
        return classification switch
        {
            GeneratedTestClassification.ValidatedEvidencePositive => TestClassification.ValidatedEvidencePositive,
            GeneratedTestClassification.FailedEvidencePositive => TestClassification.FailedEvidencePositive,
            GeneratedTestClassification.ValidatedLowImpact => TestClassification.ValidatedLowImpact,
            GeneratedTestClassification.ValidatedImpactUnknown => TestClassification.ValidatedImpactUnknown,
            _ => TestClassification.ValidationFailed
        };
    }

    private static GenerationStep ToStep(GenerationStepMetadata step)
    {
        return new GenerationStep
        {
            StepType = step.StepType,
            Prompt = step.Prompt,
            Response = step.Response,
            ResponseFormat = step.ResponseFormat,
            StructuredResponseJson = step.StructuredResponseJson,
            PromptVersion = step.PromptVersion,
            ValidationStatus = step.ValidationStatus,
            TokenCount = step.TokenCount,
            InputTokens = step.InputTokens,
            OutputTokens = step.OutputTokens,
            UsageStatus = step.UsageStatus,
            UsageSource = step.UsageSource,
            UsagePolicyVersion = step.UsagePolicyVersion,
            DurationSeconds = step.DurationSeconds,
            StartedAt = step.StartedAt,
            CompletedAt = step.CompletedAt,
            Success = step.Success,
            ErrorMessage = step.ErrorMessage,
            Status = step.Status,
            SkipReason = step.SkipReason
        };
    }
}
