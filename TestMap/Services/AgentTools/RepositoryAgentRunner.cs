using System.Diagnostics;
using System.Formats.Tar;
using System.Net;
using System.Net.NetworkInformation;
using System.Text;
using TestMap.App;
using TestMap.Services.ModelCalls;
using TestMap.Services.TestExecution;
using TestMap.Services.TestExecution.Images;
using TestMap.Services.TestExecution.Machine;

namespace TestMap.Services.AgentTools;

/// <summary>The repository's image that attempts are measured in.</summary>
public sealed record AgentImage(string DockerContext, string Id);

/// <summary>
/// Runs an agent in a container of the repository's own image, so it builds and tests in what it is judged in. The agents come
/// from one image, which Docker connects read-only. The container sees no folder of the host, and its only way out is to the
/// model: through a second container, which passes connections on to <see cref="ModelProxy"/>.
/// </summary>
public sealed class RepositoryAgentRunner(ProjectContext context, IDockerCli docker, MachineService machine)
{
    /// <summary>On the image with the agents: which ones it has, with spaces between them.</summary>
    public const string AgentsLabel = "testmap.agents";

    /// <summary>Where the agents are, in their own image and in the container. Some of them know it by this path.</summary>
    private const string AgentsFolder = "/opt/testmap-agents";

    private const string AttemptFolder = "/attempt";
    private const string RelayFile = "relay.py";
    private const string ModelName = "model";
    private const int ModelPort = 8080;

    /// <summary>Instead of a key, since most agents don't start without one.</summary>
    private const string NoKey = "kept-by-testmap";

    public async Task<ToolRunResult> RunAsync(
        ToolRunRequest request, AgentImage image, string agentsImage, TimeSpan timeout, CancellationToken cancellationToken)
    {
        var environment = request.ResolvedEnvironment;
        var provider = environment.GetValueOrDefault("TESTMAP_LLM_PROVIDER") ?? string.Empty;
        var server = ModelServer.Find(
                         provider, environment.GetValueOrDefault("TESTMAP_LLM_BASE_URL"),
                         environment.GetValueOrDefault("TESTMAP_LLM_API_KEY")) ??
                     throw new InvalidOperationException(
                         $"An agent in the repository's image can't use the provider '{provider}' yet. It works with openai, " +
                         "anthropic, ollama, and every server that copies OpenAI's interface.");

        await docker.EnsureDockerContextReadyAsync(image.DockerContext);
        var names = DockerNames.ForAgentRun(request.ToolConfig.Id, $"{request.Attempt.Id}", request.WorkspacePath);
        await RemoveLeftoversAsync(image.DockerContext, names);

        // Its time limit starts when its turn does.
        await using var lease = await machine.EnterAsync(
            image.DockerContext, MachineWork.Agent, names.Name, request.ToolConfig.Id, cancellationToken);
        await using var proxy = await ModelProxy.StartAsync(
            server, await FindAddressAsync(image.DockerContext), Path.Combine(request.ArtifactPath, "model-calls.jsonl"));
        var run = new AgentContainer(docker, image, names, lease);
        try
        {
            await run.ConnectToAsync(proxy.Port);
            await run.CreateAsync(agentsImage, CreateEnvironment(request, $"http://{ModelName}:{ModelPort}{proxy.Path}"));
            await CopyInAsync(run, request, cancellationToken);
            await run.StartAsync(proxy.Path);
            return await RunAgentAsync(run, request, proxy, timeout, cancellationToken);
        }
        finally
        {
            await run.RemoveAsync();
        }
    }

    private async Task<ToolRunResult> RunAgentAsync(
        AgentContainer run, ToolRunRequest request, ModelProxy proxy, TimeSpan timeout, CancellationToken cancellationToken)
    {
        var family = request.ToolConfig.Family;
        var stopwatch = Stopwatch.StartNew();
        var running = run.ExecuteAsync("bash", "-c", $"PATH=\"$PATH:{AgentsFolder}/bin\" exec bash {AgentsFolder}/run/{family}.sh");
        var timedOut = false;
        try
        {
            await running.WaitAsync(timeout, cancellationToken);
        }
        catch (TimeoutException)
        {
            timedOut = true;
        }

        // What it wrote is still there after that, and says what it did until then.
        if (timedOut) await run.KillAsync();
        var result = await running;
        stopwatch.Stop();
        await CopyOutAsync(run, request.ArtifactPath);

        var version = Path.Combine(request.ArtifactPath, $"{family}-version.txt");
        return new ToolRunResult
        {
            ExitCode = timedOut ? 124 : result.ExitCode,
            StdOut = result.StdOut,
            StdErr = timedOut ? result.StdErr + "[testmap] The agent ran out of time and was stopped." : result.StdErr,
            Elapsed = stopwatch.Elapsed,
            TimedOut = timedOut,
            ToolVersion = File.Exists(version) ? (await File.ReadAllTextAsync(version, CancellationToken.None)).Trim() : string.Empty,
            ModelAnswers = proxy.Usage.Answers,
            Usage = proxy.Usage.Total
        };
    }

    /// <summary>What an agent's own script reads. The key isn't in it, and the address is the one of the relay.</summary>
    internal static Dictionary<string, string> CreateEnvironment(ToolRunRequest request, string modelAddress)
    {
        var resolved = new Dictionary<string, string>(request.ResolvedEnvironment)
        {
            ["TESTMAP_LLM_BASE_URL"] = modelAddress, ["TESTMAP_LLM_API_KEY"] = NoKey
        };
        var environment = DockerToolRunner.BuildContainerEnvironment(new ToolRunRequest
        {
            Attempt = request.Attempt, ToolConfig = request.ToolConfig, ResolvedEnvironment = resolved
        });
        environment["TESTMAP_WORKSPACE"] = RepositoryImageRecipe.ProjectDirectory;
        environment.TryAdd("ANTHROPIC_BASE_URL", modelAddress);
        return environment;
    }

    private async Task CopyInAsync(AgentContainer run, ToolRunRequest request, CancellationToken cancellationToken)
    {
        await using (var history = TemporaryFile())
        {
            await AgentHistory.WriteAsync(request.WorkspacePath, history, cancellationToken);
            await run.PrepareAsync();
            await run.CopyInAsync(history, RepositoryImageRecipe.ProjectDirectory);
        }

        await using var files = new MemoryStream();
        await using (var writer = new TarWriter(files, TarEntryFormat.Gnu, true))
        {
            foreach (var (folder, name) in new[]
                     {
                         (request.ArtifactPath, AttemptFolder), (Path.Combine(request.WorkspacePath, ".testmap"),
                             $"{RepositoryImageRecipe.ProjectDirectory}/.testmap")
                     })
            {
                await writer.WriteEntryAsync(
                    new GnuTarEntry(TarEntryType.Directory, name[1..] + "/")
                    {
                        Mode = (UnixFileMode)Convert.ToInt32("755", 8)
                    }, cancellationToken);
                if (!Directory.Exists(folder)) continue;
                foreach (var path in Directory.EnumerateFiles(folder).Order(StringComparer.Ordinal))
                {
                    // Nothing but what the attempt starts with. The record of the calls may be there already.
                    if (Path.GetExtension(path) is not (".md" or ".json")) continue;
                    await using var content = File.OpenRead(path);
                    await writer.WriteEntryAsync(
                        new GnuTarEntry(TarEntryType.RegularFile, $"{name[1..]}/{Path.GetFileName(path)}") { DataStream = content },
                        cancellationToken);
                }
            }
        }

        await run.CopyInAsync(files, "/");
    }

    private async Task CopyOutAsync(AgentContainer run, string artifactPath)
    {
        var unpacked = Directory.CreateTempSubdirectory("testmap4-attempt-");
        try
        {
            await using var archive = TemporaryFile();
            await run.CopyOutAsync(AttemptFolder, archive);
            if (ContainerResults.Unpack(archive, unpacked.FullName) is > 0 and var links)
                context.Project.Logger?.Warning("{Count} links that an agent wrote were left in its container.", links);
            foreach (var file in unpacked.EnumerateFiles("*", SearchOption.AllDirectories))
            {
                var target = Path.Combine(
                    artifactPath, Path.GetRelativePath(unpacked.FullName + AttemptFolder, file.FullName));
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                file.CopyTo(target, true);
            }
        }
        finally
        {
            unpacked.Delete(true);
        }
    }

    /// <summary>
    /// The address of this machine that only its containers reach, on Linux. Docker Desktop gives its containers a way to
    /// this machine itself.
    /// </summary>
    private async Task<IPAddress> FindAddressAsync(string dockerContext)
    {
        var result = await docker.RunDockerAsync(
            ["--context", dockerContext, "network", "inspect", "bridge", "--format", "{{range .IPAM.Config}}{{.Gateway}} {{end}}"]);
        var own = NetworkInterface.GetAllNetworkInterfaces()
            .SelectMany(x => x.GetIPProperties().UnicastAddresses)
            .Select(x => x.Address.ToString())
            .ToHashSet(StringComparer.Ordinal);
        return result.StdOut.Split([' ', '\r', '\n'], StringSplitOptions.RemoveEmptyEntries).FirstOrDefault(own.Contains) is { } gateway
            ? IPAddress.Parse(gateway)
            : IPAddress.Loopback;
    }

    /// <summary>An attempt that was stopped hard left its containers and its network behind.</summary>
    private async Task RemoveLeftoversAsync(string dockerContext, DockerContainerIdentity names)
    {
        var filters = names.Labels.SelectMany(label => new[] { "--filter", $"label={label}" }).ToList();
        foreach (var (list, remove) in new (string[], string[])[]
                 {
                     (["ps", "--all"], ["rm", "-f"]), (["network", "ls"], ["network", "rm"])
                 })
        {
            var found = await docker.RunDockerAsync(["--context", dockerContext, .. list, "--quiet", .. filters]);
            foreach (var id in found.StdOut.Split(
                         ['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                await docker.RunDockerAsync(["--context", dockerContext, .. remove, id]);
        }
    }

    private static FileStream TemporaryFile()
    {
        return new FileStream(
            Path.GetTempFileName(), FileMode.Open, FileAccess.ReadWrite, FileShare.None, 1 << 16, FileOptions.DeleteOnClose);
    }

    /// <summary>The container of the agent, the one that leads to the model, and the network between the two.</summary>
    private sealed class AgentContainer(IDockerCli docker, AgentImage image, DockerContainerIdentity names, MachineLease lease)
    {
        private const string Bridge = "bridge";
        private readonly RepositoryImagesInDocker _docker = new(docker, image.DockerContext);
        private readonly string _relay = $"{names.Name}-{ModelName}";
        private readonly string[] _labels = names.Labels.SelectMany(label => new[] { "--label", label }).ToArray();

        /// <summary>Starts the way to the model. Only this container is on two networks.</summary>
        public async Task ConnectToAsync(int port)
        {
            await _docker.RunAsync(["network", "create", "--internal", .. _labels, names.Name]);
            await _docker.RunAsync(
            [
                "create", "--pull", "never", "--init", "--name", _relay, .. _labels, .. lease.Arguments, "--network", Bridge,
                "--add-host", "host.docker.internal:host-gateway", image.Id,
                "python3", $"/{RelayFile}", $"{ModelPort}", "host.docker.internal", $"{port}"
            ]);
            await using var script = new MemoryStream();
            await using (var writer = new TarWriter(script, TarEntryFormat.Gnu, true))
            await using (var text = typeof(RepositoryAgentRunner).Assembly.GetManifestResourceStream(RelayFile) ??
                                    throw new InvalidOperationException($"{RelayFile} isn't built into TestMap."))
                await writer.WriteEntryAsync(new GnuTarEntry(TarEntryType.RegularFile, RelayFile) { DataStream = text });
            await CopyInAsync(_relay, script, "/");
            await _docker.RunAsync(["network", "connect", "--alias", ModelName, names.Name, _relay]);
            await _docker.RunAsync(["start", _relay]);
        }

        public async Task CreateAsync(string agentsImage, IReadOnlyDictionary<string, string> environment)
        {
            await _docker.RunAsync(
            [
                "create", "--pull", "never", "--init", "--name", names.Name, .. _labels, .. lease.Arguments,
                "--network", names.Name,
                "--mount", $"type=image,source={agentsImage},target={AgentsFolder},image-subpath={AgentsFolder[1..]}",
                .. environment.SelectMany(x => new[] { "-e", $"{x.Key}={x.Value}" }), image.Id, "sleep", "infinity"
            ]);
        }

        /// <summary>A history that is in the image could go on after the commit.</summary>
        public async Task PrepareAsync()
        {
            await _docker.RunAsync(["start", names.Name]);
            await _docker.RunAsync(["exec", names.Name, "rm", "-rf", $"{RepositoryImageRecipe.ProjectDirectory}/.git"]);
        }

        /// <summary>Checks that the model can be reached, so that this never looks like a failure of the agent.</summary>
        public async Task StartAsync(string path)
        {
            await _docker.RunAsync(["exec", names.Name, "git", "-c", "safe.directory=*", "reset", "--quiet"]);
            var check = $"""
                         import time, urllib.request
                         for i in range(40):
                             try:
                                 urllib.request.urlopen("http://{ModelName}:{ModelPort}{path}{ModelProxy.HealthPath}", timeout=5); break
                             except OSError as problem:
                                 if i == 39: raise SystemExit(str(problem))
                                 time.sleep(0.25)
                         """;
            var result = await ExecuteAsync("python3", "-c", check);
            if (result.ExitCode == 0) return;

            var log = await docker.RunDockerAsync(["--context", image.DockerContext, "logs", _relay]);
            throw new InvalidOperationException(
                "The agent's container can't reach TestMap, which passes its calls on to the model. A firewall on this machine " +
                $"can be the reason. {result.StdErr.Trim()} {log.StdErr.Trim()}");
        }

        public Task<ProcessExecutionResult> ExecuteAsync(params string[] command)
        {
            return docker.RunDockerAsync(["--context", image.DockerContext, "exec", names.Name, .. command]);
        }

        public async Task KillAsync()
        {
            await docker.RunDockerAsync(["--context", image.DockerContext, "kill", names.Name]);
        }

        public Task CopyInAsync(Stream archive, string folder)
        {
            return CopyInAsync(names.Name, archive, folder);
        }

        public async Task CopyOutAsync(string path, Stream archive)
        {
            var copied = await docker.RunDockerAsync(
                ["--context", image.DockerContext, "cp", $"{names.Name}:{path}", "-"], archive);
            if (copied.ExitCode != 0) throw new InvalidOperationException($"The attempt's files stay in the container: {copied.StdErr.Trim()}");
            archive.Position = 0;
        }

        public async Task RemoveAsync()
        {
            await docker.RunDockerAsync(["--context", image.DockerContext, "rm", "-f", names.Name, _relay]);
            await docker.RunDockerAsync(["--context", image.DockerContext, "network", "rm", names.Name]);
        }

        private async Task CopyInAsync(string container, Stream archive, string folder)
        {
            archive.Position = 0;
            var copied = await docker.RunDockerAsync(
                ["--context", image.DockerContext, "cp", "-", $"{container}:{folder}"], input: archive);
            if (copied.ExitCode != 0)
                throw new InvalidOperationException($"The agent's container didn't take its files: {copied.StdErr.Trim()}");
        }
    }
}
