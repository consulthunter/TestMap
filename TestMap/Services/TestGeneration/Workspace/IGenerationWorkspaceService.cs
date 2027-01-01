namespace TestMap.Services.TestGeneration.Workspace;

/// <summary>The checkout while <c>generate-tests</c> works in it.</summary>
public interface IGenerationWorkspaceService
{
    /// <summary>Takes a checkout that has no changes of its own.</summary>
    Task EnsureWorkspaceReadyAsync(CancellationToken cancellationToken = default);

    /// <summary>Makes the changes so far the start of every next attempt.</summary>
    Task KeepChangesAsync(CancellationToken cancellationToken = default);

    /// <summary>Takes back what was changed since the last changes that were kept.</summary>
    Task RollbackChangesAsync(CancellationToken cancellationToken = default);

    /// <summary>Keeps the changes, and commits them to the branch of this run.</summary>
    Task PersistAcceptedChangesAsync(string message, CancellationToken cancellationToken = default);

    /// <summary>Puts the checkout back to how it was before the run. The branch stays.</summary>
    Task RestoreAsync(CancellationToken cancellationToken = default);
}
