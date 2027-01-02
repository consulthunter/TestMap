namespace TestMap.Services.Targets;

/// <summary>For files that several repositories, and several runs of TestMap, use at the same time.</summary>
public static class SharedFile
{
    private static readonly TimeSpan LongestWait = TimeSpan.FromSeconds(30);

    /// <summary>For one reading or writing, which another one holds up only for a moment.</summary>
    private static readonly TimeSpan ShortWait = TimeSpan.FromSeconds(5);

    /// <summary>
    /// Waits until no other run changes the file, and keeps the others waiting until what it returns is disposed. The system
    /// lets go of it when the process ends, however it ends.
    /// </summary>
    public static Task<FileStream> LockAsync(string path, CancellationToken cancellationToken = default)
    {
        // The file stays: were it deleted, two could hold a file of this name at once.
        return RetryAsync(LongestWait, () =>
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
            return Task.FromResult(new FileStream(path + ".lock", FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None));
        }, cancellationToken);
    }

    /// <summary>Reads or writes a file. On Windows, one that somebody is reading can't be replaced at that moment.</summary>
    public static Task<T> RetryAsync<T>(Func<Task<T>> attempt, CancellationToken cancellationToken = default)
    {
        return RetryAsync(ShortWait, attempt, cancellationToken);
    }

    public static Task PublishAsync(string path, ReadOnlyMemory<byte> content, CancellationToken cancellationToken = default)
    {
        return RetryAsync(async () =>
        {
            await new AtomicFilePublisher().PublishAsync(path, content, cancellationToken);
            return true;
        }, cancellationToken);
    }

    /// <summary>Reads a file without getting in the way of whoever replaces it meanwhile.</summary>
    public static Task<byte[]> ReadAsync(string path, CancellationToken cancellationToken = default)
    {
        return RetryAsync(async () =>
        {
            await using var file = new FileStream(
                path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var content = new MemoryStream();
            await file.CopyToAsync(content, cancellationToken);
            return content.ToArray();
        }, cancellationToken);
    }

    /// <summary>Takes the file at this path for one run alone, or returns null when another run has it.</summary>
    public static FileStream? TryHold(string path)
    {
        try
        {
            return new FileStream(
                path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None, 1, FileOptions.DeleteOnClose);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private static async Task<T> RetryAsync<T>(
        TimeSpan longest, Func<Task<T>> attempt, CancellationToken cancellationToken)
    {
        var deadline = DateTimeOffset.UtcNow + longest;
        while (true)
        {
            try
            {
                return await attempt();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException && DateTimeOffset.UtcNow < deadline)
            {
                await Task.Delay(50, cancellationToken);
            }
        }
    }
}
