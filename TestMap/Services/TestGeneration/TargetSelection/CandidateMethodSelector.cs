using Microsoft.EntityFrameworkCore;
using TestMap.App;
using TestMap.Models.Configuration;
using TestMap.Models.Configuration.Testing.Generation;
using TestMap.Models.Experiment;
using TestMap.Persistence.Ef;
using TestMap.Rules;
using TestMap.Services.TestGeneration.TargetSelection.Strategies;

namespace TestMap.Services.TestGeneration.TargetSelection;

public sealed class CandidateMethodSelector
{
    private readonly ProjectContext _context;
    private readonly TestMapDbContext _dbContext;
    private readonly TestMapConfig _config;
    private readonly IReadOnlyDictionary<TargetSelectionStrategy, ICandidateSelectionStrategy> _strategies;

    public CandidateMethodSelector(
        ProjectContext context,
        TestMapDbContext dbContext,
        TestMapConfig config,
        IEnumerable<ICandidateSelectionStrategy> strategies)
    {
        _context = context;
        _dbContext = dbContext;
        _config = config;
        _strategies = strategies.ToDictionary(x => x.Strategy);
    }

    public async Task<List<CandidateMethod>> SelectAsync(
        ExperimentConfig config,
        CancellationToken cancellationToken = default)
    {
        _context.Project.Logger?.Information(
            "Looking for methods with these gaps: {Kinds}. A coverage gap is line coverage between {MinCoverage:P} and {MaxCoverage:P}.",
            config.CandidateGaps.Kinds,
            config.MinCoverageThreshold,
            config.MaxCoverageThreshold);

        var targetSelection = ResolveTargetSelectionConfig(config);
        var measured = await LoadMeasuredMethodsAsync(config, cancellationToken);
        // Whether a test is linked to a method that none reaches is known only later.
        bool IsCandidate(CandidateSelectionRow row) =>
            row.GapGroup != null || (config.CandidateGaps.UntestedMethods != null && row.Gaps!.Reached == false);
        var candidateRows = measured.Where(IsCandidate).ToList();

        if (!_strategies.TryGetValue(targetSelection.Strategy, out var strategy))
            throw new InvalidOperationException(
                $"No candidate selection strategy is registered for '{targetSelection.Strategy}'.");

        var candidateMethods = await strategy.SelectAsync(
            new CandidateSelectionContext
            {
                ExperimentConfiguration = config,
                TargetSelection = targetSelection,
                SelectionTime = DateTime.UtcNow,
                EffectiveLimit = Math.Max(1, config.CandidateLimit)
            },
            candidateRows,
            cancellationToken);

        _context.Project.Logger?.Information(
            "Found {Count} possible candidate method(s) before final configured target selection.",
            candidateMethods.Count);

        // The selection keeps the others too, with the reason.
        return
        [
            .. candidateMethods,
            .. measured
                .Where(x => !IsCandidate(x))
                .Select(row =>
                {
                    var method = CandidateMethodFactory.Create(row, DateTime.UtcNow);
                    method.LeftOutBecause = SelectionRules.NoGapReason(row.Gaps!, config.CandidateGaps.Kinds);
                    return method;
                })
        ];
    }

    /// <summary>
    /// Every method of production code that was measured, with its gaps. Those with a coverage gap come first, from the
    /// lowest coverage to the highest.
    /// </summary>
    private async Task<List<CandidateSelectionRow>> LoadMeasuredMethodsAsync(
        ExperimentConfig config, CancellationToken cancellationToken)
    {
        var mutants = await BaselineMutant.LoadByMethodAsync(_dbContext, cancellationToken);
        var highestCoverage = await (
                from coverage in _dbContext.MemberCoverages.AsNoTracking()
                join report in _dbContext.CoverageReports.AsNoTracking() on coverage.CoverageReportId equals report.Id
                where coverage.MemberId != null
                      && coverage.AttributionStatus == "Mapped"
                      && report.MeasurementPolicyVersion == "coverage-integrity-v1"
                      && report.ReportRole == TestMap.Models.Testing.TestReportRole.RepositoryBaseline
                      && report.HasUsableCoverage
                group coverage.LineRate by coverage.MemberId!.Value
                into rates
                select new { MemberId = rates.Key, LineRate = rates.Max() })
            .ToDictionaryAsync(x => x.MemberId, x => x.LineRate, cancellationToken);
        var inRange = await LoadProductionMethodsAsync(
            config.MinCoverageThreshold, config.MaxCoverageThreshold, cancellationToken);
        var known = inRange.Select(x => x.Id).ToHashSet();
        var others = (await LoadProductionMethodsAsync(null, null, cancellationToken))
            .Where(x => !known.Contains(x.Id) && (x.LineRate != null || mutants.ContainsKey(x.Id)));

        return
        [
            .. inRange.Select(x => WithGaps(x, true)),
            .. others.Select(x => WithGaps(x, x.LineRate == null ? null : false))
        ];

        CandidateSelectionRow WithGaps(CandidateSelectionRow row, bool? coverageGap)
        {
            var ofMethod = mutants.GetValueOrDefault(row.Id) ?? [];
            var gaps = SelectionRules.Gaps(coverageGap, row.LineRate, ofMethod) with
            {
                Reached = SelectionRules.IsReached(
                    highestCoverage.TryGetValue(row.Id, out var highest) ? highest : null, ofMethod)
            };
            return row with { Gaps = gaps, GapGroup = SelectionRules.GroupOf(gaps, config.CandidateGaps.Kinds) };
        }
    }

    private TargetSelectionConfig ResolveTargetSelectionConfig(ExperimentConfig config)
    {
        var configuredSelection = _config.TestingConfig.GenerationConfig.TargetSelection;
        var strategy = config.CandidateSelectionStrategy ?? configuredSelection.Strategy;

        return new TargetSelectionConfig
        {
            Strategy = strategy,
            CandidateLimit = configuredSelection.CandidateLimit,
            MetricDrivenImprovement = configuredSelection.MetricDrivenImprovement
        };
    }

    /// <summary>
    /// The methods of production code with their newest line coverage in the range, or without a range all of them, also
    /// those without coverage.
    /// </summary>
    [Rule(RuleGroup.Selection, 1, "candidate-method", "Which methods are looked at?",
        Steps =
        [
            "It is a method of the repository as it was cloned: no constructor or property, no generated code, " +
            "nothing TestMap added.",
            "It isn't in a test class, a project that holds tests or uses a test framework, or a folder or project named `test` or " +
            "`tests`.",
            "The run of the repository's own tests measured its line coverage or its mutants."
        ],
        Notes =
        [
            "The rule [gap](#gap) says which of them can be chosen.",
            "Only coverage that was matched to exactly this method counts. A method without a measurement doesn't count " +
            "as 0%: its coverage isn't known."
        ],
        Recorded = "`candidate_inventory`, one row for each method that was looked at")]
    private async Task<List<CandidateSelectionRow>> LoadProductionMethodsAsync(
        double? minCoverageThreshold,
        double? maxCoverageThreshold,
        CancellationToken cancellationToken)
    {
        var candidateData = await (
                from member in _dbContext.Members.AsNoTracking()
                join sourceObject in _dbContext.Objects.AsNoTracking() on member.ObjectEntityId equals sourceObject.Id
                join sourceFile in _dbContext.Files.AsNoTracking() on sourceObject.FileId equals sourceFile.Id
                join sourceProject in _dbContext.CSharpProjects.AsNoTracking() on sourceFile.CSharpProjectId equals sourceProject.Id
                let selectedCoverage = (
                        from coverage in _dbContext.MemberCoverages
                        join report in _dbContext.CoverageReports on coverage.CoverageReportId equals report.Id
                        where coverage.MemberId == member.Id
                              && coverage.AttributionStatus == "Mapped"
                              && report.MeasurementPolicyVersion == "coverage-integrity-v1"
                              && report.ReportRole == TestMap.Models.Testing.TestReportRole.RepositoryBaseline
                              && report.HasUsableCoverage
                              && (minCoverageThreshold == null || coverage.LineRate >= minCoverageThreshold)
                              && (maxCoverageThreshold == null || coverage.LineRate <= maxCoverageThreshold)
                        orderby report.Timestamp descending, report.CreatedAt descending, coverage.Id descending
                        select new
                        {
                            coverage.LineRate,
                            coverage.Complexity
                        })
                    .FirstOrDefault()
                where !member.IsTestMember
                      && !member.IsGenerated
                      && member.OriginKind == TestMap.Models.Code.MemberOrigin.Baseline
                      && !sourceObject.IsTestObject
                      && member.Kind == "method"
                      && (minCoverageThreshold == null || selectedCoverage != null)
                orderby selectedCoverage.LineRate ascending, selectedCoverage.Complexity descending
                select new
                {
                    member.Id,
                    member.Name,
                    member.FullString,
                    LineRate = (double?)selectedCoverage.LineRate,
                    Complexity = (double?)selectedCoverage.Complexity,
                    SourceFilePath = sourceFile.FilePath,
                    SourceProjectPath = sourceProject.FilePath,
                    sourceProject.BuildMetadata
                })
            .ToListAsync(cancellationToken);

        return candidateData
            .Where(x => !x.BuildMetadata.IsTestCode)
            .Where(x => !IsLikelyTestPath(x.SourceFilePath) && !IsLikelyTestPath(x.SourceProjectPath))
            .Select(x => new CandidateSelectionRow(
                x.Id,
                x.Name,
                x.FullString,
                x.LineRate,
                x.Complexity ?? 0))
            .ToList();
    }

    private static bool IsLikelyTestPath(string path)
    {
        if (string.IsNullOrWhiteSpace(path)) return false;

        var normalized = path.Replace('\\', '/');
        return normalized.StartsWith("test/", StringComparison.OrdinalIgnoreCase) ||
               normalized.StartsWith("tests/", StringComparison.OrdinalIgnoreCase) ||
               normalized.Contains("/test/", StringComparison.OrdinalIgnoreCase) ||
               normalized.Contains("/tests/", StringComparison.OrdinalIgnoreCase) ||
               normalized.Contains(".tests/", StringComparison.OrdinalIgnoreCase) ||
               normalized.Contains(".test/", StringComparison.OrdinalIgnoreCase) ||
               normalized.EndsWith(".Tests.csproj", StringComparison.OrdinalIgnoreCase) ||
               normalized.EndsWith(".Test.csproj", StringComparison.OrdinalIgnoreCase);
    }
}
