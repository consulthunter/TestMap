using System.Formats.Tar;
using System.Globalization;
using System.Text;
using TestMap.App;
using TestMap.Rules;
using TestMap.Services.TestExecution.Machine;
using TestMap.Services.TestExecution.Plan;

namespace TestMap.Services.TestExecution.Images;

/// <summary>
/// A container of a repository's image that waits, and in which steps of a plan run. The plan and the script are copied
/// in, never built in. It sees no folder of the host, and has no network while a step runs. It is gone after its use.
/// </summary>
internal sealed class ImageContainer : IAsyncDisposable
{
    /// <summary>The network that every Docker has, with access to the outside.</summary>
    private const string Bridge = "bridge";

    private readonly ProjectContext _context;
    private readonly IDockerCli _docker;
    private readonly RepositoryImageRequest _request;
    private readonly RepositoryImagesInDocker _images;
    private readonly MachineLease _lease;
    private readonly string _name;

    private ImageContainer(
        ProjectContext context, IDockerCli docker, RepositoryImageRequest request, string part, MachineLease lease)
    {
        _lease = lease;
        _context = context;
        _docker = docker;
        _request = request;
        _images = new RepositoryImagesInDocker(docker, request.DockerContext);
        _name = $"{request.Container.Name}-{part}";
    }

    /// <param name="part">The end of its name.</param>
    /// <param name="lease">Its turn on the machine, which ends when the container is gone.</param>
    /// <param name="changes">The files that an attempt changed. They go in before anything runs.</param>
    /// <param name="restore">
    /// The project whose packages are restored when a project file changed, as it is called in the container. A new
    /// package isn't in the image, so only then the container has a network, and only until the packages are there.
    /// </param>
    public static async Task<ImageContainer> StartAsync(
        ProjectContext context, IDockerCli docker, RepositoryImageRequest request, string image, string part,
        MachineLease lease, WorkspaceChanges? changes = null, string? restore = null)
    {
        var container = new ImageContainer(context, docker, request, part, lease);
        try
        {
            await container.StartAsync(image, changes, restore);
            return container;
        }
        catch
        {
            await container.DisposeAsync();
            throw;
        }
    }

    /// <summary>
    /// Runs the step, and gives what was written down about it. A command that fails is a result. A container that is gone
    /// isn't, and neither is one without a record.
    /// </summary>
    public async Task<StepRecord> RunAsync(string step, IReadOnlyList<string> only)
    {
        var result = await _docker.RunDockerAsync(
        [
            "--context", _request.DockerContext, "exec", _name, "python3", $"{RunnerFiles.LinuxFolder}/{RunnerFiles.Script}",
            step, .. only
        ]);
        await _request.LogAsync($"Container {_name}, step {step}, exit code {result.ExitCode}", result);
        if (result.ExitCode != 0) await RequireRunningAsync();

        await using var archive = TemporaryFile();
        var copied = await CopyOutAsync($"{RunnerFiles.LinuxFolder}/{StepRecord.FileName(step)}", archive);
        if (copied.ExitCode != 0)
            throw new InvalidOperationException($"The step {step} left no record in the container {_name}. The log has its output.");
        await using var reader = new TarReader(archive);
        var entry = await reader.GetNextEntryAsync();
        if (entry?.DataStream == null) throw new InvalidDataException($"The record of the step {step} is no file.");
        using var text = new StreamReader(entry.DataStream, Encoding.UTF8);
        var json = await text.ReadToEndAsync();
        await RunnerFiles.SaveRecordAsync(_request.StepsDirectory, step, json);
        return StepRecord.Read(json);
    }

    /// <summary>Gives a folder of the repository in the container to <paramref name="collect"/>, or nothing when it isn't there.</summary>
    public async Task CollectAsync(string folder, Action<Stream> collect)
    {
        await using var archive = TemporaryFile();
        var copied = await CopyOutAsync($"{RepositoryImageRecipe.ProjectDirectory}/{folder}", archive);
        if (copied.ExitCode != 0)
        {
            // A step that stopped early has no such folder. Whoever reads the results then finds none and says so.
            await _request.LogAsync($"No results from container {_name}", copied);
            return;
        }

        collect(archive);
    }

    /// <summary>Copies files of a folder on this machine to the same place in the repository.</summary>
    public async Task CopyInAsync(string directory, IEnumerable<string> paths)
    {
        await using var archive = TemporaryFile();
        await using (var writer = new TarWriter(archive, TarEntryFormat.Gnu, true))
            foreach (var path in paths.Order(StringComparer.Ordinal))
                await writer.WriteEntryAsync(Path.Combine(directory, path), path);
        await CopyInAsync(archive, RepositoryImageRecipe.ProjectDirectory);
    }

    public async ValueTask DisposeAsync()
    {
        try
        {
            await _docker.RunDockerAsync(["--context", _request.DockerContext, "rm", "-f", _name]);
        }
        finally
        {
            await _lease.DisposeAsync();
        }
    }

    private async Task StartAsync(string image, WorkspaceChanges? changes, string? restore)
    {
        var needsPackages = restore != null && changes != null && ImageRules.NeedsPackages(changes.Paths.ToList());
        await _images.RunAsync(
        [
            // Without "never", Docker would look for a missing image on Docker Hub, where anyone can use the name.
            // The first process of a container has to clear up after others, which "sleep" doesn't and "--init" does.
            "create", "--pull", "never", "--init", "--name", _name, .. _lease.Arguments,
            .. _request.Container.Labels.SelectMany(label => new[] { "--label", label }),
            "--network", needsPackages ? Bridge : "none", image, "sleep", "infinity"
        ]);
        await using (var files = RunnerFiles.Archive(_request.Prepared.Plan)) await CopyInAsync(files, RunnerFiles.LinuxParent);
        if (changes != null) await CopyChangesAsync(changes);
        await _images.RunAsync(["start", _name]);
        foreach (var paths in (changes?.Deleted ?? []).Chunk(100))
            await _images.RunAsync(["exec", _name, "rm", "-f", "--", .. paths]);
        if (!needsPackages) return;

        _context.Project.Logger?.Information(
            "The attempt changed a project file, so its packages are restored with a network before the run.");
        // A failure isn't the end here. The build then fails for the same reason, and says so.
        await _request.LogAsync($"Restore in container {_name}", await _docker.RunDockerAsync(
            ["--context", _request.DockerContext, "exec", _name, "dotnet", "restore", restore!]));
        await _images.RunAsync(["network", "disconnect", Bridge, _name]);
    }

    private async Task CopyChangesAsync(WorkspaceChanges changes)
    {
        if (changes.Files.Count == 0) return;

        // By Docker's clock, which also timed the build in the image. The clock of this machine can differ from it.
        var created = await _images.RunAsync(["inspect", "--format", "{{.Created}}", _name]);
        if (!DateTimeOffset.TryParse(
                created.StdOut.Trim(), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var time))
            throw new InvalidOperationException($"Docker gave no time for the container {_name}.");

        await using var archive = TemporaryFile();
        // The format counts in whole seconds, so the next one is never earlier than the container.
        changes.Write(archive, time.AddSeconds(1));
        await CopyInAsync(archive, RepositoryImageRecipe.ProjectDirectory);
    }

    private async Task CopyInAsync(Stream archive, string folder)
    {
        archive.Position = 0;
        List<string> arguments = ["--context", _request.DockerContext, "cp", "-", $"{_name}:{folder}"];
        var copied = await _docker.RunDockerAsync(arguments, input: archive);
        if (copied.ExitCode != 0)
            throw new ProcessExecutionException(
                "docker", string.Join(" ", arguments), copied.StdOut, copied.StdErr, copied.ExitCode);
    }

    private async Task<ProcessExecutionResult> CopyOutAsync(string path, Stream archive)
    {
        var copied = await _docker.RunDockerAsync(
            ["--context", _request.DockerContext, "cp", $"{_name}:{path}", "-"], archive);
        archive.Position = 0;
        return copied;
    }

    /// <summary><c>docker exec</c> also fails when the container is gone, and that isn't a result of the attempt.</summary>
    private async Task RequireRunningAsync()
    {
        var state = await _images.RunAsync(["inspect", "--format", "{{.State.Running}}", _name]);
        if (state.StdOut.Trim() != "true")
            throw new InvalidOperationException($"The container {_name} stopped before its command was done.");
    }

    private static FileStream TemporaryFile()
    {
        return new FileStream(
            Path.GetTempFileName(), FileMode.Open, FileAccess.ReadWrite, FileShare.None, 1 << 16,
            FileOptions.DeleteOnClose);
    }
}
