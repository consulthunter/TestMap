using System.Diagnostics;
using System.Formats.Tar;

namespace TestMap.Services.AgentTools;

/// <summary>
/// The git history that an agent gets: what led to the commit, with the tags on it. The checkout also has what came after it,
/// where the change that an agent is asked for can already be.
/// </summary>
internal static class AgentHistory
{
    private const UnixFileMode File = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.GroupRead | UnixFileMode.OtherRead;

    private const UnixFileMode Folder = File | UnixFileMode.UserExecute | UnixFileMode.GroupExecute | UnixFileMode.OtherExecute;

    /// <summary>Writes a <c>.git</c> folder as a tar file. Git itself picks the objects, since a history can be large.</summary>
    /// <param name="checkout">Its HEAD is the commit. Nothing in it changes.</param>
    public static async Task WriteAsync(string checkout, Stream archive, CancellationToken cancellationToken)
    {
        var folder = Directory.CreateTempSubdirectory("testmap4-history-");
        try
        {
            await GitAsync(["init", "--quiet", "--template=", folder.FullName], cancellationToken);
            await GitAsync(
            [
                "-C", folder.FullName, "fetch", "--quiet", "--update-head-ok", "--no-write-fetch-head",
                Path.GetFullPath(checkout), "HEAD:refs/heads/main"
            ], cancellationToken);
            var git = Path.Combine(folder.FullName, ".git");
            await System.IO.File.WriteAllTextAsync(Path.Combine(git, "HEAD"), "ref: refs/heads/main\n", cancellationToken);

            await using var writer = new TarWriter(archive, TarEntryFormat.Gnu, true);
            await writer.WriteEntryAsync(new GnuTarEntry(TarEntryType.Directory, ".git/") { Mode = Folder }, cancellationToken);
            foreach (var path in Directory.EnumerateFileSystemEntries(git, "*", SearchOption.AllDirectories).Order(StringComparer.Ordinal))
            {
                var name = ".git/" + Path.GetRelativePath(git, path).Replace('\\', '/');
                if (Directory.Exists(path))
                {
                    await writer.WriteEntryAsync(
                        new GnuTarEntry(TarEntryType.Directory, name + "/") { Mode = Folder }, cancellationToken);
                    continue;
                }

                await using var content = System.IO.File.OpenRead(path);
                await writer.WriteEntryAsync(
                    new GnuTarEntry(TarEntryType.RegularFile, name) { Mode = File, DataStream = content }, cancellationToken);
            }
        }
        finally
        {
            // Git writes its objects read-only, and Windows doesn't delete such files.
            foreach (var file in folder.EnumerateFiles("*", SearchOption.AllDirectories)) file.Attributes = FileAttributes.Normal;
            folder.Delete(true);
        }
    }

    private static async Task GitAsync(IReadOnlyList<string> arguments, CancellationToken cancellationToken)
    {
        var start = new ProcessStartInfo("git", ["-c", "safe.directory=*", "-c", "gc.auto=0", .. arguments])
        {
            RedirectStandardError = true, RedirectStandardInput = true, UseShellExecute = false
        };
        start.Environment["GIT_TERMINAL_PROMPT"] = "0";
        // A hook of Git can have set it, and then every command here would work on another repository.
        start.Environment.Remove("GIT_DIR");
        using var process = Process.Start(start) ?? throw new InvalidOperationException("Git didn't start.");
        process.StandardInput.Close();
        var error = await process.StandardError.ReadToEndAsync(cancellationToken);
        await process.WaitForExitAsync(cancellationToken);
        if (process.ExitCode != 0)
            throw new InvalidOperationException($"The history for the agent couldn't be made: {error.Trim()}");
    }
}
