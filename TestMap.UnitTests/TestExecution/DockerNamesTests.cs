using System.Text.Json;
using TestMap.Services.TestExecution;

namespace TestMap.UnitTests.TestExecution;

/// <summary>
/// Version 4 is installed beside a running version 3, so nothing it creates or removes may be
/// something version 3 uses.
/// </summary>
public sealed class DockerNamesTests
{
    private static readonly string Workspace = Path.Combine(Path.GetTempPath(), "testmap", "gridify");

    [Fact]
    [Trait("Category", "Unit")]
    public void ForValidationRun_NamesTheVersionTheRepositoryAndTheRun()
    {
        var container = DockerNames.ForValidationRun("Gridify", "baseline_12ab", Workspace);

        Assert.Equal("testmap4-gridify-baseline_12ab", container.Name);
        Assert.Contains("testmap.version=4", container.Labels);
        Assert.Contains("testmap.role=validation", container.Labels);
    }

    [Fact]
    [Trait("Category", "Unit")]
    public void ForValidationRun_ReplacesCharactersDockerRefusesInAName()
    {
        var container = DockerNames.ForValidationRun("Ünicode repo", "run_1", Workspace);

        Assert.Matches("^[a-zA-Z0-9][a-zA-Z0-9_.-]+$", container.Name);
    }

    /// <summary>
    /// Leftovers are found by workspace, so a second repository with the same name, or a second run
    /// elsewhere, keeps its container.
    /// </summary>
    [Fact]
    [Trait("Category", "Unit")]
    public void CreateListArguments_FindsLeftoversOfTheSameWorkspaceOnly()
    {
        var interrupted = DockerNames.ForValidationRun("gridify", "attempt_1", Workspace);
        var next = DockerNames.ForValidationRun("gridify", "attempt_2", Workspace + Path.DirectorySeparatorChar);
        var elsewhere = DockerNames.ForValidationRun("gridify", "attempt_3", Workspace + "-fork");

        Assert.Equal(interrupted.Labels, next.Labels);
        Assert.NotEqual(interrupted.Labels, elsewhere.Labels);

        var arguments = DockerNames.CreateListArguments("desktop-linux", next);
        Assert.StartsWith("--context desktop-linux ps --all --quiet ", arguments);
        Assert.All(interrupted.Labels, label => Assert.Contains($"--filter label={label}", arguments));
        Assert.DoesNotContain("name=", arguments);
    }

    [Fact]
    [Trait("Category", "Unit")]
    public void ForAgentRun_IsNotAmongTheLeftoversOfAValidationRun()
    {
        var agent = DockerNames.ForAgentRun("aider", "4", Workspace);
        var validation = DockerNames.ForValidationRun("gridify", "attempt_1", Workspace);

        Assert.StartsWith("testmap4-aider-4-", agent.Name);
        Assert.Contains("testmap.version=4", agent.Labels);
        Assert.NotEqual(validation.Labels, agent.Labels);
    }

    [Fact]
    [Trait("Category", "Unit")]
    public void RunArguments_NameAndLabelTheContainer()
    {
        var container = new DockerContainerIdentity("testmap4-sample", ["testmap.version=4", "testmap.role=agent"]);

        Assert.Equal(
            ["--name", "testmap4-sample", "--label", "testmap.version=4", "--label", "testmap.role=agent"],
            container.RunArguments);
    }

    /// <summary>
    /// A config that still names an image of version 3 would run on it without a word. Fixes from
    /// dev bring such configs along, so every one in the repository is checked.
    /// </summary>
    [Fact]
    [Trait("Category", "Unit")]
    public void EveryConfigInTheRepository_NamesImagesOfThisVersion()
    {
        var configs = Directory.GetFiles(Path.Combine(FindApplicationRoot(), "Config"), "*.json");
        Assert.NotEmpty(configs);

        foreach (var config in configs)
        {
            using var document = JsonDocument.Parse(
                File.ReadAllText(config),
                new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });
            if (!document.RootElement.TryGetProperty("RuntimeConfig", out var runtime) ||
                !runtime.TryGetProperty("Docker", out var docker) ||
                !docker.TryGetProperty("Images", out var images))
                continue;

            Assert.All(ReadStrings(images), image =>
                Assert.True(image.StartsWith("testmap4/", StringComparison.Ordinal), $"{Path.GetFileName(config)}: {image}"));
        }
    }

    [Fact]
    [Trait("Category", "Unit")]
    public void EveryAgentToolDockerfile_BuildsOnTheBaseImageOfThisVersion()
    {
        var agentTools = Path.Combine(FindApplicationRoot(), "Docker", "agentic-tools");
        var dockerfiles = Directory.GetFiles(agentTools, "Dockerfile", SearchOption.AllDirectories)
            .Where(path => Path.GetFileName(Path.GetDirectoryName(path)) is not ("testmap-dotnet-agent-base" or "agents"))
            .ToList();

        Assert.NotEmpty(dockerfiles);
        Assert.All(dockerfiles, path =>
            Assert.StartsWith("FROM testmap4/dotnet-agent-base:0.1", File.ReadAllText(path)));
    }

    private static IEnumerable<string> ReadStrings(JsonElement element)
    {
        return element.ValueKind switch
        {
            JsonValueKind.String => [element.GetString()!],
            JsonValueKind.Object => element.EnumerateObject().SelectMany(property => ReadStrings(property.Value)),
            _ => []
        };
    }

    private static string FindApplicationRoot()
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory != null; directory = directory.Parent)
        {
            var candidate = Path.Combine(directory.FullName, "TestMap");
            if (File.Exists(Path.Combine(candidate, "TestMap.csproj"))) return candidate;
        }

        throw new DirectoryNotFoundException("Could not locate the TestMap project directory.");
    }
}
