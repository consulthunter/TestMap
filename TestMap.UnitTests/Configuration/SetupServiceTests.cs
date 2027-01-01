using TestMap.Services.Configuration;

namespace TestMap.UnitTests.Configuration;

public sealed class SetupServiceTests : IDisposable
{
    private readonly List<string> _directoriesToDelete = [];

    [Fact]
    [Trait("Category", "Unit")]
    public void BuildAllImages_WithValidationAndAgenticToolDockerfiles_BuildsExpectedImageTags()
    {
        var basePath = CreateTemporaryDirectory();
        CreateDockerfile(basePath, "Docker", "validation", "linux", "Dockerfile");
        CreateDockerfile(basePath, "Docker", "validation", "windows", "Dockerfile");
        CreateDockerfile(basePath, "Docker", "agentic-tools", "testmap-dotnet-agent-base", "Dockerfile");
        CreateDockerfile(basePath, "Docker", "agentic-tools", "agents", "Dockerfile");
        CreateDockerfile(basePath, "Docker", "agentic-tools", "aider", "Dockerfile");
        CreateFile(basePath, "Docker", "agentic-tools", "aider", "run-aider.sh");
        CreateDockerfile(basePath, "Docker", "agentic-tools", "openhands", "Dockerfile");
        CreateFile(basePath, "Docker", "agentic-tools", "openhands", "run-openhands.sh");
        CreateDockerfile(basePath, "Docker", "agentic-tools", "common", "Dockerfile");

        var executor = new FakeSetupProcessExecutor();
        var output = new StringWriter();
        var service = new SetupService(basePath, output, new StringWriter(), executor);

        service.BuildAllImages();

        Assert.Contains(executor.Commands, x =>
            x.Arguments.Contains("-t testmap4/validation-sdk-all:latest", StringComparison.Ordinal) &&
            x.Arguments.Contains(Path.Combine("Docker", "validation"), StringComparison.Ordinal));
        Assert.Contains(executor.Commands, x =>
            x.Arguments.Contains("-t testmap4/dotnet-agent-base:0.1", StringComparison.Ordinal) &&
            x.Arguments.Contains(Path.Combine("Docker", "agentic-tools"), StringComparison.Ordinal));
        Assert.Contains(executor.Commands, x =>
            x.Arguments.Contains("-t testmap4/agent-aider:latest", StringComparison.Ordinal));
        Assert.Contains(executor.Commands, x =>
            x.Arguments.Contains("-t testmap4/agent-openhands:latest", StringComparison.Ordinal));
        Assert.Contains(executor.Commands, x =>
            x.Arguments.Contains("-t testmap4/agents:latest", StringComparison.Ordinal));
        Assert.DoesNotContain(executor.Commands, x =>
            x.Arguments.Contains("-t testmap4/agent-agents:latest", StringComparison.Ordinal));
        Assert.DoesNotContain(executor.Commands, x =>
            x.Arguments.Contains("-t testmap4/agent-common:latest", StringComparison.Ordinal));
    }

    /// <summary>
    /// An image without the label would be missed when this version's images are cleaned up, and a
    /// name without the version would replace the image that version 3 is using.
    /// </summary>
    [Fact]
    [Trait("Category", "Unit")]
    public void BuildAllImages_NamesAndLabelsEveryImageForThisVersion()
    {
        var basePath = CreateTemporaryDirectory();
        CreateDockerfile(basePath, "Docker", "validation", "linux", "Dockerfile");
        CreateDockerfile(basePath, "Docker", "agentic-tools", "testmap-dotnet-agent-base", "Dockerfile");
        CreateDockerfile(basePath, "Docker", "agentic-tools", "agents", "Dockerfile");
        CreateDockerfile(basePath, "Docker", "agentic-tools", "aider", "Dockerfile");
        CreateFile(basePath, "Docker", "agentic-tools", "aider", "run-aider.sh");
        var executor = new FakeSetupProcessExecutor();

        new SetupService(basePath, new StringWriter(), new StringWriter(), executor).BuildAllImages();

        var builds = executor.Commands.Where(x => x.Arguments.Contains(" build ", StringComparison.Ordinal)).ToList();
        Assert.True(builds.Count >= 3);
        Assert.All(builds, x =>
        {
            Assert.Contains(" --label testmap.version=4 ", x.Arguments, StringComparison.Ordinal);
            Assert.Contains(" -t testmap4/", x.Arguments, StringComparison.Ordinal);
        });
    }

    [Theory]
    [Trait("Category", "Unit")]
    [InlineData("linux", "3f2a9c1b77de\n", true)]
    [InlineData("linux", "", false)]
    [InlineData("windows", "3f2a9c1b77de\n", false)]
    public void SwitchingEngineWouldCutOffLinuxContainers_OnlyWhenTheyRunAndASwitchIsNeeded(
        string activeEngine,
        string runningContainers,
        bool expected)
    {
        var executor = new FakeSetupProcessExecutor
        {
            ActiveEngine = activeEngine,
            RunningContainers = runningContainers
        };
        var service = new SetupService(CreateTemporaryDirectory(), new StringWriter(), new StringWriter(), executor);

        Assert.Equal(expected, service.SwitchingEngineWouldCutOffLinuxContainers());
    }

    [Fact]
    [Trait("Category", "Unit")]
    public void BuildAllImages_WithAgentToolMissingRunner_Throws()
    {
        var basePath = CreateTemporaryDirectory();
        CreateDockerfile(basePath, "Docker", "validation", "linux", "Dockerfile");
        CreateDockerfile(basePath, "Docker", "agentic-tools", "testmap-dotnet-agent-base", "Dockerfile");
        CreateDockerfile(basePath, "Docker", "agentic-tools", "agents", "Dockerfile");
        CreateDockerfile(basePath, "Docker", "agentic-tools", "aider", "Dockerfile");

        var service = new SetupService(basePath, new StringWriter(), new StringWriter(), new FakeSetupProcessExecutor());

        var exception = Assert.Throws<InvalidOperationException>(() => service.BuildAllImages());

        Assert.Contains("must provide a runner script", exception.Message, StringComparison.Ordinal);
    }

    public void Dispose()
    {
        foreach (var directory in Enumerable.Reverse(_directoriesToDelete))
        {
            if (Directory.Exists(directory))
            {
                Directory.Delete(directory, true);
            }
        }
    }

    private string CreateTemporaryDirectory()
    {
        var path = Path.Combine(Path.GetTempPath(), "TestMap.UnitTests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(path);
        _directoriesToDelete.Add(path);
        return path;
    }

    private static void CreateDockerfile(string basePath, params string[] pathParts)
    {
        CreateFile(basePath, pathParts);
    }

    private static void CreateFile(string basePath, params string[] pathParts)
    {
        var path = Path.Combine(new[] { basePath }.Concat(pathParts).ToArray());
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, "FROM scratch");
    }

    private sealed class FakeSetupProcessExecutor : ISetupProcessExecutor
    {
        public List<CommandCall> Commands { get; } = [];
        public string ActiveEngine { get; init; } = "windows";
        public string RunningContainers { get; init; } = string.Empty;

        public SetupProcessExecutionResult Run(string fileName, string arguments, bool throwOnFailure)
        {
            Commands.Add(new CommandCall(fileName, arguments));

            if (fileName == "docker" && arguments == "context ls")
            {
                return new SetupProcessExecutionResult(
                    0,
                    "desktop-linux *\ndesktop-windows\n",
                    string.Empty);
            }

            if (fileName == "docker" &&
                arguments.Contains("--context desktop-linux info", StringComparison.Ordinal))
            {
                return new SetupProcessExecutionResult(0, "linux", string.Empty);
            }

            if (fileName == "docker" &&
                arguments.Contains("--context desktop-windows info", StringComparison.Ordinal))
            {
                return new SetupProcessExecutionResult(0, ActiveEngine, string.Empty);
            }

            if (fileName == "docker" && arguments == "--context desktop-linux ps --quiet")
            {
                return new SetupProcessExecutionResult(0, RunningContainers, string.Empty);
            }

            return new SetupProcessExecutionResult(0, string.Empty, string.Empty);
        }

        public void Start(string fileName, string arguments, bool useShellExecute)
        {
            Commands.Add(new CommandCall(fileName, arguments));
        }
    }

    private sealed record CommandCall(string FileName, string Arguments);
}
