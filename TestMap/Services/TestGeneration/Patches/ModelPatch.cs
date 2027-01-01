using TestMap.Models.Configuration.AiProviders;
using TestMap.Models.Configuration.Testing.Generation;
using TestMap.Services.TestGeneration.Validation;

namespace TestMap.Services.TestGeneration.Patches;

/// <summary>Which model writes, and how it is asked.</summary>
public sealed record ModelPatchOptions
{
    public required AiProvider Provider { get; init; }

    /// <summary>Empty for the one in the section of the provider.</summary>
    public string ModelName { get; init; } = string.Empty;

    /// <summary>Null for the one in the section of the provider.</summary>
    public string? Endpoint { get; init; }

    public required TestGenerationApproach Approach { get; init; }
    public MetricsDrivenPath? MetricsPath { get; init; }
    public GenerationContextMode ContextMode { get; init; } = GenerationContextMode.ChainedHistory;
    public GenerationBudgetMode Budget { get; init; } = GenerationBudgetMode.PassAt1;
    public GenerationStepConfig Steps { get; init; } = new();
    public double Temperature { get; init; }
    public int StepErrorRetries { get; init; }
    public int StepRetryDelayMs { get; init; } = 1000;

    /// <summary>Whether the compiler reads the patch before it is given to anyone. The rule is <c>build-check</c>.</summary>
    public bool ChecksBeforeBuild { get; init; } = true;
}

/// <summary>The answer of a model, and how it got into the test file.</summary>
public sealed record ModelPatch : WrittenPatch
{
    /// <summary>Each call of the model. Null when it wasn't asked.</summary>
    public TestGenerationResult? Answer { get; init; }

    /// <summary>Null when the model gave none.</summary>
    public string? TestCode { get; init; }

    public string? TestMethodName { get; init; }

    /// <summary>
    /// Machine-readable patch outcome token from <c>BasicExtensionPatchApplicationService</c>. Null for other ways into the file.
    /// </summary>
    public string? ApplicationOutcome { get; init; }

    public int AddedUsings { get; init; }
    public int AddedHelpers { get; init; }

    /// <summary>The check before the build. Null when it never came to that.</summary>
    public RoslynGeneratedTestValidationResult? Check { get; init; }

    /// <summary>The test file with the patch. Null when the patch isn't in it.</summary>
    public string? FilePath { get; init; }

    public string? FileContents { get; init; }

    /// <summary>How long it took to put the answer into the file and to check it.</summary>
    public TimeSpan ApplyingTime { get; init; }
}
