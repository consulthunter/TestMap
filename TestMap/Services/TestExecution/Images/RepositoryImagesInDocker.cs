using System.Globalization;

namespace TestMap.Services.TestExecution.Images;

/// <summary>An image of a repository as Docker has it.</summary>
/// <param name="Name">With its tag, or null when another image took the name over.</param>
public sealed record DockerImage(string? Name, string Id, DateTimeOffset? CreatedAt);

/// <summary>
/// Asks Docker about the images of repositories, and removes them. Only images with both of version 4's labels are
/// ever listed, so nothing else can be removed through here.
/// </summary>
public sealed class RepositoryImagesInDocker(IDockerCli docker, string context)
{
    private const char Separator = '\t';

    public async Task<IReadOnlyList<DockerImage>> ListAsync()
    {
        var result = await RunAsync(
        [
            "image", "ls", "--no-trunc",
            "--filter", $"label={DockerNames.VersionLabel}", "--filter", $"label={DockerNames.RepositoryImageLabel}",
            "--format", "{{.Repository}}:{{.Tag}}\t{{.ID}}\t{{.CreatedAt}}"
        ]);
        return result.StdOut
            .Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries)
            .Select(line => line.Split(Separator))
            .Where(parts => parts.Length == 3)
            .Select(parts => new DockerImage(
                parts[0].Contains("<none>", StringComparison.Ordinal) ? null : parts[0], parts[1], ReadTime(parts[2])))
            .ToList();
    }

    /// <returns>The id, or null when there is no such image.</returns>
    public async Task<string?> FindIdAsync(string image)
    {
        var result = await docker.RunDockerAsync(
            ["--context", context, "image", "inspect", "--format", "{{.Id}}", image]);
        return result.ExitCode == 0 ? result.StdOut.Trim() : null;
    }

    /// <summary>The versions of Stryker and the coverage tools, which the shared image has as a label. Empty without one.</summary>
    public async Task<string> ReadToolsAsync(string sharedImage)
    {
        var result = await docker.RunDockerAsync(
        [
            "--context", context, "image", "inspect", "--format",
            $"{{{{index .Config.Labels \"{DockerNames.ToolsLabel}\"}}}}", sharedImage
        ]);
        var tools = result.ExitCode == 0 ? result.StdOut.Trim() : string.Empty;
        return tools == "<no value>" ? string.Empty : tools;
    }

    /// <summary>
    /// The layers that TestMap added to the .NET image, unpacked. Docker shares equal layers between images, so the
    /// sum of several is more than they take on the disk.
    /// </summary>
    public async Task<long> ReadOwnSizeAsync(string image)
    {
        var result = await RunAsync(
            ["history", "--no-trunc", "--human=false", "--format", "{{.Size}}\t{{.CreatedBy}}", image]);
        long size = 0;
        // The newest layer comes first.
        foreach (var line in result.StdOut.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries))
        {
            var parts = line.Split(Separator, 2);
            if (parts.Length != 2) continue;
            if (long.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out var layer)) size += layer;
            if (parts[1].StartsWith(RepositoryImageRecipe.FirstLine, StringComparison.Ordinal)) break;
        }

        return size;
    }

    /// <summary>Never by force: Docker then keeps an image that a container still uses.</summary>
    /// <returns>What Docker said against it, or null when it is gone.</returns>
    public async Task<string?> RemoveAsync(string nameOrId)
    {
        var result = await docker.RunDockerAsync(["--context", context, "image", "rm", nameOrId]);
        return result.ExitCode == 0 ? null : result.StdErr.Trim();
    }

    public async Task<ProcessExecutionResult> RunAsync(IReadOnlyList<string> arguments)
    {
        List<string> all = ["--context", context, .. arguments];
        var result = await docker.RunDockerAsync(all);
        return result.ExitCode == 0
            ? result
            : throw new ProcessExecutionException(
                "docker", string.Join(" ", all), result.StdOut, result.StdErr, result.ExitCode);
    }

    /// <summary>Docker writes "2026-12-29 14:12:01 +0000 UTC", with the name of the zone at the end.</summary>
    private static DateTimeOffset? ReadTime(string text)
    {
        var parts = text.Split(' ');
        return parts.Length >= 3 && DateTimeOffset.TryParseExact(
            string.Join(' ', parts.Take(3)), "yyyy-MM-dd HH:mm:ss zzz", CultureInfo.InvariantCulture,
            DateTimeStyles.None, out var time)
            ? time
            : null;
    }
}
