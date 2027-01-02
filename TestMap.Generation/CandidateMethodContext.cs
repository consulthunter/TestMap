using TestMap.Models.Experiment;
using TestMap.Services.StaticAnalysis;

namespace TestMap.Generation;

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
