using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text;
using TestMap.Services.TestExecution.Machine;
using TestMap.Models.AgentTools;
using TestMap.Models.Configuration.Experiment;
using TestMap.Models.Configuration.Runtime;
using TestMap.Services.TestExecution;
using TestMap.Services.TestExecution.Images;

namespace TestMap.Services.AgentTools;

/// <summary>
/// Runs agents in Docker. One that the image with the agents has runs in the repository's own image, which
/// <see cref="RepositoryAgentRunner"/> does. Another one still has an image of its own, with its own .NET, and works in the
/// checkout on the host.
/// </summary>
public sealed class DockerToolRunner : IAgentToolRunner
{
    private static readonly TimeSpan ContainerCommandTimeout = TimeSpan.FromSeconds(30);

    private readonly RuntimeConfig _runtimeConfig;
    private readonly ProcessRunner _runProcess;
    private readonly TimeSpan _removalPollInterval;
    private readonly TimeSpan _removalTimeout;
    private readonly MachineService? _machine;
    private readonly RepositoryAgentRunner? _inRepositoryImage;
    private readonly ConcurrentDictionary<string, IReadOnlyList<string>> _agentsOfImages = new(StringComparer.Ordinal);

    internal delegate Task<ProcessExecutionResult> ProcessRunner(
        string fileName,
        IReadOnlyList<string> arguments,
        string? workingDirectory,
        TimeSpan timeout,
        CancellationToken cancellationToken);

    public DockerToolRunner(
        RuntimeConfig runtimeConfig,
        MachineService machine,
        RepositoryAgentRunner inRepositoryImage)
        : this(runtimeConfig, RunProcessAsync, TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(60), machine, inRepositoryImage)
    {
    }

    internal DockerToolRunner(
        RuntimeConfig runtimeConfig,
        ProcessRunner runProcess,
        TimeSpan removalPollInterval,
        TimeSpan removalTimeout,
        MachineService? machine = null,
        RepositoryAgentRunner? inRepositoryImage = null)
    {
        _inRepositoryImage = inRepositoryImage;
        _machine = machine;
        _runtimeConfig = runtimeConfig;
        _runProcess = runProcess;
        _removalPollInterval = removalPollInterval;
        _removalTimeout = removalTimeout;
    }

    public Task<ToolAvailabilityResult> CheckAvailabilityAsync(
        ExperimentToolConfig tool,
        CancellationToken cancellationToken)
    {
        return CheckAvailabilityCoreAsync(tool, cancellationToken);
    }

    public Task<ToolRunPreparationResult> PrepareAsync(
        ToolRunRequest request,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(request.WorkspacePath) || !Directory.Exists(request.WorkspacePath))
            return Task.FromResult(new ToolRunPreparationResult
            {
                Success = false,
                ErrorMessage = $"Workspace path does not exist: '{request.WorkspacePath}'."
            });

        if (string.IsNullOrWhiteSpace(request.ArtifactPath))
            return Task.FromResult(new ToolRunPreparationResult
            {
                Success = false,
                ErrorMessage = "Artifact path is required."
            });

        Directory.CreateDirectory(request.ArtifactPath);
        return Task.FromResult(new ToolRunPreparationResult
        {
            Success = true,
            ImageName = _runtimeConfig.Docker.Images.AgentTools.GetValueOrDefault(request.ToolConfig.Family)
        });
    }

    public Task<ToolRunResult> RunAsync(
        ToolRunRequest request,
        CancellationToken cancellationToken)
    {
        return RunCoreAsync(request, cancellationToken);
    }

    public Task<ToolRunCollectionResult> CollectAsync(
        ToolRunRequest request,
        CancellationToken cancellationToken)
    {
        // An agent in the repository's image changed a copy. One in the checkout left no such files.
        var leftOut = AgentChanges.Apply(request.ArtifactPath, request.WorkspacePath);
        var patchPath = Path.Combine(request.ArtifactPath, "patch.diff");
        var changedFilesPath = Path.Combine(request.ArtifactPath, "changed-files.txt");
        var beforePath = Path.Combine(request.ArtifactPath, "git-before.txt");
        var afterPath = Path.Combine(request.ArtifactPath, "git-after.txt");

        var changedFiles = File.Exists(changedFilesPath)
            ? AgentToolChangedPathFilter.Filter(File.ReadAllLines(changedFilesPath))
            : [];
        if (Directory.Exists(Path.Combine(request.WorkspacePath, ".git")))
            AgentChanges.KeepIgnored(request.WorkspacePath, changedFiles);

        return Task.FromResult(new ToolRunCollectionResult
        {
            PatchDiff = File.Exists(patchPath) ? File.ReadAllText(patchPath) : string.Empty,
            ChangedFiles = changedFiles,
            LeftOut = leftOut,
            GitStatusBefore = File.Exists(beforePath) ? File.ReadAllText(beforePath) : string.Empty,
            GitStatusAfter = File.Exists(afterPath) ? File.ReadAllText(afterPath) : string.Empty
        });
    }

    /// <summary>
    /// Resolves the Docker image name for a tool from the runtime config registry.
    /// Uses <see cref="ExperimentToolConfig.ImageKey"/> when set; falls back to
    /// <see cref="ExperimentToolConfig.Id"/>. Public for unit testing without a container run.
    /// </summary>
    public string ResolveImageName(ExperimentToolConfig tool)
    {
        var key = tool.Family;
        if (!_runtimeConfig.Docker.Images.AgentTools.TryGetValue(key, out var imageName))
            throw new InvalidOperationException(
                $"No Docker image registered for agent tool key '{key}'. " +
                $"Available keys: {string.Join(", ", _runtimeConfig.Docker.Images.AgentTools.Keys)}");
        return imageName;
    }

    public async Task<string> FindWorkspaceFolderAsync(ExperimentToolConfig tool, CancellationToken cancellationToken)
    {
        return await RunsInRepositoryImageAsync(tool, cancellationToken) ? RepositoryImageRecipe.ProjectDirectory : "/workspace";
    }

    /// <summary>Whether its image is the one with the agents, which says so itself.</summary>
    private async Task<bool> RunsInRepositoryImageAsync(ExperimentToolConfig tool, CancellationToken cancellationToken)
    {
        var image = ResolveImageName(tool);
        if (!_agentsOfImages.TryGetValue(image, out var agents))
        {
            var result = await _runProcess(
                "docker",
                BuildDockerPrefix(
                [
                    "image", "inspect", "--format", $"{{{{index .Config.Labels \"{RepositoryAgentRunner.AgentsLabel}\"}}}}", image
                ]),
                null, ContainerCommandTimeout, cancellationToken);
            if (result.ExitCode != 0) return false;
            agents = _agentsOfImages[image] = result.StdOut.Split(
                ' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        }

        return agents.Contains(tool.Family, StringComparer.Ordinal);
    }

    private async Task<ToolAvailabilityResult> CheckAvailabilityCoreAsync(
        ExperimentToolConfig tool,
        CancellationToken cancellationToken)
    {
        var imageName = ResolveImageName(tool);
        var missingSecrets = tool.RequiredEnvironmentVariables
            .Where(x => string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(x)))
            .ToList();

        if (missingSecrets.Count > 0)
        {
            return new ToolAvailabilityResult
            {
                ToolId = tool.Id,
                IsAvailable = false,
                ImageName = imageName,
                MissingSecrets = missingSecrets,
                UnavailableReason = $"Missing required environment variable(s): {string.Join(", ", missingSecrets)}"
            };
        }

        var result = await _runProcess(
            "docker",
            BuildDockerPrefix(["image", "inspect", imageName]),
            null,
            TimeSpan.FromSeconds(30),
            cancellationToken);

        var problem = result.ExitCode != 0
            ? $"Docker image inspect failed for '{imageName}': {TrimForMessage(result.StdErr, result.StdOut)}"
            : await FindProblemOfDockerAsync(tool, cancellationToken);
        return new ToolAvailabilityResult
        {
            ToolId = tool.Id,
            IsAvailable = problem == null,
            ImageName = imageName,
            UnavailableReason = problem
        };
    }

    /// <returns>Why this Docker can't lend the agents to another image, or null when it can or doesn't have to.</returns>
    private async Task<string?> FindProblemOfDockerAsync(ExperimentToolConfig tool, CancellationToken cancellationToken)
    {
        if (!await RunsInRepositoryImageAsync(tool, cancellationToken)) return null;
        var storage = await _runProcess(
            "docker", BuildDockerPrefix(["info", "--format", "{{json .DriverStatus}}"]), null, ContainerCommandTimeout, cancellationToken);
        return storage.StdOut.Contains("io.containerd.snapshotter", StringComparison.Ordinal)
            ? null
            : "Docker can't connect an image to a container without its containerd image store. Docs/SETUP.md says how to turn it on.";
    }

    private async Task<ToolRunResult> RunCoreAsync(
        ToolRunRequest request,
        CancellationToken cancellationToken)
    {
        var preparation = await PrepareAsync(request, cancellationToken);
        if (!preparation.Success)
            throw new InvalidOperationException(preparation.ErrorMessage);

        var imageName = ResolveImageName(request.ToolConfig);
        var timeout = request.Attempt.TimeoutSeconds > 0
            ? TimeSpan.FromSeconds(request.Attempt.TimeoutSeconds)
            : TimeSpan.FromMinutes(Math.Max(1, request.ToolConfig.TimeoutMinutes));

        var container = CreateContainerIdentity(request);
        var containerName = container.Name;

        if (_inRepositoryImage != null && await RunsInRepositoryImageAsync(request.ToolConfig, cancellationToken))
            return await _inRepositoryImage.RunAsync(
                request,
                request.RepositoryImage ?? throw new InvalidOperationException(
                    $"The agent {request.ToolConfig.Family} runs in the repository's own image, and this repository has none."),
                imageName, timeout, cancellationToken);

        // Its time limit starts when its turn does.
        await using var lease = _machine == null
            ? null
            : await _machine.EnterAsync(
                new DockerRuntimePathMapper().ResolveContext(_runtimeConfig.Docker.DefaultContext, false), MachineWork.Agent, containerName, request.ToolConfig.Id, cancellationToken);
        var args = BuildDockerRunArguments(request, imageName, container, lease?.Arguments);

        ProcessExecutionResult result;
        try
        {
            result = await _runProcess(
                "docker",
                BuildDockerPrefix(args),
                request.WorkspacePath,
                timeout,
                cancellationToken);
        }
        catch (OperationCanceledException)
        {
            await StopContainerAsync(containerName);
            throw;
        }

        var stdErr = result.TimedOut
            ? result.StdErr + await StopContainerAsync(containerName) + Environment.NewLine
            : result.StdErr;

        var versionPath = Path.Combine(request.ArtifactPath, $"{request.ToolConfig.Family}-version.txt");
        return new ToolRunResult
        {
            ExitCode = result.TimedOut ? 124 : result.ExitCode,
            StdOut = result.StdOut,
            StdErr = stdErr,
            Elapsed = result.Elapsed,
            TimedOut = result.TimedOut,
            ToolVersion = File.Exists(versionPath) ? File.ReadAllText(versionPath).Trim() : string.Empty
        };
    }

    internal static List<string> BuildDockerRunArguments(
        ToolRunRequest request,
        string imageName,
        DockerContainerIdentity? container = null,
        IReadOnlyList<string>? limits = null)
    {
        List<string> args =
        [
            "run",
            "--rm",
            .. limits ?? [],
            "--add-host",
            "host.docker.internal:host-gateway",
            .. (container ?? CreateContainerIdentity(request)).RunArguments,
            "-v",
            $"{Path.GetFullPath(request.WorkspacePath)}:/workspace",
            "-v",
            $"{Path.GetFullPath(request.ArtifactPath)}:/attempt"
        ];

        foreach (var (name, value) in BuildContainerEnvironment(request))
        {
            args.Add("-e");
            args.Add($"{name}={value}");
        }

        args.Add(imageName);

        return args;
    }

    /// <summary>
    /// Killing the <c>docker run</c> client does not stop its container: it keeps editing
    /// <c>/workspace</c> and holding files under <c>/attempt</c> while TestMap rolls back and starts
    /// the next attempt. Kill it and wait until <c>--rm</c> has removed it.
    /// </summary>
    private async Task<string> StopContainerAsync(string containerName)
    {
        await _runProcess(
            "docker",
            BuildDockerPrefix(["kill", containerName]),
            null,
            ContainerCommandTimeout,
            CancellationToken.None);

        var waited = Stopwatch.StartNew();
        while (waited.Elapsed < _removalTimeout)
        {
            var inspection = await _runProcess(
                "docker",
                BuildDockerPrefix(["container", "inspect", containerName]),
                null,
                ContainerCommandTimeout,
                CancellationToken.None);
            if (inspection.ExitCode != 0)
                return $"[testmap] Killed container '{containerName}' after the tool timed out.";

            await Task.Delay(_removalPollInterval);
        }

        var removal = await _runProcess(
            "docker",
            BuildDockerPrefix(["rm", "-f", containerName]),
            null,
            ContainerCommandTimeout,
            CancellationToken.None);
        return removal.ExitCode == 0
            ? $"[testmap] Force-removed container '{containerName}' after the tool timed out."
            : $"[testmap] Container '{containerName}' could not be removed after the tool timed out: " +
              TrimForMessage(removal.StdErr, removal.StdOut);
    }

    private IReadOnlyList<string> BuildDockerPrefix(IReadOnlyList<string> args)
    {
        if (string.IsNullOrWhiteSpace(_runtimeConfig.Docker.DefaultContext))
            return args;

        return ["--context", _runtimeConfig.Docker.DefaultContext, .. args];
    }

    /// <summary>
    /// Builds the container environment from TestMap's normalized provider tuple and tool-specific
    /// non-secret overrides.
    /// </summary>
    public static Dictionary<string, string> BuildContainerEnvironment(ToolRunRequest request)
    {
        var env = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var item in request.ResolvedEnvironment)
            env[item.Key] = item.Value;

        ApplyProviderApiKeyAliases(env);
        ApplyToolProviderEnvironment(request.ToolConfig, env);

        if (env.TryGetValue("TESTMAP_LLM_BASE_URL", out var baseUrl) &&
            !env.ContainsKey("OPENAI_BASE_URL"))
            env["OPENAI_BASE_URL"] = baseUrl;

        foreach (var item in request.ToolConfig.Environment)
            env[item.Key] = item.Value;

        return env;
    }

    private static void ApplyProviderApiKeyAliases(Dictionary<string, string> env)
    {
        if (!env.TryGetValue("TESTMAP_LLM_API_KEY", out var apiKey) || string.IsNullOrEmpty(apiKey))
            return;

        var provider = ResolveProviderId(env);
        switch (provider)
        {
            case "anthropic":
                AddIfMissing(env, "ANTHROPIC_API_KEY", apiKey);
                break;
            case "google-gemini":
            case "google-cloud":
            case "gemini":
                AddIfMissing(env, "GEMINI_API_KEY", apiKey);
                AddIfMissing(env, "GOOGLE_API_KEY", apiKey);
                break;
            default:
                AddIfMissing(env, "OPENAI_API_KEY", apiKey);
                break;
        }
    }

    private static void ApplyToolProviderEnvironment(
        ExperimentToolConfig tool,
        Dictionary<string, string> env)
    {
        // Branch on the family, not the id: copilot-openai and copilot-custom are distinct
        // entries running the same tool, and both need the copilot provider plumbing.
        var toolFamily = tool.Family;
        var provider = ResolveProviderId(env);
        var rawModel = env.TryGetValue("TESTMAP_LLM_MODEL", out var model) ? model : string.Empty;
        var providerModel = NormalizeProviderModel(provider, rawModel);

        if (toolFamily.Equals("openhands", StringComparison.OrdinalIgnoreCase))
        {
            AddIfMissing(env, "LLM_MODEL", providerModel);
            if (env.TryGetValue("TESTMAP_LLM_API_KEY", out var apiKey))
                AddIfMissing(env, "LLM_API_KEY", apiKey);
            if (env.TryGetValue("TESTMAP_LLM_BASE_URL", out var baseUrl))
                AddIfMissing(env, "LLM_BASE_URL", baseUrl);
            return;
        }

        if (toolFamily.Equals("claude", StringComparison.OrdinalIgnoreCase))
        {
            AddIfMissing(env, "CLAUDE_MODEL", rawModel);
            return;
        }

        if (toolFamily.Equals("codex", StringComparison.OrdinalIgnoreCase))
        {
            AddIfMissing(env, "CODEX_MODEL", rawModel);
            return;
        }

        if (toolFamily.Equals("copilot", StringComparison.OrdinalIgnoreCase))
        {
            // Copilot CLI takes bare model ids (gpt-5.2, claude-sonnet-4.6). The runner turns this
            // into an explicit --model flag so an attempt is pinned to the configured model instead
            // of whatever server-side default Copilot happens to serve that day.
            AddIfMissing(env, "COPILOT_MODEL", rawModel);

            // Bring-your-own-key. A resolved endpoint switches Copilot off GitHub-hosted models and
            // onto the configured provider, the same way MINI_API_BASE does for mini-swe-agent.
            // The key stays optional so unauthenticated local servers (Ollama, vLLM) still work.
            if (env.TryGetValue("TESTMAP_LLM_BASE_URL", out var copilotBaseUrl) &&
                !string.IsNullOrWhiteSpace(copilotBaseUrl))
            {
                AddIfMissing(env, "COPILOT_PROVIDER_BASE_URL", copilotBaseUrl);
                AddIfMissing(env, "COPILOT_PROVIDER_TYPE", ResolveCopilotProviderType(provider));
                if (env.TryGetValue("TESTMAP_LLM_API_KEY", out var copilotApiKey))
                    AddIfMissing(env, "COPILOT_PROVIDER_API_KEY", copilotApiKey);
            }

            return;
        }

        if (toolFamily.Equals("aider", StringComparison.OrdinalIgnoreCase))
        {
            AddIfMissing(env, "AIDER_MODEL", providerModel);
            return;
        }

        if (toolFamily.Equals("mini-swe-agent", StringComparison.OrdinalIgnoreCase))
        {
            AddIfMissing(env, "MINI_MODEL", providerModel);
            AddIfMissing(env, "MINI_PROVIDER", provider);
            if (env.TryGetValue("TESTMAP_LLM_BASE_URL", out var baseUrl))
                AddIfMissing(env, "MINI_API_BASE", baseUrl);
            return;
        }

        if (toolFamily.Equals("gemini", StringComparison.OrdinalIgnoreCase))
            AddIfMissing(env, "GEMINI_MODEL", rawModel);
    }

    private static string ResolveProviderId(IReadOnlyDictionary<string, string> env)
    {
        return env.TryGetValue("TESTMAP_LLM_PROVIDER", out var provider)
            ? provider.Trim().ToLowerInvariant()
            : string.Empty;
    }

    /// <summary>
    /// Maps a TestMap provider id onto the three provider types Copilot CLI accepts. Azure is not a
    /// TestMap provider; reach it by setting COPILOT_PROVIDER_TYPE in the tool's Environment block.
    /// </summary>
    private static string ResolveCopilotProviderType(string provider)
    {
        return provider switch
        {
            "anthropic" => "anthropic",
            // OpenAI, custom OpenAI-compatible gateways, Ollama and vLLM all speak the
            // Chat Completions API, which is Copilot's default provider type.
            _ => "openai"
        };
    }

    private static string NormalizeProviderModel(string provider, string model)
    {
        if (string.IsNullOrWhiteSpace(model))
            return model;

        return provider switch
        {
            "anthropic" => EnsureProviderPrefix(model, "anthropic"),
            "google-gemini" or "google-cloud" or "gemini" => EnsureProviderPrefix(model, "gemini"),
            "ollama" => EnsureProviderPrefix(model, "ollama"),
            "amazon" => EnsureProviderPrefix(model, "bedrock"),
            _ => EnsureProviderPrefix(model, "openai")
        };
    }

    private static string EnsureProviderPrefix(string model, string providerPrefix)
    {
        return model.StartsWith($"{providerPrefix}/", StringComparison.OrdinalIgnoreCase)
            ? model
            : $"{providerPrefix}/{model}";
    }

    private static void AddIfMissing(Dictionary<string, string> env, string key, string value)
    {
        if (!string.IsNullOrEmpty(value) && !env.ContainsKey(key))
            env[key] = value;
    }

    /// <summary>
    /// Attempt ids come from each repository's own database, so repositories running in parallel
    /// reuse them; the random suffix keeps two live containers from claiming the same name, which
    /// Docker rejects with exit code 125 before the tool ever starts.
    /// </summary>
    internal static DockerContainerIdentity CreateContainerIdentity(ToolRunRequest request)
    {
        var attemptId = request.Attempt.Id == 0 ? "attempt" : request.Attempt.Id.ToString();
        return DockerNames.ForAgentRun(request.ToolConfig.Id, attemptId, request.WorkspacePath);
    }

    private static async Task<ProcessExecutionResult> RunProcessAsync(
        string fileName,
        IReadOnlyList<string> arguments,
        string? workingDirectory,
        TimeSpan timeout,
        CancellationToken cancellationToken)
    {
        var stopwatch = Stopwatch.StartNew();
        using var process = new Process
        {
            StartInfo = new ProcessStartInfo
            {
                FileName = fileName,
                WorkingDirectory = string.IsNullOrWhiteSpace(workingDirectory)
                    ? Environment.CurrentDirectory
                    : workingDirectory,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false
            },
            EnableRaisingEvents = true
        };

        foreach (var argument in arguments)
            process.StartInfo.ArgumentList.Add(argument);

        var stdout = new StringBuilder();
        var stderr = new StringBuilder();
        process.OutputDataReceived += (_, e) =>
        {
            if (e.Data != null) stdout.AppendLine(e.Data);
        };
        process.ErrorDataReceived += (_, e) =>
        {
            if (e.Data != null) stderr.AppendLine(e.Data);
        };

        process.Start();
        process.BeginOutputReadLine();
        process.BeginErrorReadLine();

        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutCts.CancelAfter(timeout);

        var timedOut = false;
        try
        {
            await process.WaitForExitAsync(timeoutCts.Token);
            await process.WaitForExitAsync(CancellationToken.None);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            timedOut = true;
            TryKill(process);
            await process.WaitForExitAsync(CancellationToken.None);
        }

        stopwatch.Stop();
        return new ProcessExecutionResult(
            timedOut ? 124 : process.ExitCode,
            stdout.ToString(),
            stderr.ToString(),
            stopwatch.Elapsed,
            timedOut);
    }

    private static void TryKill(Process process)
    {
        try
        {
            if (!process.HasExited) process.Kill(entireProcessTree: true);
        }
        catch
        {
            // Best-effort cleanup after timeout.
        }
    }

    private static string TrimForMessage(params string[] values)
    {
        var value = string.Join(" ", values.Where(x => !string.IsNullOrWhiteSpace(x))).Trim();
        return value.Length <= 500 ? value : value[..500];
    }

    internal sealed record ProcessExecutionResult(
        int ExitCode,
        string StdOut,
        string StdErr,
        TimeSpan Elapsed,
        bool TimedOut);
}
