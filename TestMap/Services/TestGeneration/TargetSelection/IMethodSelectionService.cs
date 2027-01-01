using TestMap.Models.Configuration;
using TestMap.Models.Configuration.Testing.Generation;
using TestMap.Models.Experiment;

namespace TestMap.Services.TestGeneration.TargetSelection;

/// <summary>
/// Chooses what a task works on: methods, or tests or something else with the method they are measured with.
/// </summary>
public interface IMethodSelectionService
{
    /// <summary>
    /// Asks the task for everything it could work on, saves what is known about each, and draws from those.
    /// </summary>
    /// <param name="config">The task, the settings for choosing, and how many to take</param>
    /// <param name="onlyEligible">Whether to take only those that the task calls eligible, as an experiment does.</param>
    /// <param name="experimentRunId">
    /// The experiment that chooses, which keeps the selection. Null for a selection of no experiment, which the next one
    /// like it replaces.
    /// </param>
    /// <param name="onlyThese">
    /// Takes exactly these in this order, instead of choosing. One that can't be taken stops the run, with the
    /// reason for each.
    /// </param>
    /// <param name="cancellationToken">Cancellation token</param>
    Task<List<CandidateMethod>> SelectCandidateMethodsAsync(
        ExperimentConfig config,
        bool onlyEligible = false,
        int? experimentRunId = null,
        IReadOnlyList<ListedCandidate>? onlyThese = null,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Gets the context of a candidate method from the repository's own baseline evidence. Tests,
    /// coverage and mutants recorded by generation attempts are never included.
    /// </summary>
    /// <param name="memberId">Database ID of the member</param>
    /// <param name="baselineRecordedBefore">
    /// Ignores repository baselines recorded after this time (UTC). A resumed run passes the start
    /// of its group's first run, so every arm is prompted from the same baseline. Null uses the
    /// latest baseline.
    /// </param>
    /// <param name="testMemberId">
    /// The test that was chosen, when the task works on tests. It is then the example, and not the one that fits the
    /// method best.
    /// </param>
    /// <param name="cancellationToken">Cancellation token</param>
    Task<CandidateMethodContext?> GetMethodContextAsync(
        int memberId,
        DateTime? baselineRecordedBefore = null,
        int? testMemberId = null,
        CancellationToken cancellationToken = default);
}

/// <summary>
/// Extended context for a candidate method, including all information needed for test generation.
/// </summary>
public class CandidateMethodContext
{
    public required CandidateMethod Method { get; init; }
    public int? SourceTestMappingId { get; init; }
    public required string MethodSignature { get; init; }
    public required string ContainingClass { get; init; }
    public string ContainingType { get; init; } = string.Empty;
    public required string TestNamespace { get; init; }
    public required string TestClassName { get; init; }

    /// <summary>The compiler's id of the test class. Empty when there is none yet. Two classes of a file can share a name.</summary>
    public string TestClassId { get; init; } = string.Empty;
    public required string TestFilePath { get; init; }
    public required string SourceFilePath { get; init; }
    public required CandidateSourceLocation SourceLocation { get; init; }

    /// <summary>The existing test of the method. Null when it has none, and then the test file can be missing too.</summary>
    public CandidateTestLocation? TestLocation { get; init; }
    public required string SourceProjectPath { get; init; }
    public required string TestProjectPath { get; init; }
    public required string TargetBuildFramework { get; init; }
    public required string SolutionFilePath { get; init; }
    public required string ExampleTest { get; init; }
    public required string TestClass { get; init; }
    public required string TestFileContents { get; init; }
    public required string TestSupportContext { get; init; }
    public required string TestFramework { get; init; }
    public required string TestDependencies { get; init; }
    public required string CoverageGapSummary { get; init; }
    public string MutationSummary { get; init; } = "No surviving or no-coverage mutants are available for this method.";
    public string ConstructorSignatures { get; init; } = "None listed.";
    public string ContextEvidenceKind { get; init; } = "None";
    public string ContextEvidenceSummary { get; init; } = string.Empty;

    /// <summary>Why a method without a test has no place for its first one. Empty when it has one, or needs none.</summary>
    public string FirstTestProblem { get; init; } = string.Empty;
    public SourceMemberTestability? Testability { get; init; }
    public string AccessPathSummary { get; init; } = "No access path was resolved.";
}

public sealed class CandidateSourceLocation
{
    public string SourceFilePath { get; init; } = string.Empty;
    public int StartLine { get; init; }
    public int EndLine { get; init; }
    public int StartPosition { get; init; }
    public int EndPosition { get; init; }
}

public sealed class CandidateTestLocation
{
    public string? TestFilePath { get; init; }
    public int? StartLine { get; init; }
    public int? EndLine { get; init; }
    public string? TestProjectPath { get; init; }
}
