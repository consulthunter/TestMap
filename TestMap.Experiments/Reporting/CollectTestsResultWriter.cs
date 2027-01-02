using System.Text;
using Microsoft.EntityFrameworkCore;
using TestMap.App;
using TestMap.Experiments.Rules;
using TestMap.Experiments.Selection;
using TestMap.Models.Code;
using TestMap.Models.Configuration;
using TestMap.Models.Results;
using TestMap.Persistence.Ef;
using TestMap.Persistence.Ef.Entities.Coverage;
using TestMap.Persistence.Ef.Repositories.Experiment;
using TestMap.Persistence.Ef.Repositories.Testing;
using TestMap.Rules;
using TestMap.Services.Targets;
using TestMap.Services.TestExecution;

namespace TestMap.Experiments.Reporting;

public class CollectTestsResultWriter
{
    public const string FileName = "project-validation.csv";

    internal const string CsvHeader =
        "URL,Owner,Repo,Restores,Builds,TestsRun,TestsPass,HasCoverage,HasMutationScore,HasCandidateMethods,CandidateCount,ExperimentEligibleCandidateCount,DockerContext,DockerOs,ExecutionSupport,UnsupportedProjectCount,UnsupportedProjects,BaselineRunId,FailureCategory,FailureSummary,CoverageStatus,CoverageReason,CoveragePolicyVersion,RawCoverageObjectCount,MappedCoverageObjectCount,RawCoverageMemberCount,MappedCoverageMemberCount,MutationStatus,MutationReason,Environment";

    private readonly ProjectContext _context;
    private readonly TestMapDbContext _dbContext;
    private readonly TestMapConfig _config;
    private readonly BuildTestService _buildTestService;
    private readonly IMethodSelectionService _methodSelectionService;
    private readonly CandidateInventoryRepository _candidateInventoryRepository;
    private readonly EnvironmentRecordRepository _environmentRecordRepository;

    public CollectTestsResultWriter(
        ProjectContext context,
        TestMapDbContext dbContext,
        TestMapConfig config,
        BuildTestService buildTestService,
        IMethodSelectionService methodSelectionService,
        CandidateInventoryRepository candidateInventoryRepository,
        EnvironmentRecordRepository environmentRecordRepository)
    {
        _context = context;
        _dbContext = dbContext;
        _config = config;
        _buildTestService = buildTestService;
        _methodSelectionService = methodSelectionService;
        _candidateInventoryRepository = candidateInventoryRepository;
        _environmentRecordRepository = environmentRecordRepository;
    }

    public async Task WriteAsync(CancellationToken cancellationToken = default)
    {
        var selectionConfig = CreateSelectionConfiguration(_config);
        await _methodSelectionService.SelectCandidateMethodsAsync(selectionConfig, cancellationToken: cancellationToken);
        var candidateCount = await _candidateInventoryRepository.CountAsync(null, cancellationToken);
        var eligibleCandidateCount = await _candidateInventoryRepository.CountEligibleAsync(null, cancellationToken);
        var executionSupportSummary = CreateExecutionSupportSummary();
        var latestRun = await _dbContext.TestRuns
            .Where(x => x.ReportRole == TestMap.Models.Testing.TestReportRole.RepositoryBaseline)
            .OrderByDescending(x => x.CreatedAt)
            .ThenByDescending(x => x.Id)
            .FirstOrDefaultAsync(cancellationToken);
        var latestCoverage = await _dbContext.CoverageReports
            .Where(x => x.ReportRole == TestMap.Models.Testing.TestReportRole.RepositoryBaseline)
            .OrderByDescending(x => x.CreatedAt)
            .ThenByDescending(x => x.Id)
            .FirstOrDefaultAsync(cancellationToken);
        var coverageSummary = CreateCoverageSummary(latestCoverage);
        var repositoryMutationBaseline = await _dbContext.MutationTestingReports
            .Where(x => x.ReportRole == TestMap.Models.Testing.TestReportRole.RepositoryBaseline &&
                        x.ScopeKind == "Solution")
            .OrderByDescending(x => x.CreatedAt)
            .ThenByDescending(x => x.Id)
            .FirstOrDefaultAsync(cancellationToken);
        var mutationStatus = repositoryMutationBaseline != null ? "Available" : "Missing";
        var mutationReason = repositoryMutationBaseline != null
            ? string.Empty
            : latestRun?.FailureAnalysis != null
                ? $"{latestRun.FailureAnalysis.Stage}: {latestRun.FailureAnalysis.Summary}"
                : "No solution-scope repository baseline mutation report was persisted.";

        var result = new ProjectValidationResult(
            _context.Project.GitHubUrl,
            _context.Project.Owner,
            _context.Project.RepoName,
            _buildTestService.LatestRestoreSucceeded,
            _buildTestService.LatestBuildSucceeded,
            _buildTestService.LatestTestsExecuted && latestRun != null,
            latestRun?.Success == true,
            coverageSummary.HasCoverage,
            repositoryMutationBaseline != null,
            candidateCount > 0,
            candidateCount,
            eligibleCandidateCount,
            _buildTestService.LatestDockerContext,
            _buildTestService.LatestDockerOs,
            executionSupportSummary.Support,
            executionSupportSummary.UnsupportedProjectCount,
            executionSupportSummary.UnsupportedProjects,
            latestRun?.RunId ?? string.Empty,
            latestRun?.FailureAnalysis?.Category ?? string.Empty,
            latestRun?.FailureAnalysis?.Summary ?? string.Empty,
            coverageSummary.Status,
            coverageSummary.Reason,
            coverageSummary.PolicyVersion,
            coverageSummary.RawObjectCount,
            coverageSummary.MappedObjectCount,
            coverageSummary.RawMemberCount,
            coverageSummary.MappedMemberCount,
            mutationStatus,
            mutationReason,
            DescribeEnvironment(await _environmentRecordRepository.GetAsync(cancellationToken)));

        await WriteCsvRowAsync(result, cancellationToken);
    }

    /// <summary>
    /// Starts the report anew, unless another run still adds to it. That run's rows then stay, and this run's go below them.
    /// </summary>
    /// <param name="startsAnew">False for a run that only adds to what is there.</param>
    /// <returns>Says that this run adds to the report, until it is disposed.</returns>
    public static async Task<IAsyncDisposable> InitializeReportAsync(
        TestMapConfig config,
        ProjectContext context,
        bool startsAnew = true,
        CancellationToken cancellationToken = default)
    {
        var csvPath = ResolveCsvPath(config, context);
        await using var held = await SharedFile.LockAsync(csvPath, cancellationToken);
        var usersPath = csvPath + ".in-use";
        var alone = startsAnew ? SharedFile.TryHold(usersPath) : null;
        if (alone != null)
        {
            await File.WriteAllTextAsync(csvPath, CsvHeader + Environment.NewLine, cancellationToken);
            await alone.DisposeAsync();
        }

        // Shared with the other runs that add to the report, and closed by the system when this one ends in any way.
        return new ReportUse(csvPath, usersPath, new FileStream(
            usersPath, FileMode.OpenOrCreate, FileAccess.Read, FileShare.Read));
    }

    private sealed class ReportUse(string csvPath, string usersPath, FileStream use) : IAsyncDisposable
    {
        public async ValueTask DisposeAsync()
        {
            await using var held = await SharedFile.LockAsync(csvPath);
            await use.DisposeAsync();
            // The last one takes the file with it.
            SharedFile.TryHold(usersPath)?.Dispose();
        }
    }

    /// <summary>What the report counts candidates with: the ones that an experiment with this config could choose from.</summary>
    internal static ExperimentConfig CreateSelectionConfiguration(TestMapConfig config)
    {
        var generationConfig = config.TestingConfig.GenerationConfig;
        var experimentConfig = config.ExperimentConfig;

        return new ExperimentConfig
        {
            Task = experimentConfig.Task,
            CandidateLimit = experimentConfig.CandidateGaps.HasNumbers
                ? experimentConfig.CandidateGaps.Total
                : generationConfig.TargetSelection.CandidateLimit,
            MinCoverageThreshold = experimentConfig.MinCoverageThreshold,
            MaxCoverageThreshold = experimentConfig.MaxCoverageThreshold,
            CandidateGaps = experimentConfig.CandidateGaps,
            CandidateSmells = experimentConfig.CandidateSmells,
            CandidateSelectionStrategy = generationConfig.TargetSelection.Strategy,
            Approaches = [generationConfig.Strategy]
        };
    }

    /// <summary>One line with every answer and its source, such as "sdk=8.0.100 (global.json, line 3)".</summary>
    internal static string DescribeEnvironment(IReadOnlyDictionary<string, EnvironmentAnswer> answers)
    {
        return string.Join("; ", RuleCatalog.All
            .Select(entry => answers.GetValueOrDefault(entry.Rule.Id))
            .OfType<EnvironmentAnswer>()
            .Select(answer => $"{answer.Question}={answer.Value} ({DescribeSource(answer)})"));
    }

    private static string DescribeSource(EnvironmentAnswer answer)
    {
        if (answer.File.Length == 0) return answer.Source;
        return answer.Line.HasValue ? $"{answer.File}, line {answer.Line}" : answer.File;
    }

    private ExecutionSupportSummary CreateExecutionSupportSummary()
    {
        var projectSummaries = _context.Project.Projects
            .Select(project => new ProjectExecutionSupportSummary(
                Path.GetFileName(project.FilePath),
                project.BuildMetadata.ExecutionSupport,
                project.BuildMetadata.BuildTargets.Count > 0
                    ? project.BuildMetadata.BuildTargets
                    : project.BuildTargets))
            .ToList();

        var support = ResolveAggregateExecutionSupport(projectSummaries.Select(x => x.Support));
        var unsupportedProjects = projectSummaries
            .Where(x => x.Support != ExecutionSupportType.Supported)
            .Select(x =>
            {
                var targets = x.BuildTargets.Count == 0 ? "no-targets" : string.Join("|", x.BuildTargets);
                return $"{x.ProjectName}:{x.Support}[{targets}]";
            })
            .ToList();

        return new ExecutionSupportSummary(
            support.ToString(),
            unsupportedProjects.Count,
            string.Join("; ", unsupportedProjects));
    }

    private static ExecutionSupportType ResolveAggregateExecutionSupport(IEnumerable<ExecutionSupportType> supportValues)
    {
        var values = supportValues.ToList();
        if (values.Count == 0) return ExecutionSupportType.Unknown;
        if (values.Any(x => x == ExecutionSupportType.UnsupportedWorkload))
            return ExecutionSupportType.UnsupportedWorkload;
        if (values.Any(x => x == ExecutionSupportType.UnsupportedPlatform))
            return ExecutionSupportType.UnsupportedPlatform;
        if (values.Any(x => x == ExecutionSupportType.Unknown))
            return ExecutionSupportType.Unknown;
        return ExecutionSupportType.Supported;
    }

    private async Task WriteCsvRowAsync(ProjectValidationResult result, CancellationToken cancellationToken)
    {
        var csvPath = ResolveCsvPath(_config, _context);
        var row =
            $"{Escape(result.Url)},{Escape(result.Owner)},{Escape(result.Repo)},{result.Restores},{result.Builds},{result.TestsRun},{result.TestsPass},{result.HasCoverage},{result.HasMutationScore},{result.HasCandidateMethods},{result.CandidateCount},{result.ExperimentEligibleCandidateCount},{Escape(result.DockerContext)},{Escape(result.DockerOs)},{Escape(result.ExecutionSupport)},{result.UnsupportedProjectCount},{Escape(result.UnsupportedProjects)},{Escape(result.BaselineRunId)},{Escape(result.FailureCategory)},{Escape(result.FailureSummary)},{Escape(result.CoverageStatus)},{Escape(result.CoverageReason)},{Escape(result.CoveragePolicyVersion)},{result.RawCoverageObjectCount},{result.MappedCoverageObjectCount},{result.RawCoverageMemberCount},{result.MappedCoverageMemberCount},{Escape(result.MutationStatus)},{Escape(result.MutationReason)},{Escape(result.Environment)}";
        await AppendLineAsync(csvPath, row, cancellationToken);
    }

    internal static async Task AppendLineAsync(string csvPath, string row, CancellationToken cancellationToken = default)
    {
        await using var held = await SharedFile.LockAsync(csvPath, cancellationToken);
        await using var stream = new FileStream(csvPath, FileMode.Append, FileAccess.Write, FileShare.Read);
        var text = row + Environment.NewLine;
        if (stream.Length == 0) text = CsvHeader + Environment.NewLine + text;
        await stream.WriteAsync(new UTF8Encoding(false).GetBytes(text), cancellationToken);
    }

    internal static string ResolveCsvPath(TestMapConfig config, ProjectContext context)
    {
        var configuredOutputRoot = config.RuntimeConfig.FilePaths.OutputDirPath;
        var outputRoot = !string.IsNullOrWhiteSpace(configuredOutputRoot)
            ? configuredOutputRoot
            : Directory.GetParent(context.Project.OutputPath ?? string.Empty)?.FullName
              ?? context.Project.OutputPath
              ?? context.Project.DirectoryPath;
        if (string.IsNullOrWhiteSpace(outputRoot))
            throw new InvalidOperationException("Project validation output requires a configured output directory.");
        return Path.GetFullPath(Path.Combine(outputRoot, FileName));
    }

    internal static CoverageValidationSummary CreateCoverageSummary(CoverageReportEntity? report)
    {
        if (report == null) return new CoverageValidationSummary(false, string.Empty, string.Empty, string.Empty, null, null, null, null);

        var isCorrected = report.MeasurementPolicyVersion == TestMap.Models.Coverage.CoverageReportModel.CorrectedPolicyVersion;
        return new CoverageValidationSummary(
            isCorrected && report.HasUsableCoverage,
            report.CollectionStatus,
            report.CollectionReason,
            report.MeasurementPolicyVersion,
            isCorrected ? report.RawObjectCount : null,
            isCorrected ? report.MappedObjectCount : null,
            isCorrected ? report.RawMemberCount : null,
            isCorrected ? report.MappedMemberCount : null);
    }

    private static string Escape(string value)
    {
        if (!value.Contains(',') && !value.Contains('"') && !value.Contains('\n') && !value.Contains('\r'))
            return value;

        return $"\"{value.Replace("\"", "\"\"")}\"";
    }

    private sealed record ExecutionSupportSummary(
        string Support,
        int UnsupportedProjectCount,
        string UnsupportedProjects);

    private sealed record ProjectExecutionSupportSummary(
        string ProjectName,
        ExecutionSupportType Support,
        List<string> BuildTargets);
}

internal sealed record CoverageValidationSummary(
    bool HasCoverage,
    string Status,
    string Reason,
    string PolicyVersion,
    int? RawObjectCount,
    int? MappedObjectCount,
    int? RawMemberCount,
    int? MappedMemberCount);
