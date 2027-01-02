using Serilog;
using TestMap.Experiments.Measurement;
using TestMap.Experiments.Selection;
using TestMap.Experiments.Tasks;
using TestMap.Generation;
using TestMap.Generation.Agents;
using TestMap.Models.AgentTools;
using TestMap.Models.Code;
using TestMap.Models.Experiment;
using TestMap.Models.Targets;
using TestMap.Persistence.Ef.Repositories.AgentTools;

namespace TestMap.Experiments.Execution;

/// <summary>Measures the patches of an agent in an experiment, and saves each as an attempt.</summary>
/// <param name="change">The test that the task has changed. Null when it only adds tests.</param>
/// <param name="describe">Starts the record of an attempt, with the agent and the candidate that it is for.</param>
/// <param name="findLogFolder">Where the log of an attempt goes.</param>
/// <param name="publish">Called with each attempt that is saved, when the checkout is clean again.</param>
internal sealed class AgentTrial(
    IPatchMeasurementService measurement,
    ToolAttemptRepository repository,
    ICheckoutWatch checkout,
    ITaskDefinition task,
    CandidateMethodContext candidate,
    TestChange? change,
    Func<PatchAttempt, ToolAttempt> describe,
    Func<ToolAttempt, string> findLogFolder,
    Func<ToolAttempt, CancellationToken, Task> publish,
    ILogger? log = null) : IPatchTrial<AgentPatch>
{
    private ToolAttempt _attempt = new();

    /// <summary>Whether an attempt ended as the agent meant it to, whatever its patch is worth.</summary>
    public bool AnySucceeded { get; private set; }

    public string? LastError { get; private set; }

    public async Task<PatchPlace> StartAsync(PatchAttempt attempt, CancellationToken cancellationToken)
    {
        await checkout.StartAttemptAsync(attempt.Number, cancellationToken);
        _attempt = describe(attempt);
        _attempt.Id = await repository.InsertAsync(_attempt, cancellationToken);
        _attempt.ArtifactPath = findLogFolder(_attempt);
        return new PatchPlace(_attempt.Id.ToString(), _attempt.ArtifactPath);
    }

    public async Task<PatchFeedback> TryAsync(AgentPatch patch, CancellationToken cancellationToken)
    {
        var attempt = _attempt;
        PatchMeasurement measured;
        LastError = patch.RunProblem ?? LastError;
        if (patch.LeftOut.Count > 0)
            log?.Warning(
                "Changes of the agent {ToolId} were left out, because they can't go into the checkout: {Paths}",
                attempt.ToolId, string.Join(", ", patch.LeftOut));
        try
        {
            attempt.Take(patch);
            await repository.UpdateAsync(attempt, cancellationToken);
            await repository.AddStepsAsync(attempt.Id, patch.Steps, cancellationToken);

            var integrity = await checkout.LookAfterAttemptAsync(attempt.AttemptNumber, cancellationToken);
            attempt.WorkspaceIntegrityStatus = integrity.Status.ToString();
            if (!integrity.Status.IsVerified())
            {
                attempt.ValidationOutcome = ToolValidationOutcome.ConstraintViolation;
                attempt.ObservedOutcome = ToolObservedOutcome.ValidationFailed;
                attempt.Notes = integrity.Details;
                measured = PatchMeasurement.Of(new PatchProblem(
                    TestFailureKind.Infrastructure, "workspace-integrity", integrity.Status.ToString(), integrity.Details));
            }
            else
            {
                AnySucceeded |= patch.RunProblem == null;
                measured = patch.Problem is { } problem
                    ? PatchMeasurement.Of(problem)
                    : await MeasureAsync(attempt, patch.ChangedFiles, cancellationToken);
            }
        }
        finally
        {
            attempt.TotalAttemptDurationSeconds =
                attempt.GenerationDurationSeconds + attempt.ValidationDurationSeconds;
            attempt.CompletedAt = DateTime.UtcNow;
            await repository.UpdateAsync(attempt, cancellationToken);
            await checkout.RestoreAsync(attempt.AttemptNumber, cancellationToken);
        }

        await checkout.RequireAsync(IntegrityCheckpoint.PreResultsPublication, attempt.AttemptNumber, cancellationToken);
        await publish(attempt, cancellationToken);
        return measured.ToFeedback(false);
    }

    private async Task<PatchMeasurement> MeasureAsync(
        ToolAttempt attempt, IReadOnlyList<string> changedFiles, CancellationToken cancellationToken)
    {
        var stopwatch = checkout.StartStopwatch();
        try
        {
            var measured = await measurement.MeasureAsync(
                new PatchToMeasure
                {
                    Candidate = candidate,
                    Origin = MemberAnalysisOrigin.ToolAttempt(attempt.Id),
                    BaselineTestRunId = attempt.TargetedBaselineId,
                    ExperimentRunId = attempt.ExperimentRunId,
                    Change = change,
                    ChangedFiles = changedFiles
                },
                cancellationToken);
            attempt.Take(measured, task.Judge(measured.Evidence).Outcome);
            await repository.AddChecksAsync(attempt.Id, measured.Checks, cancellationToken);
            await repository.AddTestsAsync(
                attempt, measured.Tests.Select(x => x.MemberId).ToList(), cancellationToken);
            return measured;
        }
        finally
        {
            stopwatch.Stop();
            attempt.ValidationDurationSeconds = stopwatch.Elapsed.TotalSeconds;
        }
    }
}
