using System.Globalization;

namespace TestMap.Services.TestExecution.Images;

/// <summary>An image of a repository as Docker has it.</summary>
/// <param name="Name">With its tag, or null when another image took the name over.</param>
public sealed record DockerImage(string? Name, string Id);

/// <summary>
/// Asks Docker about the images of repositories, and removes them. Only images with both of version 4's labels are
/// ever listed. That isn't enough to remove one, since an image that is built on another inherits its labels: it also
/// needs a name that only TestMap gives.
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
            "--format", "{{.Repository}}:{{.Tag}}\t{{.ID}}"
        ]);
        return result.StdOut
            .Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries)
            .Select(line => line.Split(Separator))
            .Where(parts => parts.Length == 2)
            .Select(parts => new DockerImage(
                parts[0].Contains("<none>", StringComparison.Ordinal) ? null : parts[0], parts[1]))
            .ToList();
    }

    /// <returns>The id, or null when there is no such image.</returns>
    public async Task<string?> FindIdAsync(string image)
    {
        var result = await docker.RunDockerAsync(
            ["--context", context, "image", "inspect", "--format", "{{.Id}}", image]);
        return result.ExitCode == 0 ? result.StdOut.Trim() : null;
    }

    /// <summary>
    /// When the image got its name. When it was made says less: with every layer from Docker's cache, a new image is as
    /// old as those.
    /// </summary>
    public async Task<DateTimeOffset?> ReadNamedAtAsync(string image)
    {
        var result = await docker.RunDockerAsync(
            ["--context", context, "image", "inspect", "--format", "{{json .Metadata.LastTagTime}}", image]);
        return result.ExitCode == 0 &&
               DateTimeOffset.TryParse(
                   result.StdOut.Trim().Trim('"'), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var time) &&
               time.Year > 1
            ? time
            : null;
    }

    /// <summary>
    /// The versions of Stryker and the coverage tools, from the shared image or from a layer that has some of them. Empty
    /// without the label, which means unknown, and without the image.
    /// </summary>
    public Task<string> ReadToolsAsync(string image)
    {
        return ReadLabelAsync(image, DockerNames.ToolsLabel);
    }

    /// <returns>Its value, or nothing when there is no such label or image.</returns>
    public async Task<string> ReadLabelAsync(string image, string label)
    {
        var result = await docker.RunDockerAsync(
        [
            "--context", context, "image", "inspect", "--format",
            $"{{{{index .Config.Labels \"{label}\"}}}}", image
        ]);
        var value = result.ExitCode == 0 ? result.StdOut.Trim() : string.Empty;
        return value == "<no value>" ? string.Empty : value;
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

    /// <summary>
    /// Removes the image if it has a name of TestMap's and is still the one with this id. Never by force: Docker then
    /// keeps an image that a container still uses.
    /// </summary>
    /// <returns>What stands against it, or null when it is gone.</returns>
    public async Task<string?> RemoveAsync(string name, string id)
    {
        if (!RepositoryImageName.IsOwn(name)) return "TestMap doesn't give such names.";
        if (await FindIdAsync(name) != id) return "Another image has the name now, or none.";
        var result = await docker.RunDockerAsync(["--context", context, "image", "rm", name]);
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
}
