using TestMap.Generation.ModelCalls;
using TestMap.Models.Configuration.Experiment;
using TestMap.Services.TestExecution.Images;

namespace TestMap.Generation.Agents;

public sealed class ToolAvailabilityResult
{
    public string ToolId { get; init; } = string.Empty;
    public bool IsAvailable { get; init; }
    public string? ImageName { get; init; }
    public string? DetectedVersion { get; init; }
    public string? UnavailableReason { get; init; }
    public IReadOnlyList<string> MissingSecrets { get; init; } = [];
    public IReadOnlyList<string> Warnings { get; init; } = [];
}

public sealed class ToolRunRequest
{
    /// <summary>What the containers of this attempt are called.</summary>
    public string AttemptId { get; init; } = string.Empty;

    /// <summary>0 for the limit in the config of the agent.</summary>
    public int TimeoutSeconds { get; init; }
    public ExperimentToolConfig ToolConfig { get; init; } = new();
    public string WorkspacePath { get; init; } = string.Empty;
    public string ArtifactPath { get; init; } = string.Empty;
    public IReadOnlyDictionary<string, string> ResolvedEnvironment { get; init; } =
        new Dictionary<string, string>();

    /// <summary>The repository's own image. Null when it has none.</summary>
    public AgentImage? RepositoryImage { get; init; }
}

public sealed class ToolRunPreparationResult
{
    public bool Success { get; init; }
    public string? ErrorMessage { get; init; }
    public string? ImageName { get; init; }
}

public sealed class ToolRunResult
{
    public int ExitCode { get; init; }
    public string StdOut { get; init; } = string.Empty;
    public string StdErr { get; init; } = string.Empty;
    public TimeSpan Elapsed { get; init; }
    public bool TimedOut { get; init; }
    public string? ToolVersion { get; init; }

    /// <summary>How often the model answered. Null when nobody counted.</summary>
    public int? ModelAnswers { get; init; }

    /// <summary>The tokens of these answers. Null when nobody counted, or one of them didn't say.</summary>
    public ModelUsage? Usage { get; init; }
}

public sealed class ToolRunCollectionResult
{
    public string PatchDiff { get; init; } = string.Empty;
    public IReadOnlyList<string> ChangedFiles { get; init; } = [];
    public string GitStatusBefore { get; init; } = string.Empty;
    public string GitStatusAfter { get; init; } = string.Empty;

    /// <summary>Changed paths that can't go into the checkout, such as one in <c>.git</c>.</summary>
    public IReadOnlyList<string> LeftOut { get; init; } = [];
}

public interface IAgentToolRunner
{
    /// <summary>Where the agent finds the repository.</summary>
    Task<string> FindWorkspaceFolderAsync(ExperimentToolConfig tool, CancellationToken cancellationToken);

    Task<ToolAvailabilityResult> CheckAvailabilityAsync(
        ExperimentToolConfig tool,
        CancellationToken cancellationToken);

    Task<ToolRunPreparationResult> PrepareAsync(
        ToolRunRequest request,
        CancellationToken cancellationToken);

    Task<ToolRunResult> RunAsync(
        ToolRunRequest request,
        CancellationToken cancellationToken);

    Task<ToolRunCollectionResult> CollectAsync(
        ToolRunRequest request,
        CancellationToken cancellationToken);
}
