using TestMap.Models.Code;
using TestMap.Models.Results;
using TestMap.Models.MutationTesting;
using TestMap.Models.Testing;
using TestMap.Models.Coverage;

namespace TestMap.Services.TestExecution;

public interface IBuildTestService
{
    Task<TestRunModel> BuildTestAsync(BuildTestRunRequest request);

    /// <summary>Only builds a project, and says why it doesn't compile.</summary>
    Task<DockerCompilationValidationResult> ValidateBuildAsync(
        string projectPath, CancellationToken cancellationToken = default);
}

public enum BuildTestRunMode
{
    Baseline,
    Iteration
}

public sealed class BuildTestRunRequest
{
    public BuildTestRunMode Mode { get; init; }
    public List<string> Solutions { get; init; } = new();
    public string? TargetProjectPath { get; init; }
    public string? MutationSourceProjectPath { get; init; }
    public int? ExperimentRunId { get; init; }
    public bool IsMutationBaseline { get; init; }
    public string? TargetFramework { get; init; }
    public TargetMemberDescriptor? TargetMember { get; init; }

    /// <summary>The attempt whose code is run, or null when it is the repository's.</summary>
    public MemberAnalysisOrigin? Attempt { get; init; }

    /// <summary>Only for a baseline: build an image of the repository's own, and run in that.</summary>
    public bool UseRepositoryImage { get; init; }

    /// <summary>
    /// Only for a baseline in the repository's own image that attempts follow, of an experiment or of generate-tests: give back the one that
    /// <see cref="BuildTestService.UseCollectedAsync"/> chose, if any, and keep the image for the attempts until
    /// <see cref="BuildTestService.ReleaseImageAsync"/>.
    /// </summary>
    public bool IsForExperiment { get; init; }

    public string? CoveredMethodName => TargetMember?.MethodName;

    public bool IsBaseline => Mode == BuildTestRunMode.Baseline;
    public string ReportRole => IsBaseline
        ? TestReportRole.RepositoryBaseline
        : IsMutationBaseline
            ? TestReportRole.TargetedBaseline
            : TestReportRole.AttemptMeasurement;

    public static BuildTestRunRequest CreateBaseline(
        IEnumerable<string> solutions, bool useRepositoryImage = false, bool isForExperiment = false)
    {
        return new BuildTestRunRequest
        {
            Mode = BuildTestRunMode.Baseline,
            UseRepositoryImage = useRepositoryImage,
            IsForExperiment = isForExperiment,
            Solutions = solutions
                .Where(x => !string.IsNullOrWhiteSpace(x))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList()
        };
    }

    public static BuildTestRunRequest CreateIteration(
        string targetProjectPath,
        string? targetFramework,
        TargetMemberDescriptor? targetMember,
        string? mutationSourceProjectPath = null,
        int? experimentRunId = null,
        bool isMutationBaseline = false,
        MemberAnalysisOrigin? attempt = null)
    {
        return new BuildTestRunRequest
        {
            Mode = BuildTestRunMode.Iteration,
            TargetProjectPath = targetProjectPath,
            MutationSourceProjectPath =
                string.IsNullOrWhiteSpace(mutationSourceProjectPath) ? null : mutationSourceProjectPath,
            ExperimentRunId = experimentRunId,
            IsMutationBaseline = isMutationBaseline,
            TargetFramework = string.IsNullOrWhiteSpace(targetFramework) ? null : targetFramework,
            TargetMember = targetMember,
            Attempt = attempt
        };
    }

    public MutationTestingReportScope CreateMutationReportScope()
    {
        if (IsBaseline || string.IsNullOrWhiteSpace(MutationSourceProjectPath) || string.IsNullOrWhiteSpace(TargetProjectPath))
            return MutationTestingReportScope.SolutionBaseline();

        return MutationTestingReportScope.SourceProject(
            IsMutationBaseline,
            ExperimentRunId,
            MutationSourceProjectPath,
            TargetProjectPath,
            TargetFramework) with { Attempt = Attempt };
    }

    public CoverageReportScope CreateCoverageReportScope()
    {
        return new CoverageReportScope(
            IsBaseline ? "Solution" : "SourceProject",
            ReportRole,
            ExperimentRunId,
            IsBaseline ? string.Empty : MutationSourceProjectPath ?? string.Empty,
            IsBaseline ? string.Empty : TargetProjectPath ?? string.Empty,
            TargetFramework ?? string.Empty);
    }
}
