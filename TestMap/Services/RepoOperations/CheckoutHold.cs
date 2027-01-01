using TestMap.App;

namespace TestMap.Services.RepoOperations;

public interface ICheckoutHold
{
    /// <summary>Takes the run's checkout until what it returns is disposed, or stops with the name of the run that has it.</summary>
    Task<IAsyncDisposable> HoldAsync(CancellationToken cancellationToken = default);
}

/// <summary>
/// Gives a run its checkout for itself, from before it is cloned until the run is over. A run changes the files in its checkout
/// for every attempt it builds, so a second one there would build and test the first one's changes.
/// </summary>
public sealed class CheckoutHold(ProjectContext context, IRevisionWorkspaceLock workspaceLock) : ICheckoutHold
{
    public async Task<IAsyncDisposable> HoldAsync(CancellationToken cancellationToken = default)
    {
        var handle = await workspaceLock.AcquireAsync(context.Project.DirectoryPath, cancellationToken);
        context.HoldsCheckout = true;
        return new Hold(context, handle);
    }

    private sealed class Hold(ProjectContext context, IAsyncDisposable handle) : IAsyncDisposable
    {
        public async ValueTask DisposeAsync()
        {
            context.HoldsCheckout = false;
            await handle.DisposeAsync();
            if (string.IsNullOrWhiteSpace(context.Project.TempDirPath)) return;

            try
            {
                EmptyParentFolders.Delete(context.Project.DirectoryPath, context.Project.TempDirPath);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                // Another run uses the folder by now.
            }
        }
    }
}
