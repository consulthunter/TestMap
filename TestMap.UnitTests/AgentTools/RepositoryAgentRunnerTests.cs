using System.Formats.Tar;
using System.Text;
using TestMap.App;
using TestMap.Models;
using TestMap.Models.AgentTools;
using TestMap.Models.Configuration;
using TestMap.Models.Configuration.Experiment;
using TestMap.Models.Configuration.Runtime;
using TestMap.Services.AgentTools;
using TestMap.Services.TestExecution;
using TestMap.Services.TestExecution.Images;
using TestMap.Services.TestExecution.Machine;
using TestMap.UnitTests.TestExecution.Images;

namespace TestMap.UnitTests.AgentTools;

/// <summary>What Docker is told when an agent runs in the repository's own image.</summary>
public sealed class RepositoryAgentRunnerTests : IDisposable
{
    private const string Key = "sk-secret";

    private readonly TemporaryGitRepository _repository = new();
    private readonly string _attempt = Directory.CreateTempSubdirectory("testmap-attempt-").FullName;
    private readonly ScriptedDocker _docker = new();
    private readonly DockerToolRunner _runner;

    public RepositoryAgentRunnerTests()
    {
        _repository.Write("a.cs", "1");
        _repository.Commit("a.cs");
        _repository.Write(".testmap/prompt.md", "task");
        File.WriteAllText(Path.Combine(_attempt, "prompt.md"), "task");
        File.WriteAllText(Path.Combine(_attempt, "results.log"), "of another attempt");

        var context = new ProjectContext(new ProjectModel(config: new TestMapConfig()));
        var machine = new MachineService(context, _docker, new MachineGate());
        _runner = new DockerToolRunner(
            new RuntimeConfig
            {
                Docker = new DockerConfig
                {
                    DefaultContext = "here",
                    Images = new DockerImageRegistry { AgentTools = { ["claude"] = "testmap4/agents:latest", ["aider"] = "testmap4/agent-aider:latest" } }
                }
            },
            async (_, arguments, _, _, _) =>
            {
                var result = await _docker.RunDockerAsync(arguments);
                return new DockerToolRunner.ProcessExecutionResult(result.ExitCode, result.StdOut, result.StdErr, TimeSpan.Zero, false);
            },
            TimeSpan.Zero, TimeSpan.FromSeconds(1), machine, new RepositoryAgentRunner(context, _docker, machine));
    }

    public void Dispose()
    {
        _repository.Dispose();
        Directory.Delete(_attempt, true);
    }

    [Fact]
    [Trait("Category", "Unit")]
    public async Task Agent_GetsTheRepositorysImage_TheToolsReadOnly_AndNoKeyNetworkOrFolder()
    {
        var result = await _runner.RunAsync(Request("claude"), CancellationToken.None);

        Assert.Equal((0, "2.0", 0, null), (result.ExitCode, result.ToolVersion, result.ModelAnswers, result.Usage));
        var network = Assert.Single(_docker.Commands, x => x.StartsWith("network create --internal "));
        var name = network.Split(' ')[^1];
        var agent = Assert.Single(_docker.Commands, x => x.StartsWith("create ") && x.Contains($"--name {name} "));
        Assert.Contains($" --network {name} ", agent);
        Assert.Contains("--mount type=image,source=testmap4/agents:latest,target=/opt/testmap-agents,image-subpath=opt/testmap-agents ", agent);
        Assert.Contains(" sha256:repository sleep infinity", agent);
        Assert.Contains("-e ANTHROPIC_BASE_URL=http://model:8080/", agent);
        Assert.Contains("-e CLAUDE_MODEL=m ", agent);
        Assert.Contains("--cpus ", agent);
        var relay = Assert.Single(_docker.Commands, x => x.StartsWith("create ") && x.Contains($"--name {name}-model "));
        Assert.Contains(" --network bridge ", relay);
        Assert.Matches(@" sha256:repository python3 /relay\.py 8080 host\.docker\.internal \d+$", relay);
        Assert.All(_docker.Commands, x =>
        {
            Assert.DoesNotContain(Key, x);
            Assert.DoesNotContain(" -v ", x);
            Assert.DoesNotContain("type=bind", x);
        });
        Assert.Equal([$"rm -f {name} {name}-model", $"network rm {name}"], _docker.Commands.TakeLast(2));
    }

    [Fact]
    [Trait("Category", "Unit")]
    public async Task Agent_GetsTheTaskAndTheHistory_AndItsFilesComeBack()
    {
        await _runner.RunAsync(Request("claude"), CancellationToken.None);

        Assert.Contains("/ attempt/prompt.md", _docker.CopiedIn);
        Assert.Contains("/ app/project/.testmap/prompt.md", _docker.CopiedIn);
        Assert.Contains("/app/project .git/HEAD", _docker.CopiedIn);
        Assert.Contains("/ relay.py", _docker.CopiedIn);
        Assert.DoesNotContain(_docker.CopiedIn, x => x.Contains("results.log"));
        // A history that is in the image goes before the new one comes.
        var commands = _docker.Commands;
        Assert.True(commands.FindIndex(x => x.EndsWith("rm -rf /app/project/.git")) < commands.FindLastIndex(x => x.EndsWith(":/app/project")));
        Assert.Equal("done", await File.ReadAllTextAsync(Path.Combine(_attempt, "logs", "claude.stdout.log")));
        Assert.Equal("of another attempt", await File.ReadAllTextAsync(Path.Combine(_attempt, "results.log")));
    }

    [Fact]
    [Trait("Category", "Unit")]
    public async Task AgentThatRunsOutOfTime_IsStopped_AndItsFilesComeBackToo()
    {
        _docker.NeverEnds = true;

        var result = await _runner.RunAsync(Request("claude", 1), CancellationToken.None);

        Assert.Equal((124, true), (result.ExitCode, result.TimedOut));
        Assert.Contains(_docker.Commands, x => x.StartsWith("kill "));
        Assert.True(File.Exists(Path.Combine(_attempt, "logs", "claude.stdout.log")));
        Assert.StartsWith("network rm ", _docker.Commands[^1]);
    }

    /// <summary>Otherwise every agent would seem to fail by itself.</summary>
    [Fact]
    [Trait("Category", "Unit")]
    public async Task ModelThatCantBeReached_StopsTheAttemptBeforeTheAgentRuns()
    {
        _docker.ReachesModel = false;

        var problem = await Assert.ThrowsAsync<InvalidOperationException>(() => _runner.RunAsync(Request("claude"), CancellationToken.None));

        Assert.Contains("firewall", problem.Message);
        Assert.DoesNotContain(_docker.Commands, x => x.Contains("claude.sh"));
        Assert.StartsWith("network rm ", _docker.Commands[^1]);
    }

    [Fact]
    [Trait("Category", "Unit")]
    public async Task RepositoryWithoutAnImage_AndAProviderThatIsNotPassedOn_AreRefused()
    {
        var noImage = await Assert.ThrowsAsync<InvalidOperationException>(
            () => _runner.RunAsync(Request("claude", image: null), CancellationToken.None));
        var provider = await Assert.ThrowsAsync<InvalidOperationException>(
            () => _runner.RunAsync(Request("claude", provider: "amazon"), CancellationToken.None));

        Assert.Contains("this repository has none", noImage.Message);
        Assert.Contains("'amazon'", provider.Message);
        Assert.DoesNotContain(_docker.Commands, x => x.StartsWith("create "));
    }

    [Theory]
    [Trait("Category", "Unit")]
    [InlineData("claude", true, true)]
    [InlineData("claude", false, false)]
    [InlineData("aider", false, true)]
    public async Task Agent_IsAvailable_WhenDockerCanLendItsImage(string tool, bool hasContainerdStore, bool expected)
    {
        _docker.HasContainerdStore = hasContainerdStore;

        var available = await _runner.CheckAvailabilityAsync(Request(tool).ToolConfig, CancellationToken.None);

        Assert.Equal((expected, expected), (available.IsAvailable, available.UnavailableReason == null));
    }

    /// <summary>It isn't in the image with the agents, so it runs as before: in its own image, in the checkout.</summary>
    [Fact]
    [Trait("Category", "Unit")]
    public async Task AnotherAgent_StillHasAnImageOfItsOwn()
    {
        await _runner.RunAsync(Request("aider"), CancellationToken.None);

        var run = Assert.Single(_docker.Commands, x => x.StartsWith("run "));
        Assert.Contains($"-v {Path.GetFullPath(_repository.Directory)}:/workspace ", run);
        Assert.EndsWith(" testmap4/agent-aider:latest", run);
        Assert.DoesNotContain(_docker.Commands, x => x.StartsWith("create "));
        Assert.Equal("/workspace", await _runner.FindWorkspaceFolderAsync(Request("aider").ToolConfig, CancellationToken.None));
        Assert.Equal("/app/project", await _runner.FindWorkspaceFolderAsync(Request("claude").ToolConfig, CancellationToken.None));
    }

    private ToolRunRequest Request(string tool, int seconds = 60, string? image = "sha256:repository", string provider = "anthropic")
    {
        return new ToolRunRequest
        {
            Attempt = new ToolAttempt { Id = 7, TimeoutSeconds = seconds },
            ToolConfig = new ExperimentToolConfig { Id = $"{tool}-small", ImageKey = tool },
            WorkspacePath = _repository.Directory,
            ArtifactPath = _attempt,
            ResolvedEnvironment = new Dictionary<string, string>
            {
                ["TESTMAP_LLM_PROVIDER"] = provider, ["TESTMAP_LLM_MODEL"] = "m",
                // The other agents still get it. That one is not in these tests.
                ["TESTMAP_LLM_API_KEY"] = tool == "aider" ? "x" : Key
            },
            RepositoryImage = image == null ? null : new AgentImage("here", image)
        };
    }

    private sealed class ScriptedDocker : IDockerCli
    {
        private readonly TaskCompletionSource _killed = new();

        public bool NeverEnds { get; set; }
        public bool ReachesModel { get; set; } = true;
        public bool HasContainerdStore { get; set; } = true;
        public List<string> Commands { get; } = [];
        public List<string> CopiedIn { get; } = [];

        public Task EnsureDockerContextReadyAsync(string context)
        {
            return Task.CompletedTask;
        }

        public async Task<ProcessExecutionResult> RunDockerAsync(
            IReadOnlyList<string> arguments, Stream? output = null, Stream? input = null)
        {
            Assert.Equal(["--context", "here"], arguments.Take(2));
            var command = string.Join(" ", arguments.Skip(2));
            Commands.Add(command);
            switch (arguments[2])
            {
                case "info" when command.Contains("DriverStatus"):
                    return Result(HasContainerdStore ? """[["driver-type","io.containerd.snapshotter.v1"]]""" : """[["Backing Filesystem","extfs"]]""");
                case "info":
                    return Result("4 16000000000");
                case "image":
                    return Result(arguments[^1].EndsWith("agents:latest") ? "claude codex mini-swe-agent\n" : "<no value>\n");
                case "kill":
                    _killed.SetResult();
                    return Result();
                case "exec" when arguments[4] == "python3" && !ReachesModel:
                    return new ProcessExecutionResult(1, "", "timed out");
                case "exec" when command.EndsWith("/run/claude.sh") && NeverEnds:
                    await _killed.Task;
                    return new ProcessExecutionResult(137, "", "");
                case "cp" when input != null:
                    using (var reader = new TarReader(input, true))
                        while (await reader.GetNextEntryAsync() is { } entry)
                            CopiedIn.Add($"{arguments[4].Split(':')[1]} {entry.Name}");
                    return Result();
                case "cp":
                    await using (var writer = new TarWriter(output!, TarEntryFormat.Gnu, true))
                        foreach (var (name, text) in new[] { ("claude-version.txt", "2.0\n"), ("logs/claude.stdout.log", "done") })
                            await writer.WriteEntryAsync(new GnuTarEntry(TarEntryType.RegularFile, "attempt/" + name)
                            {
                                DataStream = new MemoryStream(Encoding.UTF8.GetBytes(text))
                            });
                    return Result();
                default:
                    return Result();
            }
        }

        private static ProcessExecutionResult Result(string output = "")
        {
            return new ProcessExecutionResult(0, output, "");
        }
    }
}
