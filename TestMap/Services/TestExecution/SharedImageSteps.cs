using TestMap.App;
using TestMap.Services.TestExecution.Images;
using TestMap.Services.TestExecution.Machine;
using TestMap.Services.TestExecution.Plan;

namespace TestMap.Services.TestExecution;

/// <summary>
/// Runs the steps of a plan in the shared image, each in a new container that has the checkout and the folder with the plan
/// mounted. This is how everything runs on Windows, and <c>generate-tests</c> for a repository without a test project.
/// </summary>
/// <param name="stepsDirectory">Has the plan and the script, and gets the records.</param>
internal sealed class SharedImageSteps(
    ProjectContext context,
    IDockerCli docker,
    string dockerContext,
    string image,
    DockerContainerIdentity container,
    string windowsNetwork,
    string stepsDirectory,
    string logPath,
    MachineService machine,
    string runId)
{
    public async Task<StepRecord> RunAsync(string step, IReadOnlyList<string> only)
    {
        await docker.EnsureDockerContextReadyAsync(dockerContext);
        await RemoveLeftoversAsync();
        var record = Path.Combine(stepsDirectory, StepRecord.FileName(step));
        File.Delete(record);

        await using var lease = await machine.EnterAsync(
            dockerContext, step == PlanSteps.Mutation ? MachineWork.Mutation : MachineWork.Build, runId, step);
        List<string> started =
            ["--context", dockerContext, .. CreateArguments(
                dockerContext, container, context.Project.DirectoryPath, stepsDirectory, image, windowsNetwork, lease.Arguments,
                step, only)];
        try
        {
            await RequireAsync(started);
            // Its exit code stands in the record too.
            await RequireAsync(["--context", dockerContext, "wait", container.Name]);
        }
        finally
        {
            var logs = await docker.RunDockerAsync(["--context", dockerContext, "logs", container.Name]);
            await File.AppendAllTextAsync(logPath, string.Join(Environment.NewLine,
            [
                $"===== Container {container.Name}, step {step} ({DateTimeOffset.Now:O}) =====", logs.StdOut, logs.StdErr,
                string.Empty
            ]));
            await docker.RunDockerAsync(["--context", dockerContext, "rm", "-f", container.Name]);
        }

        return File.Exists(record)
            ? StepRecord.Read(await File.ReadAllTextAsync(record))
            : throw new InvalidOperationException(
                $"The step {step} left no record in the container {container.Name}. The log has its output.");
    }

    internal static IReadOnlyList<string> CreateArguments(
        string dockerContext, DockerContainerIdentity container, string checkout, string stepsDirectory, string image,
        string windowsNetwork, IReadOnlyList<string> limits, string step, IReadOnlyList<string> only)
    {
        var isWindows = new DockerRuntimePathMapper().IsWindowsContext(dockerContext);
        var root = isWindows ? DockerRuntimePathMapper.WindowsProjectRoot : DockerRuntimePathMapper.LinuxProjectRoot;
        var folder = isWindows ? RunnerFiles.WindowsFolder : RunnerFiles.LinuxFolder;
        return
        [
            // Without "never", Docker would look for a missing image on Docker Hub, where anyone can use the name.
            "run", "-d", "--pull", "never", .. limits, .. container.RunArguments,
            .. isWindows && !string.IsNullOrWhiteSpace(windowsNetwork) ? ["--network", windowsNetwork.Trim()] : Array.Empty<string>(),
            "-v", $"{checkout}:{root}", "-v", $"{stepsDirectory}:{folder}", image,
            isWindows ? DockerRuntimePathMapper.WindowsPythonCommand : "python3",
            isWindows ? $@"{folder}\{RunnerFiles.Script}" : $"{folder}/{RunnerFiles.Script}", step, .. only
        ];
    }

    /// <summary>
    /// An interrupted run leaves its container behind, and that container may still be writing to the
    /// workspace. Only this version's containers on this workspace are removed.
    /// </summary>
    private async Task RemoveLeftoversAsync()
    {
        var filters = container.Labels.SelectMany(label => new[] { "--filter", $"label={label}" });
        var listed = await docker.RunDockerAsync(["--context", dockerContext, "ps", "--all", "--quiet", .. filters]);
        if (listed.ExitCode != 0) return;

        foreach (var id in listed.StdOut.Split(
                     ['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            context.Project.Logger?.Warning(
                "Removing container '{ContainerId}', left behind on this workspace by an earlier run.", id);
            await docker.RunDockerAsync(["--context", dockerContext, "rm", "-f", id]);
        }
    }

    private async Task RequireAsync(IReadOnlyList<string> arguments)
    {
        var result = await docker.RunDockerAsync(arguments);
        if (result.ExitCode != 0)
            throw new ProcessExecutionException(
                "docker", string.Join(" ", arguments), result.StdOut, result.StdErr, result.ExitCode);
    }
}
