using TestMap.App;
using TestMap.Models.Code;
using TestMap.Models.Coverage;
using TestMap.Models.MutationTesting;
using TestMap.Models.Results;
using TestMap.Services.TestExecution.Collection;
using TestMap.Services.TestExecution.Mapping;

namespace TestMap.Services.TestExecution;

public sealed class BuildTestResultCollector
{
    private readonly ProjectContext _context;
    private readonly CollectCoverageResultsService _collectCoverageResultsService;
    private readonly CollectMutationTestingResultsService _collectMutationTestingResultsService;
    private readonly CollectTestResultsService _collectTestResultsService;
    private readonly MapCoverageService _mapCoverageService;
    private readonly MapMutationService _mapMutationService;
    private readonly TestLinkCheckService _testLinkCheckService;
    private readonly FoundTestsCheck _foundTestsCheck;

    public BuildTestResultCollector(
        ProjectContext context,
        CollectCoverageResultsService collectCoverageResultsService,
        CollectMutationTestingResultsService collectMutationTestingResultsService,
        CollectTestResultsService collectTestResultsService,
        MapCoverageService mapCoverageService,
        MapMutationService mapMutationService,
        TestLinkCheckService testLinkCheckService,
        FoundTestsCheck foundTestsCheck)
    {
        _context = context;
        _collectCoverageResultsService = collectCoverageResultsService;
        _collectMutationTestingResultsService = collectMutationTestingResultsService;
        _collectTestResultsService = collectTestResultsService;
        _mapCoverageService = mapCoverageService;
        _mapMutationService = mapMutationService;
        _testLinkCheckService = testLinkCheckService;
        _foundTestsCheck = foundTestsCheck;
    }

    public async Task<BuildTestCollectedResults> CollectAndMapAsync(
        string runId,
        string runDate,
        IReadOnlyList<string> mutationReportFolders,
        CoverageReportScope? coverageScope = null,
        MemberAnalysisOrigin? attempt = null)
    {
        coverageScope ??= new CoverageReportScope(
            "Solution",
            TestMap.Models.Testing.TestReportRole.RepositoryBaseline,
            null,
            string.Empty,
            string.Empty,
            string.Empty);
        var (testResults, testResultRaw) = await _collectTestResultsService.CollectAsync(runId, runDate, attempt);
        _context.Project.TestResults = testResults;

        CoverageReportModel? coverageReport;
        string rawCoverageReport;
        string normalizedCoverageReport;

        try
        {
            (coverageReport, rawCoverageReport, normalizedCoverageReport) =
                await _collectCoverageResultsService.CollectAsync(runId);
            if (coverageReport != null)
            {
                coverageReport.ScopeKind = coverageScope.ScopeKind;
                coverageReport.ReportRole = coverageScope.ReportRole;
                coverageReport.ExperimentRunId = coverageScope.ExperimentRunId;
                coverageReport.SourceProjectPath = coverageScope.SourceProjectPath;
                coverageReport.TestProjectPath = coverageScope.TestProjectPath;
                coverageReport.TargetFramework = coverageScope.TargetFramework;
            }
            _context.Project.CoverageReport = coverageReport;

            if (coverageReport != null) await _mapCoverageService.MapAsync(coverageReport);
        }
        catch (Exception ex)
        {
            _context.Project.Logger?.Error(ex, "Coverage collection or mapping failed.");
            throw;
        }

        if (mutationReportFolders.Count == 0)
            return new BuildTestCollectedResults(
                testResults,
                testResultRaw,
                coverageReport,
                rawCoverageReport,
                normalizedCoverageReport,
                string.Empty,
                null,
                []);

        try
        {
            var (mutationReports, rawMutationReports) =
                await _collectMutationTestingResultsService.CollectAsync(runId, mutationReportFolders);

            return new BuildTestCollectedResults(
                testResults,
                testResultRaw,
                coverageReport,
                rawCoverageReport,
                normalizedCoverageReport,
                rawMutationReports,
                mutationReports.Count == 0 ? null : _mapMutationService.CalculateMutationScore(mutationReports),
                mutationReports);
        }
        catch (Exception ex)
        {
            _context.Project.Logger?.Error(ex, "Mutation collection or mapping failed.");
            throw;
        }
    }

    public async Task PersistMutationReportsAsync(
        int testRunId,
        IReadOnlyCollection<StrykerMutationResults> mutationReports,
        MutationTestingReportScope? scope)
    {
        foreach (var mutationReport in mutationReports)
            await _mapMutationService.MapAsync(mutationReport, testRunId, scope);

        // Only the baseline of the whole repository. One for a single method is measured in the middle of an experiment,
        // and a resumed experiment has to choose the same examples again.
        if (scope is null or { ReportRole: Models.Testing.TestReportRole.RepositoryBaseline })
            await _testLinkCheckService.SaveAsync(mutationReports);
    }

    /// <summary>Compares the tests that were found in the code with the ones that gave a result.</summary>
    public Task CheckFoundTestsAsync(int testRunId)
    {
        return _foundTestsCheck.SaveAsync(testRunId);
    }

    public Task LinkCoverageReportAsync(int testRunId, CoverageReportModel? coverageReport)
    {
        return coverageReport == null
            ? Task.CompletedTask
            : _mapCoverageService.LinkToTestRunAsync(coverageReport, testRunId);
    }
}

public sealed record BuildTestCollectedResults(
    List<TestResultModel> TestResults,
    string TestResultRaw,
    CoverageReportModel? CoverageReport,
    string CoverageReportRaw,
    string CoverageReportNormalizedRaw,
    string MutationReportRaw,
    double? MutationScore,
    IReadOnlyCollection<StrykerMutationResults> MutationReports);
