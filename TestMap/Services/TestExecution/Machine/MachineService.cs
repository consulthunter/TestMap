using System.Collections.Concurrent;
using System.Globalization;
using System.Text;
using TestMap.App;
using TestMap.Rules;
using TestMap.Services.TestExecution.Images;
using TestMap.Services.Targets;

namespace TestMap.Services.TestExecution.Machine;

/// <summary>
/// Gives the work of one repository its turn on the machine and its limits, and writes down what ran when.
/// <see cref="MachineRules.Divide"/> decides who gets what.
/// </summary>
public sealed class MachineService(ProjectContext context, IDockerCli docker, MachineGate gate)
{
    public const string FileName = "container-runs.csv";

    private const string Header =
        "started_at_utc,ended_at_utc,waited_seconds,repository,commit,run_id,step,work,processors,processor_set,memory_mb," +
        "stryker_sessions,process_id,beside";

    private readonly ConcurrentDictionary<string, MachineShares> _shares = new(StringComparer.Ordinal);
    private long _waitedTicks;

    /// <summary>How long the work of this repository has waited so far, which isn't part of how long it took.</summary>
    public TimeSpan Waited => TimeSpan.FromTicks(Interlocked.Read(ref _waitedTicks));

    public async Task<MachineShares> ReadSharesAsync(string dockerContext)
    {
        if (_shares.TryGetValue(dockerContext, out var known)) return known;

        var result = await docker.RunDockerAsync(["--context", dockerContext, "info", "--format", "{{.NCPU}} {{.MemTotal}}"]);
        var parts = result.StdOut.Trim().Split(' ');
        if (result.ExitCode != 0 || parts.Length != 2 ||
            !int.TryParse(parts[0], CultureInfo.InvariantCulture, out var processors) || processors < 1 ||
            !long.TryParse(parts[1], CultureInfo.InvariantCulture, out var bytes) || bytes < 1)
            throw new InvalidOperationException($"Docker doesn't say how many processors and how much memory it has. {result.StdErr.Trim()}");

        var size = new MachineSize(processors, (int)(bytes / 1_000_000));
        var shares = MachineRules.Divide(size, context.Project.Config.RuntimeConfig.Docker.Machine);
        if (_shares.TryAdd(dockerContext, shares))
            context.Project.Logger?.Information(
                "Docker has {Processors} processors and {Memory} MB. Mutation testing gets {Mutation}; up to {Builds} builds at once " +
                "{Build} each; and up to {Agents} agents {Agent}.",
                size.Processors, size.MemoryMb, shares.Mutation, shares.BuildsAtOnce, shares.Build, shares.AgentsAtOnce,
                shares.Agent is { } agent ? $"{agent} each" : "count as builds");
        return shares;
    }

    /// <summary>The limits that results depend on, for what a study is measured with.</summary>
    public async Task<string> DescribeAsync(string dockerContext)
    {
        var shares = await ReadSharesAsync(dockerContext);
        return $"mutation testing {shares.Mutation}, a build {shares.Build}";
    }

    /// <summary>Waits until the work may start. What it returns has its limits, and ends its turn when it is disposed.</summary>
    /// <param name="runId">As in the database, so that the records can be joined.</param>
    public async Task<MachineLease> EnterAsync(
        string dockerContext, MachineWork work, string runId, string step, CancellationToken cancellationToken = default)
    {
        var shares = await ReadSharesAsync(dockerContext);
        var (kind, limits, atOnce) = work switch
        {
            MachineWork.Mutation => (work, shares.Mutation, 1),
            MachineWork.Agent when shares.Agent != null => (work, shares.Agent, shares.AgentsAtOnce),
            _ => (MachineWork.Build, shares.Build, shares.BuildsAtOnce)
        };
        var turn = await gate.EnterAsync(kind, atOnce, $"{context.Project.Owner}/{context.Project.RepoName}:{step}", cancellationToken);
        Interlocked.Add(ref _waitedTicks, turn.Waited.Ticks);
        if (turn.Waited > TimeSpan.FromSeconds(1))
            context.Project.Logger?.Information(
                "The step {Step} waited {Seconds:0} seconds for its turn on the machine.", step, turn.Waited.TotalSeconds);
        var isWindows = new DockerRuntimePathMapper().IsWindowsContext(dockerContext);
        return new MachineLease(turn, limits, isWindows, x => WriteAsync(x, limits, isWindows, work, runId, step));
    }

    private async Task WriteAsync(
        MachineTurn turn, ContainerLimits limits, bool isWindows, MachineWork work, string runId, string step)
    {
        var folder = context.Project.Config.RuntimeConfig.FilePaths.OutputDirPath;
        if (string.IsNullOrWhiteSpace(folder)) return;

        var row = string.Join(',', new[]
        {
            Time(turn.StartedAt), Time(turn.EndedAt), turn.Waited.TotalSeconds.ToString("0.0", CultureInfo.InvariantCulture),
            $"{context.Project.Owner}/{context.Project.RepoName}", context.VerifiedBaseCommit ?? context.Project.Commit ?? string.Empty,
            runId, step, work.ToString().ToLowerInvariant(), $"{limits.Processors}",
            isWindows ? string.Empty : limits.ProcessorSet, $"{limits.MemoryMb}",
            work == MachineWork.Mutation ? $"{context.Project.Config.RuntimeConfig.Docker.StrykerConcurrency}" : string.Empty,
            $"{Environment.ProcessId}", string.Join("; ", turn.Beside)
        }.Select(Escape));
        try
        {
            var path = Path.Combine(Path.GetFullPath(folder), FileName);
            await using var held = await SharedFile.LockAsync(path);
            await using var stream = new FileStream(path, FileMode.Append, FileAccess.Write, FileShare.Read);
            var text = (stream.Length == 0 ? Header + Environment.NewLine : string.Empty) + row + Environment.NewLine;
            await stream.WriteAsync(Encoding.UTF8.GetBytes(text));
        }
        catch (Exception problem) when (problem is IOException or UnauthorizedAccessException)
        {
            context.Project.Logger?.Warning("The record of the step {Step} could not be written: {Problem}", step, problem.Message);
        }
    }

    private static string Time(DateTimeOffset time)
    {
        return time.ToString("yyyy-MM-ddTHH:mm:ss.fffZ", CultureInfo.InvariantCulture);
    }

    private static string Escape(string value)
    {
        return value.IndexOfAny([',', '"', '\n', '\r']) < 0 ? value : $"\"{value.Replace("\"", "\"\"")}\"";
    }
}

/// <summary>A turn on the machine with its limits.</summary>
public sealed class MachineLease(MachineTurn turn, ContainerLimits limits, bool isWindows, Func<MachineTurn, Task> write)
    : IAsyncDisposable
{
    private bool _isDisposed;

    /// <summary>For <c>docker run</c> and <c>docker create</c>. A Windows container can't be kept to certain processors.</summary>
    public IReadOnlyList<string> Arguments =>
    [
        .. isWindows ? Array.Empty<string>() : ["--cpuset-cpus", limits.ProcessorSet],
        "--cpus", $"{limits.Processors}", "--memory", $"{limits.MemoryMb}m"
    ];

    public async ValueTask DisposeAsync()
    {
        if (_isDisposed) return;
        _isDisposed = true;
        turn.Leave();
        await write(turn);
    }
}
