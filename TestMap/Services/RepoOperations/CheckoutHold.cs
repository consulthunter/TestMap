using TestMap.App;

namespace TestMap.Services.RepoOperations;

public interface ICheckoutHold
{
    /// <summary>
    /// Takes the run's checkout and its output folder until what it returns is disposed, or stops with the name of the run that has
    /// one of them.
    /// </summary>
    Task<IAsyncDisposable> HoldAsync(CancellationToken cancellationToken = default);
}

/// <summary>
/// Gives a run its checkout for itself, from before it is cloned until the run is over, and the folder with its database. A run
/// changes the files in its checkout for every attempt it builds, so a second one there would build and test the first one's
/// changes. Two in one database would take each other's rows for their own.
/// </summary>
public sealed class CheckoutHold(ProjectContext context, IRevisionWorkspaceLock workspaceLock) : ICheckoutHold
{
    public async Task<IAsyncDisposable> HoldAsync(CancellationToken cancellationToken = default)
    {
        var checkout = await workspaceLock.AcquireAsync(context.Project.DirectoryPath, cancellationToken);
        try
        {
            var output = string.IsNullOrWhiteSpace(context.Project.DatabasePath)
                ? null
                : await workspaceLock.AcquireAsync(Path.GetDirectoryName(context.Project.DatabasePath)!, cancellationToken);
            context.HoldsCheckout = true;
            return new Hold(context, checkout, output);
        }
        catch
        {
            await checkout.DisposeAsync();
            throw;
        }
    }

    private sealed class Hold(ProjectContext context, IAsyncDisposable checkout, IAsyncDisposable? output) : IAsyncDisposable
    {
        public async ValueTask DisposeAsync()
        {
            context.HoldsCheckout = false;
            if (output != null) await output.DisposeAsync();
            await checkout.DisposeAsync();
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
