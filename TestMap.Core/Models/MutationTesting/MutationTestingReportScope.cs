using TestMap.Models.Code;

namespace TestMap.Models.MutationTesting;

public sealed record MutationTestingReportScope(
    string ScopeKind,
    bool IsBaseline,
    int? ExperimentRunId = null,
    string SourceProjectPath = "",
    string TestProjectPath = "",
    string TargetFramework = "",
    string ReportRole = Testing.TestReportRole.RepositoryBaseline)
{
    /// <summary>The attempt whose code was run. Null for the code of the repository.</summary>
    public MemberAnalysisOrigin? Attempt { get; init; }

    public static MutationTestingReportScope SolutionBaseline() =>
        new("Solution", true, ReportRole: Testing.TestReportRole.RepositoryBaseline);

    public static MutationTestingReportScope SourceProject(
        bool isBaseline,
        int? experimentRunId,
        string? sourceProjectPath,
        string? testProjectPath,
        string? targetFramework)
    {
        return new MutationTestingReportScope(
            "SourceProject",
            isBaseline,
            experimentRunId,
            NormalizePath(sourceProjectPath),
            NormalizePath(testProjectPath),
            targetFramework?.Trim() ?? string.Empty,
            isBaseline
                ? Testing.TestReportRole.TargetedBaseline
                : Testing.TestReportRole.AttemptMeasurement);
    }

    private static string NormalizePath(string? path)
    {
        return string.IsNullOrWhiteSpace(path)
            ? string.Empty
            : Path.GetFullPath(path).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
    }
}
