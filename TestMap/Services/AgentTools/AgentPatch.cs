using TestMap.Models.AgentTools;
using TestMap.Models.Configuration.AiProviders;
using TestMap.Models.Configuration.Experiment;
using TestMap.Models.Configuration.Testing.Generation;
using TestMap.Services.TestGeneration.Patches;

namespace TestMap.Services.AgentTools;

/// <summary>Which agent writes, and where.</summary>
public sealed record AgentPatchOptions
{
    public required ExperimentToolConfig Tool { get; init; }

    /// <summary>The servers and keys that it can use.</summary>
    public required AiProviderConfig Providers { get; init; }

    public required GenerationConfig Generation { get; init; }

    /// <summary>The checkout.</summary>
    public required string WorkspacePath { get; init; }

    /// <summary>The repository's own image. Null when it has none.</summary>
    public AgentImage? RepositoryImage { get; init; }

    /// <summary>How often it starts anew. An agent repairs by itself, so there are no attempts that repair another one.</summary>
    public int Attempts { get; init; } = 1;
}

/// <summary>What an agent left in the checkout, and how its run went.</summary>
public sealed record AgentPatch : WrittenPatch
{
    public required ToolRunStatus Status { get; init; }

    /// <summary>What went wrong with the agent, if something did.</summary>
    public string? RunProblem { get; init; }

    public string ImageName { get; init; } = string.Empty;
    public int? ExitCode { get; init; }
    public string ToolVersion { get; init; } = string.Empty;
    public DateTime CompletedAt { get; init; }

    /// <summary>The model that the agent's own log names. Empty when the log names none.</summary>
    public string ReportedModel { get; init; } = string.Empty;

    public int? EstimatedPromptTokens { get; init; }

    /// <summary>Paths in the checkout.</summary>
    public IReadOnlyList<string> ChangedFiles { get; init; } = [];

    /// <summary>Changed paths that can't go into the checkout, such as one in <c>.git</c>.</summary>
    public IReadOnlyList<string> LeftOut { get; init; } = [];

    public int DeletedFiles { get; init; }

    /// <summary>What it did, in the order in which its log has it.</summary>
    public IReadOnlyList<ToolStep> Steps { get; init; } = [];
}
