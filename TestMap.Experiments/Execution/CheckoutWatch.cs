using TestMap.Experiments.Workspace;
using TestMap.Models.Targets;
using TestMap.Services.RepoOperations;
using TestMap.Services.TestExecution;
using TestMap.Services.TestExecution.Machine;

namespace TestMap.Experiments.Execution;

/// <summary>The checkout between attempts.</summary>
internal interface ICheckoutWatch
{
    /// <summary>Stops the run when the checkout isn't as it has to be at this point.</summary>
    Task<WorkspaceIntegrityObservation> RequireAsync(
        IntegrityCheckpoint checkpoint, int? attemptNumber, CancellationToken cancellationToken);

    /// <summary>Called before an attempt may change anything.</summary>
    Task StartAttemptAsync(int attemptNumber, CancellationToken cancellationToken);

    /// <summary>Looks whether the attempt changed anything but files.</summary>
    Task<WorkspaceIntegrityObservation> LookAfterAttemptAsync(int attemptNumber, CancellationToken cancellationToken);

    /// <summary>Takes back what the attempt changed. Does nothing when no attempt started since the last time.</summary>
    Task RestoreAsync(int? attemptNumber, CancellationToken cancellationToken);

    /// <summary>A stopwatch that leaves out the time spent waiting for a turn on the machine.</summary>
    WorkStopwatch StartStopwatch();
}

/// <summary>
/// Makes sure that every attempt starts in the checkout as it was at the pinned commit, and takes back what the attempt changed.
/// </summary>
/// <param name="lane">Who changes it, for the log.</param>
internal sealed class CheckoutWatch(
    RollbackWorkspaceService workspace,
    IWorkspaceIntegrityService integrity,
    BuildTestService buildTest,
    int? experimentRunId,
    string? lane = null) : ICheckoutWatch
{
    private bool _changed;

    public async Task<WorkspaceIntegrityObservation> RequireAsync(
        IntegrityCheckpoint checkpoint, int? attemptNumber, CancellationToken cancellationToken)
    {
        var observation = await integrity.EvaluateAsync(
            checkpoint, false, experimentRunId, lane, null, attemptNumber, cancellationToken);
        return observation.Status.IsVerified()
            ? observation
            : throw new InvalidOperationException(
                $"Workspace integrity checkpoint '{checkpoint}' failed with status '{observation.Status}'. " +
                observation.Details);
    }

    public async Task StartAttemptAsync(int attemptNumber, CancellationToken cancellationToken)
    {
        await RequireAsync(IntegrityCheckpoint.PreAttempt, attemptNumber, cancellationToken);
        _changed = true;
    }

    public Task<WorkspaceIntegrityObservation> LookAfterAttemptAsync(int attemptNumber, CancellationToken cancellationToken)
    {
        return integrity.EvaluateAsync(
            IntegrityCheckpoint.PostAttemptPreAnalysis, true, experimentRunId, lane, null, attemptNumber, cancellationToken);
    }

    public async Task RestoreAsync(int? attemptNumber, CancellationToken cancellationToken)
    {
        if (!_changed) return;

        await workspace.RollbackChangesAsync(cancellationToken);
        await RequireAsync(IntegrityCheckpoint.PostRollback, attemptNumber, cancellationToken);
        _changed = false;
    }

    public WorkStopwatch StartStopwatch()
    {
        return new WorkStopwatch(() => buildTest.Waited);
    }
}
