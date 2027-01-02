using TestMap.Generation.Agents;
using System.Text.RegularExpressions;
using TestMap.Services.TestExecution.Images;

namespace TestMap.UnitTests.AgentTools;

public sealed class AgentToolDockerfileNonRootTests
{
    [Fact]
    [Trait("Category", "Unit")]
    public void BaseDockerfile_DefinesSharedNonRootAgentUser()
    {
        var dockerRoot = ResolveAgentToolsRoot();
        var dockerfile = File.ReadAllText(Path.Combine(dockerRoot, "testmap-dotnet-agent-base", "Dockerfile"));

        Assert.Contains("useradd", dockerfile);
        Assert.Contains("testmap-agent", dockerfile);
        Assert.Contains("ENV HOME=/home/testmap-agent", dockerfile);
    }

    [Theory]
    [Trait("Category", "Unit")]
    [InlineData("aider")]
    [InlineData("copilot")]
    [InlineData("gemini")]
    [InlineData("openhands")]
    public void ToolDockerfile_RunsEntrypointAsNonRootAgentUser(string toolName)
    {
        var dockerRoot = ResolveAgentToolsRoot();
        var dockerfile = File.ReadAllText(Path.Combine(dockerRoot, toolName, "Dockerfile"));

        Assert.Contains("USER testmap-agent", dockerfile);
    }

    [Fact]
    [Trait("Category", "Unit")]
    public void RunnerLibrary_CapturesUntrackedFilesInChangedFileListAndPatch()
    {
        var dockerRoot = ResolveAgentToolsRoot();
        var runner = File.ReadAllText(Path.Combine(dockerRoot, "common", "agent-runner-lib.sh"));

        Assert.Contains("ls-files --others --exclude-standard", runner);
        Assert.Contains("changed-files.txt", runner);
        Assert.Contains("diff --binary --no-index -- /dev/null", runner);
    }

    /// <summary>
    /// The runner library excludes scaffolding from patch.diff and changed-files.txt via git
    /// pathspecs. That list must match AgentToolChangedPathFilter, or the patch and the changed
    /// file list disagree about what the agent actually did.
    /// </summary>
    [Fact]
    [Trait("Category", "Unit")]
    public void RunnerLibrary_ScaffoldingPathspecs_MatchChangedPathFilter()
    {
        var dockerRoot = ResolveAgentToolsRoot();
        var runner = File.ReadAllText(Path.Combine(dockerRoot, "common", "agent-runner-lib.sh"));

        var pathspecRoots = Regex
            .Matches(runner, @"':\(exclude\)(?<root>[^']+)'")
            .Select(x => x.Groups["root"].Value)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        var expected = AgentToolChangedPathFilter.ExcludedRoots
            .Concat(AgentToolChangedPathFilter.ExcludedRootPrefixes.Select(prefix => prefix + "*"))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        Assert.Equal(expected, pathspecRoots);
    }

    /// <summary>
    /// Both the tracked diff and the untracked-file enumeration must apply the exclusions —
    /// scaffolding is untracked in practice, but a leaked pathspec on either side puts it back
    /// into the patch.
    /// </summary>
    [Fact]
    [Trait("Category", "Unit")]
    public void RunnerLibrary_AppliesScaffoldingPathspecsToDiffAndUntrackedListing()
    {
        var dockerRoot = ResolveAgentToolsRoot();
        var runner = File.ReadAllText(Path.Combine(dockerRoot, "common", "agent-runner-lib.sh"));

        Assert.Contains(
            "ls-files --others --exclude-standard -- \"${SCAFFOLDING_PATHSPECS[@]}\"",
            runner);
        Assert.DoesNotContain("ls-files --others --exclude-standard || true", runner);

        // Every whole-tree diff is scoped; the per-file --no-index append is not, by design.
        var treeDiffs = Regex
            .Matches(runner, @"git -C ""\$WORKSPACE"" diff [^\r\n]*")
            .Select(x => x.Value)
            .Where(x => !x.Contains("--no-index"))
            .ToList();

        Assert.NotEmpty(treeDiffs);
        Assert.All(treeDiffs, x => Assert.Contains("SCAFFOLDING_PATHSPECS", x));
    }

    [Fact]
    [Trait("Category", "Unit")]
    public void CopilotRunner_AliasesTestMapTokenToCopilotCliToken()
    {
        var dockerRoot = ResolveAgentToolsRoot();
        var runner = File.ReadAllText(Path.Combine(dockerRoot, "copilot", "run-copilot.sh"));

        Assert.Contains("COPILOT_GITHUB_TOKEN", runner);
        Assert.Contains("GITHUB_COPILOT_TOKEN", runner);
        Assert.Contains("export COPILOT_GITHUB_TOKEN=\"${GITHUB_COPILOT_TOKEN}\"", runner);
        Assert.Contains("COPILOT_GITHUB_TOKEN_SET=", runner);
    }

    [Fact]
    [Trait("Category", "Unit")]
    public void CopilotRunner_EnablesJsonlOutputAndOtelUsageExport()
    {
        var dockerRoot = ResolveAgentToolsRoot();
        var runner = File.ReadAllText(Path.Combine(dockerRoot, "copilot", "run-copilot.sh"));

        Assert.Contains("--output-format json", runner);
        Assert.Contains("--no-color", runner);
        Assert.Contains("COPILOT_OTEL_FILE_EXPORTER_PATH", runner);
        Assert.Contains("/attempt/copilot-otel.jsonl", runner);
        Assert.Contains("/attempt/copilot.events.jsonl", runner);
    }

    [Fact]
    [Trait("Category", "Unit")]
    public void CopilotRunner_PassesConfiguredModelAsFlag()
    {
        var dockerRoot = ResolveAgentToolsRoot();
        var runner = File.ReadAllText(Path.Combine(dockerRoot, "copilot", "run-copilot.sh"));

        Assert.Contains("MODEL_ARGS+=(--model \"${COPILOT_MODEL}\")", runner);
        Assert.Contains("\"${MODEL_ARGS[@]}\"", runner);
        Assert.Contains("COPILOT_MODEL=${COPILOT_MODEL:-}", runner);
    }

    [Fact]
    [Trait("Category", "Unit")]
    public void CopilotRunner_RecordsByokProviderAndRequiresModel()
    {
        var dockerRoot = ResolveAgentToolsRoot();
        var runner = File.ReadAllText(Path.Combine(dockerRoot, "copilot", "run-copilot.sh"));

        Assert.Contains("COPILOT_PROVIDER_BASE_URL=${COPILOT_PROVIDER_BASE_URL:-}", runner);
        Assert.Contains("COPILOT_PROVIDER_TYPE=${COPILOT_PROVIDER_TYPE:-}", runner);
        Assert.Contains("COPILOT_PROVIDER_API_KEY_SET=", runner);
        Assert.Contains("BYOK requires a model", runner);
        // The provider key must never be written to the attempt artifacts in plain text.
        Assert.DoesNotContain("COPILOT_PROVIDER_API_KEY=${COPILOT_PROVIDER_API_KEY", runner);
    }

    [Fact]
    [Trait("Category", "Unit")]
    public void MiniSweAgentRunner_GeneratesCustomEndpointModelConfig()
    {
        var dockerRoot = ResolveAgentToolsRoot();
        var runner = File.ReadAllText(Path.Combine(dockerRoot, "agents", "run", "mini-swe-agent.sh"));

        Assert.Contains("MINI_API_BASE", runner);
        Assert.Contains("MINI_PROVIDER", runner);
        Assert.Contains("--config mini.yaml", runner);
        Assert.Contains("MINI_INCLUDE_DEFAULT_CONFIG", runner);
        Assert.Contains("/attempt/mini-custom-model.yaml", runner);
        Assert.Contains("api_base:", runner);
        Assert.Contains("custom_llm_provider:", runner);
        Assert.Contains("cost_tracking: ignore_errors", runner);
    }

    [Fact]
    [Trait("Category", "Unit")]
    public void OpenHandsRunner_UsesWorkspaceTempDirectoryForAtomicFileEdits()
    {
        var dockerRoot = ResolveAgentToolsRoot();
        var runner = File.ReadAllText(Path.Combine(dockerRoot, "openhands", "run-openhands.sh"));

        Assert.Contains("export TMPDIR=\"${OPENHANDS_TMPDIR:-/workspace/.testmap/tmp}\"", runner);
        Assert.Contains("mkdir -p \"$TMPDIR\"", runner);
        Assert.Contains("TMPDIR=${TMPDIR}", runner);
    }

    /// <summary>TestMap starts an agent by its name, and asks the image which ones it has.</summary>
    [Fact]
    [Trait("Category", "Unit")]
    public void AgentsImage_NamesTheAgentsThatItHasAScriptFor()
    {
        var agents = Path.Combine(ResolveAgentToolsRoot(), "agents");

        var named = Regex.Match(
            File.ReadAllText(Path.Combine(agents, "Dockerfile")), $"LABEL {RepositoryAgentRunner.AgentsLabel}=\"([^\"]+)\"").Groups[1].Value;

        Assert.Equal(
            Directory.GetFiles(Path.Combine(agents, "run"), "*.sh").Select(Path.GetFileNameWithoutExtension).Order(StringComparer.Ordinal),
            named.Split(' ').Order(StringComparer.Ordinal));
    }

    /// <summary>The repository isn't at the same place in its own image as in the other agents' containers.</summary>
    [Fact]
    [Trait("Category", "Unit")]
    public void AgentsInTheRepositorysImage_TakeTheFolderFromTestMap()
    {
        var run = Path.Combine(ResolveAgentToolsRoot(), "agents", "run");

        Assert.All(Directory.GetFiles(run, "*.sh"), path => Assert.DoesNotContain("/workspace", File.ReadAllText(path)));
    }

    /// <summary>
    /// A search of the web runs on the model's server, which has a network when the container has none. It could find the
    /// project's later commits.
    /// </summary>
    [Theory]
    [Trait("Category", "Unit")]
    [InlineData("claude.sh", "--disallowed-tools \"WebSearch,WebFetch\"")]
    [InlineData("codex.sh", "-c web_search=\"disabled\"")]
    public void AgentsInTheRepositorysImage_CannotHaveTheModelsServerSearch(string script, string setting)
    {
        Assert.Contains(setting, File.ReadAllText(Path.Combine(ResolveAgentToolsRoot(), "agents", "run", script)));
    }

    private static string ResolveAgentToolsRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory != null)
        {
            var candidate = Path.Combine(directory.FullName, "TestMap", "Docker", "agentic-tools");
            if (Directory.Exists(candidate))
                return candidate;

            directory = directory.Parent;
        }

        throw new DirectoryNotFoundException("Could not locate TestMap/Docker/agentic-tools.");
    }
}
