using TestMap.Models.Experiment;
using TestMap.Services.Measurement;
using TestMap.Services.Tasks;
using TestMap.Services.TestGeneration.TargetSelection;
using TestMap.Services.TestGeneration.Validation;

namespace TestMap.Services.TestGeneration.Execution;

public interface IGeneratedTestExecutionService
{
    /// <remarks>What the test adds to the code graph is saved under <c>attemptId</c>. The generate command has no attempts.</remarks>
    Task<GeneratedTestExecutionResult> ExecuteAsync(
        ITaskDefinition task,
        CandidateMethodContext candidate,
        string generatedTest,
        string testMethodName,
        int? experimentRunId = null,
        int? baselineTestRunId = null,
        int? attemptId = null,
        CancellationToken cancellationToken = default);
}

/// <summary>What became of a model's test: how it got into the test file, and what was measured.</summary>
public sealed record GeneratedTestExecutionResult
{
    public string GeneratedTestCode { get; init; } = string.Empty;
    public string GeneratedTestMethodName { get; init; } = string.Empty;
    public bool ApplicationSucceeded { get; init; }
    public string? AppliedFilePath { get; init; }

    /// <summary>A failure before the measurement is in here too, so that whoever reads it has one place to look.</summary>
    public required PatchMeasurement Measurement { get; init; }

    /// <summary>The check before the build. Null when it never came to that.</summary>
    public RoslynGeneratedTestValidationResult? Roslyn { get; init; }

    /// <summary>
    /// Machine-readable patch outcome token from <c>BasicExtensionPatchApplicationService</c>.
    /// Null for non-Basic-Extension executor paths.
    /// </summary>
    public string? PatchApplicationOutcome { get; init; }
    /// <summary>Number of new <c>using</c> directives added by the patch applier (0 for non-patch paths).</summary>
    public int AppliedUsingCount { get; init; }
    /// <summary>Number of helper methods added by the patch applier (0 for non-patch paths).</summary>
    public int AppliedHelperCount { get; init; }
    public double? GeneratedTestExecutionTimeMs { get; init; }
    /// <summary>
    /// DB id of the baseline the attempt was compared against: the candidate's shared targeted
    /// baseline in experiments, or the attempt's own pre-integration run otherwise.
    /// </summary>
    public int? BaselineTestRunId { get; init; }

    /// <summary>The test of that name among the new ones. Null when the code was never analyzed.</summary>
    public PatchTest? Test => Measurement.Tests.FirstOrDefault(x => x.Name == GeneratedTestMethodName) ??
                              Measurement.Tests.FirstOrDefault();

    public RepairReason RepairReason =>
        RepairReasons.Of(Measurement.Passed, Measurement.Compiled == true, Measurement.FailureKind, Measurement.FailureStage);
}
