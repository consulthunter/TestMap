using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.FindSymbols;
using Microsoft.EntityFrameworkCore;
using TestMap.App;
using TestMap.Experiments.Rules;
using TestMap.Experiments.Tasks;
using TestMap.Generation;
using TestMap.Models.Code;
using TestMap.Models.Configuration;
using TestMap.Models.Configuration.Testing.Generation;
using TestMap.Models.Coverage;
using TestMap.Models.Experiment;
using TestMap.Models.Testing;
using TestMap.Persistence.Ef;
using TestMap.Persistence.Ef.Entities.MutationTesting;
using TestMap.Persistence.Ef.Mapping.Code;
using TestMap.Persistence.Ef.Repositories.Experiment;
using TestMap.Rules;
using TestMap.Services.StaticAnalysis;
using TestMap.Services.TestExecution.Images;

namespace TestMap.Experiments.Selection;

/// <inheritdoc />
public class MethodSelectionService : IMethodSelectionService
{
    private readonly ProjectContext _context;
    private readonly TestMapDbContext _dbContext;
    private readonly CandidateMethodSelector _candidateMethodSelector;
    private readonly CandidateInventoryRepository _candidateInventoryRepository;
    private readonly IStaticAnalysisWorkspace? _staticAnalysisWorkspace;
    private readonly IConstructorSignatureService _constructorSignatureService;
    private readonly TaskCatalog _tasks;

    public MethodSelectionService(
        ProjectContext context,
        TestMapDbContext dbContext,
        CandidateMethodSelector candidateMethodSelector,
        CandidateInventoryRepository candidateInventoryRepository,
        IStaticAnalysisWorkspace? staticAnalysisWorkspace = null,
        IConstructorSignatureService? constructorSignatureService = null,
        TaskCatalog? tasks = null)
    {
        _context = context;
        _dbContext = dbContext;
        _candidateMethodSelector = candidateMethodSelector;
        _candidateInventoryRepository = candidateInventoryRepository;
        _staticAnalysisWorkspace = staticAnalysisWorkspace;
        _constructorSignatureService = constructorSignatureService ?? new ConstructorSignatureService();
        _tasks = tasks ?? TaskCatalog.BuiltIn;
    }

    public async Task<List<CandidateMethod>> SelectCandidateMethodsAsync(
        ExperimentConfig config,
        bool onlyEligible = false,
        int? experimentRunId = null,
        IReadOnlyList<ListedCandidate>? onlyThese = null,
        CancellationToken cancellationToken = default)
    {
        var task = _tasks.Get(config.Task);
        var flaky = task.WorksOn == SubjectKind.Method ? KnownFlakyTests.None : await LoadFlakyTestsAsync();
        var candidates = await task.FindCandidatesAsync(
            new CandidateSearch(config, _dbContext, _candidateMethodSelector, flaky), cancellationToken);
        var latestBaseline = await LoadLatestBaselineTestOutcomesAsync(cancellationToken);
        var inventory = new List<CandidateInventoryItem>();
        var enrichedCandidates = new List<EnrichedCandidateSelection>();
        var leftOut = new List<EnrichedCandidateSelection>();
        var callers = new BaselineCallers();
        var flakyTests = await FindFlakyTestsAsync(flaky, candidates, cancellationToken);

        for (var index = 0; index < candidates.Count; index++)
        {
            var candidate = candidates[index];
            if (candidate.LeftOutBecause != null)
            {
                inventory.Add(CreateInventoryItem(config, task, candidate, candidate.LeftOutBecause, latestBaseline));
                leftOut.Add(new EnrichedCandidateSelection(candidate, inventory[^1], string.Empty, index));
                continue;
            }

            var context = await GetMethodContextAsync(
                candidate.MemberId,
                null,
                candidate.SubjectKind == SubjectKind.Method ? null : candidate.ExistingTestMemberId,
                callers,
                cancellationToken);
            if (context == null) continue;

            if (candidate.SubjectKind == SubjectKind.Method)
            {
                candidate.ExistingTestMemberId = context.Method.ExistingTestMemberId;
                candidate.ExistingTestMethodName = context.Method.ExistingTestMethodName;
            }

            if (SelectionRules.IsUntested(candidate.ExistingTestMemberId != null, candidate.Gaps))
                candidate.GapGroup = GapGroup.Untested;

            candidate.TestState = context.Method.TestState;
            candidate.RecommendedAction = context.Method.RecommendedAction;
            candidate.TestStateReason = context.Method.TestStateReason;

            var inventoryItem = CreateInventoryItem(
                config,
                task,
                candidate,
                task.IneligibilityReason(new CandidateFacts(
                    candidate, latestBaseline.RunId, latestBaseline.OutcomeOf(candidate.ExistingTestMemberId),
                    config.CandidateGaps, context.FirstTestProblem,
                    flakyTests.Contains(candidate.ExistingTestMemberId ?? 0))),
                latestBaseline);
            AddContext(inventoryItem, context);
            inventory.Add(inventoryItem);

            enrichedCandidates.Add(new EnrichedCandidateSelection(
                candidate,
                inventoryItem,
                context.ContextEvidenceKind,
                index));
        }

        LogWithoutTest(inventory);
        var persistedInventory = await _candidateInventoryRepository.SaveSelectionAsync(
            experimentRunId, inventory, cancellationToken);
        foreach (var (enriched, saved) in enrichedCandidates.Concat(leftOut).OrderBy(x => x.StrategyRank)
                     .Zip(persistedInventory))
            enriched.Candidate.CandidateInventoryId = saved.Id;

        if (onlyThese != null)
            return await TakeListedAsync(
                task, onlyThese, [.. enrichedCandidates, .. leftOut], onlyEligible, cancellationToken);

        var eligibleCandidates = enrichedCandidates
            .Where(x => !onlyEligible || x.InventoryItem.IsExperimentEligible)
            .ToList();
        var orderedCandidates = await OrderCandidatesAsync(config, eligibleCandidates, cancellationToken);
        var chosen = Draw(config, orderedCandidates.Select(x => x.Candidate).ToList());
        _context.Project.Logger?.Information(
            "Selecting {Selected} of {Pool} {PoolKind} candidate(s).",
            chosen.Count,
            orderedCandidates.Count,
            onlyEligible ? "experiment-eligible" : "unfiltered");
        return chosen;
    }

    private async Task<KnownFlakyTests> LoadFlakyTestsAsync()
    {
        var flaky = await KnownFlakyTests.LoadAsync(_context);
        if (!flaky.WasLookedFor)
            _context.Project.Logger?.Warning(
                "Nobody knows which tests are flaky, because the repository has no saved image with check runs.");
        return flaky;
    }

    /// <summary>Which of the tests the check runs of the repository's image found to be flaky.</summary>
    private async Task<HashSet<int>> FindFlakyTestsAsync(
        KnownFlakyTests flaky, IReadOnlyList<CandidateMethod> candidates, CancellationToken cancellationToken)
    {
        if (flaky.IsEmpty) return [];
        var ids = candidates.Select(x => x.ExistingTestMemberId).OfType<int>().Distinct().ToList();
        var names = await (
                from test in _dbContext.Members.AsNoTracking()
                join type in _dbContext.Objects.AsNoTracking() on test.ObjectEntityId equals type.Id
                where EF.Parameter(ids).Contains(test.Id)
                select new { test.Id, test.Name, type.Signature, type.Namespace, TypeName = type.Name })
            .ToListAsync(cancellationToken);
        return names
            .Where(x => flaky.Contains(TypeId.FullName(x.Signature, x.Namespace, x.TypeName), x.Name))
            .Select(x => x.Id)
            .ToHashSet();
    }

    /// <summary>
    /// A method that tests run without a link to one of them isn't a method without tests. Its link is missing, and that can
    /// be a fault of TestMap's, so it is counted by itself.
    /// </summary>
    private void LogWithoutTest(IReadOnlyCollection<CandidateInventoryItem> inventory)
    {
        var untested = inventory.Count(x => x.GapGroup == GapGroup.Untested);
        var unlinked = inventory.Count(x =>
            x is { SubjectKind: SubjectKind.Method, ExistingTestMemberId: null, Gaps.Reached: true, GapGroup: not null });
        if (untested + unlinked > 0)
            _context.Project.Logger?.Information(
                "Methods that no test reaches: {Untested}. Methods with a gap that tests run, but without a link to a test: " +
                "{Unlinked}. The table candidate_inventory names them.",
                untested, unlinked);
    }

    /// <summary>
    /// Takes the first ones up to the limit, or as many of each group as the config asks for. A group that is too small
    /// isn't filled up with methods of another one, because the study would then have other groups than it asked for.
    /// </summary>
    private List<CandidateMethod> Draw(ExperimentConfig config, IReadOnlyList<CandidateMethod> ordered)
    {
        var limit = Math.Max(1, config.CandidateLimit);
        if (!config.CandidateGaps.HasNumbers)
        {
            var chosen = ordered.Take(limit).ToList();
            if (chosen.Any(x => x.GapGroup != null))
                _context.Project.Logger?.Information(
                    "Chosen: {Coverage} with a coverage gap, {Mutation} with only a mutation gap, {Untested} without a test.",
                    chosen.Count(x => x.GapGroup != GapGroup.Untested && x.Gaps?.Coverage == true),
                    chosen.Count(x => x.GapGroup != GapGroup.Untested && x.Gaps is { Coverage: not true, Mutation: true }),
                    chosen.Count(x => x.GapGroup == GapGroup.Untested));
            return chosen;
        }

        var left = new Dictionary<GapGroup, int>
        {
            [GapGroup.Coverage] = config.CandidateGaps.CoverageMethods ?? 0,
            [GapGroup.Mutation] = config.CandidateGaps.MutationMethods ?? 0,
            [GapGroup.Untested] = config.CandidateGaps.UntestedMethods ?? 0
        };
        var taken = ordered.Where(x => x.GapGroup is { } group && left[group]-- > 0).Take(limit).ToList();
        foreach (var (group, asked) in new[]
                 {
                     (GapGroup.Coverage, config.CandidateGaps.CoverageMethods),
                     (GapGroup.Mutation, config.CandidateGaps.MutationMethods),
                     (GapGroup.Untested, config.CandidateGaps.UntestedMethods)
                 })
        {
            if (asked == null) continue;
            var count = taken.Count(x => x.GapGroup == group);
            if (count == asked)
                _context.Project.Logger?.Information("Chosen from the group {Group}: {Count}.", group, count);
            else
                _context.Project.Logger?.Warning(
                    "Chosen from the group {Group}: {Count} of the {Asked} that the config asks for, so {Missing} are missing.",
                    group, count, asked, asked - count);
        }

        return taken;
    }

    /// <summary>Finds each candidate of the list among those that were looked at. The reasons of all that can't be used go in one message.</summary>
    private async Task<List<CandidateMethod>> TakeListedAsync(
        ITaskDefinition task,
        IReadOnlyList<ListedCandidate> listed,
        IReadOnlyList<EnrichedCandidateSelection> lookedAt,
        bool onlyEligible,
        CancellationToken cancellationToken)
    {
        var names = await ListedCandidates.LoadAsync(
            _dbContext, lookedAt.Select(x => x.Candidate).ToList(), cancellationToken);
        // A type that is declared twice in a file, for two frameworks, has the id twice.
        var byName = lookedAt
            .Zip(names)
            .GroupBy(x => (x.Second.Path, x.Second.Id), x => x.First)
            .ToDictionary(x => x.Key, x => x.OrderBy(y => y.Candidate.SubjectMemberId).First());
        var ids = listed.Select(x => x.Id).ToList();
        var inCode = (await _dbContext.Members.AsNoTracking()
                .Where(x => EF.Parameter(ids).Contains(x.Signature) && x.OriginKind == MemberOrigin.Baseline)
                .Select(x => x.Signature)
                .ToListAsync(cancellationToken))
            .ToHashSet(StringComparer.Ordinal);

        var taken = new List<CandidateMethod>(listed.Count);
        var problems = new List<string>();
        foreach (var method in listed)
        {
            var problem = !byName.TryGetValue((method.Path, method.Id), out var found)
                ? task.WorksOn is SubjectKind.Method or SubjectKind.Test && !inCode.Contains(method.Id)
                    ? "it isn't in the code."
                    : names.Any(x => x.Id == method.Id)
                        ? "it is in another file."
                        : task.NotFoundReason
                : onlyEligible && !found.InventoryItem.IsExperimentEligible
                    ? found.InventoryItem.IneligibilityReason
                    : null;
            if (problem == null) taken.Add(found!.Candidate);
            else problems.Add($"{method.Id} in {method.Path}: {problem}");
        }

        if (problems.Count > 0)
            throw new InvalidOperationException(
                $"{problems.Count} of the {listed.Count} candidate(s) in the saved list can't be used here, so no attempt was " +
                $"started:{string.Concat(problems.Select(x => $"\n  {x}"))}");

        _context.Project.Logger?.Information("Took the {Count} candidate(s) of the saved list.", taken.Count);
        return taken;
    }

    [Rule(RuleGroup.Selection, 4, "method-order", "Which of the methods come first?",
        Steps =
        [
            "**Random** (`CandidateCohort.Randomize`, on by default): an order made from the seed and the method's " +
            "own name, so the same commit always gives the same methods, and a higher limit keeps the ones that " +
            "were already chosen.",
            "**Otherwise** by the kind of link to their [example](#example-test): `Direct`, `Helper`, `Indirect`, " +
            "`Possible`, then methods without one. Within each, the order of `CandidateSelectionStrategy` holds."
        ],
        Notes =
        [
            "The first `CandidateLimit` methods are taken. With `CandidateGaps.CoverageMethods`, `MutationMethods` and " +
            "`UntestedMethods`, the first ones of each [group](#gap) are taken instead, as many as these say. A group that is " +
            "too small isn't filled up with methods of another one, and the log says how many are missing.",
            "A run that uses a saved list of methods (`CandidateCohort.Mode` is `Reuse`) takes the methods of that " +
            "list, in its order. If one of them can't be chosen, the run stops and says why.",
            "Only what the repository's own tests showed counts for the order, never what an attempt measured or wrote."
        ],
        Recorded = "`candidate_methods`")]
    private async Task<List<EnrichedCandidateSelection>> OrderCandidatesAsync(
        ExperimentConfig config,
        IReadOnlyList<EnrichedCandidateSelection> candidates,
        CancellationToken cancellationToken)
    {
        if (!ShouldRandomizeSelection(config))
            return candidates
                .OrderBy(x => GetContextSelectionPriority(x.ContextEvidenceKind))
                .ThenBy(x => x.StrategyRank)
                .ToList();

        var seed = config.CandidateCohort.RandomSeed ??
                   TestMap.Models.Configuration.Experiment.CandidateCohortConfig.DefaultRandomSeed;
        var identities = await LoadStableIdentitiesAsync(candidates, cancellationToken);
        _context.Project.Logger?.Information("The order of the candidates is random, with seed {Seed}.", seed);
        return candidates
            .OrderBy(x => BuildRandomOrderKey(seed, identities[x]), StringComparer.Ordinal)
            .ThenBy(x => x.Candidate.SubjectMemberId)
            .ToList();
    }

    // The order key uses only identity that survives re-mining the same commit (the member's
    // documentation id), never the database member id, so a fresh database, a resumed run, and
    // a later study all order the eligible set the same way. Each key depends on its own
    // candidate alone, so the first N of a larger eligible set is stable as members come and go.
    internal static string BuildRandomOrderKey(int seed, string stableIdentity)
    {
        var input = $"{seed}|{stableIdentity}";
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(input)));
    }

    internal static string BuildStableIdentity(string? documentationId, CandidateMethod candidate)
    {
        return !string.IsNullOrWhiteSpace(documentationId)
            ? documentationId
            : $"{candidate.MethodName}|{candidate.Signature}";
    }

    private async Task<Dictionary<EnrichedCandidateSelection, string>> LoadStableIdentitiesAsync(
        IReadOnlyList<EnrichedCandidateSelection> candidates,
        CancellationToken cancellationToken)
    {
        var memberIds = candidates.Select(x => x.Candidate.SubjectMemberId).OfType<int>().Distinct().ToList();
        var signatures = await _dbContext.Members.AsNoTracking()
            .Where(member => memberIds.Contains(member.Id))
            .Select(member => new { member.Id, member.Signature })
            .ToDictionaryAsync(member => member.Id, member => member.Signature, cancellationToken);

        return candidates.ToDictionary(
            x => x,
            x => x.Candidate.SubjectMemberId is { } id
                ? BuildStableIdentity(signatures.GetValueOrDefault(id), x.Candidate)
                : x.Candidate.SubjectName ?? string.Empty);
    }

    private static bool ShouldRandomizeSelection(ExperimentConfig config)
    {
        return config.CandidateCohort.Mode != TestMap.Models.Configuration.Experiment.CandidateCohortMode.Reuse &&
               config.CandidateCohort.Randomize;
    }

    private static int GetContextSelectionPriority(string evidenceKind)
    {
        return Enum.TryParse<ExampleKind>(evidenceKind, out var kind) ? (int)kind : int.MaxValue;
    }

    private async Task<LatestBaselineTestOutcomes> LoadLatestBaselineTestOutcomesAsync(
        CancellationToken cancellationToken)
    {
        // An attempt or the check of a single method is a run too, and newer. It says nothing about the other tests.
        var latestRun = await _dbContext.TestRuns
            .AsNoTracking()
            .Where(x => x.ReportRole == TestReportRole.RepositoryBaseline)
            .OrderByDescending(x => x.CreatedAt)
            .ThenByDescending(x => x.Id)
            .FirstOrDefaultAsync(cancellationToken);

        if (latestRun == null)
            return new LatestBaselineTestOutcomes(null, string.Empty, new Dictionary<int, string>());

        var results = await _dbContext.TestResults
            .AsNoTracking()
            .Where(x => x.TestRunId == latestRun.Id && x.MethodId != null)
            .ToListAsync(cancellationToken);

        return new LatestBaselineTestOutcomes(
            latestRun.Id,
            latestRun.RunId,
            results
                .GroupBy(x => x.MethodId!.Value)
                .ToDictionary(x => x.Key, x => AggregateOutcome(x.Select(result => result.Outcome).ToList())));
    }

    private static string AggregateOutcome(IReadOnlyCollection<string> outcomes)
    {
        if (outcomes.Count == 0) return string.Empty;

        if (outcomes.Any(IsFailingOutcome)) return "Failed";
        if (outcomes.All(x => string.Equals(x, "Passed", StringComparison.OrdinalIgnoreCase))) return "Passed";

        return outcomes.FirstOrDefault(x => !string.IsNullOrWhiteSpace(x)) ?? string.Empty;
    }

    private static bool IsFailingOutcome(string outcome)
    {
        return outcome.Equals("Failed", StringComparison.OrdinalIgnoreCase) ||
               outcome.Equals("Error", StringComparison.OrdinalIgnoreCase) ||
               outcome.Equals("Aborted", StringComparison.OrdinalIgnoreCase);
    }

    /// <param name="ineligibility">Why it can't be chosen. Empty when it can.</param>
    private CandidateInventoryItem CreateInventoryItem(
        ExperimentConfig config,
        ITaskDefinition task,
        CandidateMethod candidate,
        string ineligibility,
        LatestBaselineTestOutcomes latestBaseline)
    {
        return new CandidateInventoryItem
        {
            Task = task.Name,
            SubjectKind = candidate.SubjectKind,
            SubjectName = candidate.SubjectName,
            SubjectTestMemberIds = candidate.SubjectTestMemberIds,
            SourceMemberId = candidate.MemberId,
            ExistingTestMemberId = candidate.ExistingTestMemberId,
            SourceMethodName = candidate.MethodName,
            SourceMethodSignature = candidate.Signature,
            ExistingTestMethodName = candidate.ExistingTestMethodName ?? string.Empty,
            InitialCoverage = candidate.BaselineCoverage,
            Gaps = candidate.Gaps,
            GapGroup = candidate.GapGroup,
            ComplexityScore = candidate.ComplexityScore,
            SelectionStrategy = config.CandidateSelectionStrategy ??
                                _context.Project.Config.TestingConfig.GenerationConfig.TargetSelection.Strategy,
            IsExperimentEligible = ineligibility.Length == 0,
            IneligibilityReason = ineligibility,
            MetricDrivenScore = candidate.MetricDrivenScore,
            ExpectedMetricDelta = candidate.ExpectedMetricDelta,
            MetricGuardrailStatus = candidate.MetricGuardrailStatus,
            MetricSelectionReason = candidate.MetricSelectionReason,
            TestState = candidate.TestState,
            RecommendedAction = candidate.RecommendedAction,
            TestStateReason = candidate.TestStateReason,
            SelectionTime = candidate.SelectionTime == default ? DateTime.UtcNow : candidate.SelectionTime,
            BaselineTestRunId = latestBaseline.TestRunId
        };
    }

    private static void AddContext(CandidateInventoryItem item, CandidateMethodContext context)
    {
        item.SourceTestMappingId = context.SourceTestMappingId;
        item.ContextEvidenceKind = context.ContextEvidenceKind;
        item.ContextEvidenceSummary = context.ContextEvidenceSummary;
        item.AccessPathStrategy = ResolveInventoryAccessPathStrategy(context);
        item.TraceJson = BuildInventoryTraceJson(context);
    }

    private static string ResolveInventoryAccessPathStrategy(CandidateMethodContext context)
    {
        return context.Testability?.AccessPaths.FirstOrDefault()?.Strategy.ToString() ?? string.Empty;
    }

    private static string BuildInventoryTraceJson(CandidateMethodContext context)
    {
        var accessPath = context.Testability?.AccessPaths.FirstOrDefault();
        var mappingPath = context.Testability?.TestMappings.FirstOrDefault();
        object? accessPathSnapshot = accessPath == null
            ? null
            : new
            {
                accessPath.TargetMemberId,
                accessPath.EntrypointMemberId,
                accessPath.PathMemberIds,
                Strategy = accessPath.Strategy.ToString(),
                accessPath.IsLegalFromTest,
                accessPath.RequiresReflection,
                accessPath.Distance
            };
        object? mappingPathSnapshot = mappingPath == null
            ? null
            : new
            {
                mappingPath.TestMemberId,
                mappingPath.SourceMemberId,
                mappingPath.PathMemberIds,
                mappingPath.IsDirect,
                mappingPath.IsObservedByCoverage,
                mappingPath.IsObservedByMutation
            };
        var trace = new
        {
            context.Method.MemberId,
            context.Method.MethodName,
            EvidenceKind = context.ContextEvidenceKind,
            EvidenceSummary = context.ContextEvidenceSummary,
            TestMemberId = context.Method.ExistingTestMemberId,
            TestMethodName = context.Method.ExistingTestMethodName,
            AccessPath = accessPathSnapshot,
            MappingPath = mappingPathSnapshot,
            EvidenceStatuses = context.Testability?.EvidenceStatuses.Select(x => x.ToString()).ToList() ?? [],
            SetupBindings = context.Testability?.SetupBindings.Select(x => new
            {
                x.NeedId,
                x.NeedKind,
                x.RequiredType,
                x.BindingExpression,
                x.BindingKind,
                x.SourceMemberId,
                x.Reason,
                x.IsPreferred
            }).ToList() ?? []
        };

        return JsonSerializer.Serialize(trace);
    }

    public Task<CandidateMethodContext?> GetMethodContextAsync(
        int memberId,
        DateTime? baselineRecordedBefore = null,
        int? testMemberId = null,
        CancellationToken cancellationToken = default)
    {
        return GetMethodContextAsync(
            memberId, baselineRecordedBefore, testMemberId, new BaselineCallers(), cancellationToken);
    }

    private async Task<CandidateMethodContext?> GetMethodContextAsync(
        int memberId,
        DateTime? baselineRecordedBefore,
        int? testMemberId,
        BaselineCallers callers,
        CancellationToken cancellationToken)
    {
        var memberEntity = await _dbContext.Members
            .FirstOrDefaultAsync(x => x.Id == memberId, cancellationToken);

        if (memberEntity == null)
        {
            _context.Project.Logger?.Warning("Member {MemberId} not found", memberId);
            return null;
        }

        var sourceObjectEntity = await _dbContext.Objects
            .FirstOrDefaultAsync(x => x.Id == memberEntity.ObjectEntityId, cancellationToken);

        if (sourceObjectEntity == null)
        {
            _context.Project.Logger?.Warning("Containing object for member {MemberId} not found", memberId);
            return null;
        }

        var sourceFileEntity = await _dbContext.Files
            .FirstOrDefaultAsync(x => x.Id == sourceObjectEntity.FileId, cancellationToken);

        if (sourceFileEntity == null)
        {
            _context.Project.Logger?.Warning("File for object {ObjectId} not found", sourceObjectEntity.Id);
            return null;
        }

        var projectEntity = await _dbContext.CSharpProjects
            .FirstOrDefaultAsync(x => x.Id == sourceFileEntity.CSharpProjectId, cancellationToken);

        if (projectEntity == null)
        {
            _context.Project.Logger?.Warning("Project for file {FileId} not found", sourceFileEntity.Id);
            return null;
        }

        var solutionEntity = await _dbContext.CSharpSolutions
            .FirstOrDefaultAsync(x => x.Id == projectEntity.SolutionId, cancellationToken);

        if (solutionEntity == null)
        {
            _context.Project.Logger?.Warning("Solution for project {ProjectId} not found", projectEntity.Id);
            return null;
        }

        var coverageEntity = await _dbContext.MemberCoverages
            .Where(x => x.MemberId == memberId &&
                        x.AttributionStatus == "Mapped" &&
                        _dbContext.CoverageReports.Any(report =>
                            report.Id == x.CoverageReportId &&
                            report.MeasurementPolicyVersion == "coverage-integrity-v1" &&
                            report.ReportRole == TestReportRole.RepositoryBaseline &&
                            (baselineRecordedBefore == null || report.CreatedAt <= baselineRecordedBefore) &&
                            report.HasUsableCoverage))
            .OrderByDescending(x => x.CoverageReportId)
            .FirstOrDefaultAsync(cancellationToken);

        var latestCoverageReportId = coverageEntity?.CoverageReportId;
        // The get and the set of a property each have their own gaps, and can have one on the same line.
        var coverageGaps = latestCoverageReportId.HasValue
            ? (await _dbContext.CoverageGaps
                .Where(x => x.MemberCoverage!.MemberId == memberId &&
                            x.MemberCoverage.CoverageReportId == latestCoverageReportId.Value)
                .OrderBy(x => x.LineNumber)
                .ThenBy(x => x.GapKind)
                .ThenBy(x => x.Id)
                .ToListAsync(cancellationToken))
            .DistinctBy(x => (x.LineNumber, x.GapKind))
            .ToList()
            : [];

        var member = memberEntity.ToDomain();
        var sourceObject = sourceObjectEntity.ToDomain();
        var sourceFile = sourceFileEntity.ToDomain();
        var project = projectEntity.ToDomain();
        var solution = solutionEntity.ToDomain();
        var methodSignature = ExtractMethodSignature(member.FullString, member.Name);

        var memberVisibility = ResolveMemberVisibility(memberEntity, sourceObjectEntity.Kind);
        var testContext = await FindBestTestContextAsync(
            member.Id,
            member.Name,
            sourceObject,
            project,
            testMemberId,
            callers,
            cancellationToken);
        var firstTestProblem = string.Empty;
        if (testContext == null && testMemberId == null && !CanUseBootstrapStateFor(project.FilePath))
        {
            var places = callers.Places ??= await FirstTestPlaces.LoadAsync(
                _dbContext, baselineRecordedBefore, cancellationToken);
            var place = places.Find(project.Id, project.FilePath, sourceObject.Signature, out firstTestProblem);
            if (place != null)
                testContext = await BuildFirstTestContextAsync(
                    places, place, sourceFile, sourceObject, project, cancellationToken);
        }

        var testSignals = await GetReachableTestSignalCountAsync(memberId, callers, cancellationToken);
        var undetectedMutants = await GetUndetectedMutantsAsync(
            memberId,
            baselineRecordedBefore,
            cancellationToken);
        var exampleTestSmellCount = testContext?.ExampleTestMemberId is int exampleTestMemberId
            ? await GetTestSmellCountAsync(exampleTestMemberId, cancellationToken)
            : 0;
        var testAssessment = DetermineTestAssessment(
            testContext,
            testSignals,
            coverageEntity?.LineRate ?? 0.0,
            coverageGaps.Count,
            undetectedMutants.Count,
            exampleTestSmellCount);
        var evidenceStatuses = ResolveEvidenceStatuses(
            testContext,
            coverageEntity,
            undetectedMutants.Count);
        var testability = BuildSourceMemberTestability(
            member.Id,
            memberVisibility,
            testContext,
            evidenceStatuses);
        var accessPathSummary = BuildAccessPathSummary(testability, testContext);
        var constructorSignatures = await _constructorSignatureService.DescribeAsync(
            await TryResolveDocumentAsync(sourceFile.FilePath, solution.FilePath, cancellationToken),
            member.Name,
            member.Location.StartLineNumber,
            member.Location.EndLineNumber,
            member.FullString,
            sourceObject.FullString,
            cancellationToken);

        var candidateMethod = new CandidateMethod
        {
            MemberId = member.Id,
            MethodName = member.Name,
            SourceCode = member.FullString,
            Signature = methodSignature,
            ExistingTestMemberId = testContext?.ExampleTestMemberId,
            ExistingTestMethodName = testContext?.ExampleTestMethodName,
            BaselineCoverage = coverageEntity?.LineRate,
            ComplexityScore = coverageEntity?.Complexity ?? 0.0,
            TestState = testAssessment.TestState,
            RecommendedAction = testAssessment.RecommendedAction,
            TestStateReason = AppendContextMappingReason(testAssessment.Reason, testContext)
        };

        LogContextMapping(member, sourceObject, testContext);

        return new CandidateMethodContext
        {
            Method = candidateMethod,
            SourceTestMappingId = testContext?.SourceTestMappingId,
            MethodSignature = methodSignature,
            ContainingClass = sourceObject.FullString,
            ContainingType = TypeId.FullName(sourceObject.Signature, sourceObject.Namespace, sourceObject.Name),
            TestNamespace = ResolveTestNamespace(testContext, sourceObject.Namespace, project),
            TestClassName = ResolveTestClassName(testContext, sourceObject.Name),
            TestClassId = testContext?.TestClass.Signature ?? string.Empty,
            TestFilePath = ResolveTestFilePath(testContext, sourceFile.FilePath, sourceObject.Name, project),
            SourceFilePath = sourceFile.FilePath,
            SourceLocation = new CandidateSourceLocation
            {
                SourceFilePath = sourceFile.FilePath,
                StartLine = member.Location.StartLineNumber,
                EndLine = member.Location.EndLineNumber,
                StartPosition = member.Location.BodyStartPosition,
                EndPosition = member.Location.BodyEndPosition
            },
            TestLocation = testContext?.ExampleTestMemberLocation == null
                ? null
                : new CandidateTestLocation
                {
                    TestFilePath = testContext.TestFile.FilePath,
                    TestProjectPath = testContext.Project.FilePath,
                    StartLine = testContext.ExampleTestMemberLocation.StartLineNumber,
                    EndLine = testContext.ExampleTestMemberLocation.EndLineNumber
                },
            SourceProjectPath = project.FilePath,
            TestProjectPath = ResolveTestProjectPath(testContext, project),
            TargetBuildFramework = ResolveTargetBuildFramework(testContext?.Project, project),
            SolutionFilePath = solution.FilePath,
            ExampleTest = testContext?.ExampleTest ?? CreateFallbackExampleTest(member.Name,
                ResolveTestFramework(testContext, project)),
            TestClass = ResolveTestClassContents(testContext, sourceObject.Name, sourceObject.Namespace, project),
            TestFileContents = ResolveTestFileContents(testContext, sourceFile.FilePath, sourceObject.Name,
                sourceObject.Namespace, project),
            TestSupportContext = testContext?.SupportContext ??
                                 "No additional helper methods, setup hooks, or support members were discovered in the selected test file.",
            TestFramework = ResolveTestFramework(testContext, project),
            TestDependencies = ResolveTestDependencies(testContext, project),
            CoverageGapSummary = BuildCoverageGapSummary(coverageGaps),
            MutationSummary = BuildMutationSummary(undetectedMutants),
            ConstructorSignatures = constructorSignatures,
            ContextEvidenceKind = testContext?.EvidenceKind ?? "None",
            ContextEvidenceSummary = testContext?.EvidenceSummary ?? "No test context selected.",
            FirstTestProblem = firstTestProblem,
            Testability = testability,
            AccessPathSummary = accessPathSummary
        };
    }

    private static string ResolveTestClassName(TestContextCandidate? testContext, string sourceObjectName)
    {
        if (!string.IsNullOrWhiteSpace(testContext?.TestClass.Name)) return testContext.TestClass.Name;

        return $"{sourceObjectName}Tests";
    }

    private async Task<Document?> TryResolveDocumentAsync(
        string sourceFilePath,
        string solutionFilePath,
        CancellationToken cancellationToken)
    {
        if (_staticAnalysisWorkspace == null || string.IsNullOrWhiteSpace(solutionFilePath)) return null;

        try
        {
            var solution = await _staticAnalysisWorkspace.OpenSolutionAsync(solutionFilePath, cancellationToken);
            return RoslynAnalysisUtilities.FindDocumentByPath(solution, sourceFilePath);
        }
        catch (Exception ex)
        {
            _context.Project.Logger?.Warning(
                "Could not resolve Roslyn document for the constructor signatures. SourceFile={SourceFilePath}, Error={ErrorMessage}",
                sourceFilePath,
                ex.Message);
            return null;
        }
    }

    private string ResolveTestFilePath(
        TestContextCandidate? testContext,
        string sourceFilePath,
        string sourceObjectName,
        CSharpProjectModel sourceProject)
    {
        if (!string.IsNullOrWhiteSpace(testContext?.TestFile.FilePath)) return testContext.TestFile.FilePath;

        var testProjectPath = ResolveTestProjectPath(testContext, sourceProject);
        return FindFallbackTestFilePath(sourceFilePath, sourceObjectName, sourceProject.FilePath, testProjectPath);
    }

    private string ResolveTestProjectPath(TestContextCandidate? testContext, CSharpProjectModel sourceProject)
    {
        if (!string.IsNullOrWhiteSpace(testContext?.Project.FilePath)) return testContext.Project.FilePath;

        if (CanUseBootstrapStateFor(sourceProject.FilePath)) return _context.TestBootstrapState!.TestProjectPath;

        var preferredTestProject = _context.Project.Projects
            .Where(x => x.BuildMetadata.IsTestProject)
            .Where(x => x.SolutionId == sourceProject.SolutionId)
            .OrderByDescending(x => string.Equals(
                Path.GetDirectoryName(x.FilePath),
                Path.GetDirectoryName(sourceProject.FilePath),
                StringComparison.OrdinalIgnoreCase))
            .ThenBy(x => x.FilePath.Length)
            .FirstOrDefault();

        return preferredTestProject?.FilePath ?? sourceProject.FilePath;
    }

    private string ResolveTestClassContents(
        TestContextCandidate? testContext,
        string sourceObjectName,
        string sourceNamespace,
        CSharpProjectModel sourceProject)
    {
        if (!string.IsNullOrWhiteSpace(testContext?.TestClass.FullString)) return testContext.TestClass.FullString;

        var framework = ResolveTestFramework(testContext, sourceProject);
        var testNamespace = ResolveTestNamespace(testContext, sourceNamespace, sourceProject);
        var testClassName = ResolveTestClassName(testContext, sourceObjectName);
        return CreateFallbackTestClass(testNamespace, testClassName, framework);
    }

    private string ResolveTestFileContents(
        TestContextCandidate? testContext,
        string sourceFilePath,
        string sourceObjectName,
        string sourceNamespace,
        CSharpProjectModel sourceProject)
    {
        if (!string.IsNullOrWhiteSpace(testContext?.TestFileContents)) return testContext.TestFileContents;

        var testFilePath = ResolveTestFilePath(testContext, sourceFilePath, sourceObjectName, sourceProject);
        if (File.Exists(testFilePath)) return File.ReadAllText(testFilePath);

        return ResolveTestClassContents(testContext, sourceObjectName, sourceNamespace, sourceProject);
    }

    private string ResolveTestFramework(TestContextCandidate? testContext, CSharpProjectModel sourceProject)
    {
        if (CanUseBootstrapStateFor(sourceProject.FilePath)) return _context.TestBootstrapState!.Framework;
        if (testContext != null) return testContext.TestFramework;

        var testProjectPath = ResolveTestProjectPath(null, sourceProject);
        return DetermineTestFramework(
            null, null, _context.Project.Projects.FirstOrDefault(x => x.FilePath == testProjectPath));
    }

    private string ResolveTestDependencies(TestContextCandidate? testContext, CSharpProjectModel sourceProject)
    {
        if (!string.IsNullOrWhiteSpace(testContext?.Dependencies)) return testContext.Dependencies;

        if (CanUseBootstrapStateFor(sourceProject.FilePath)) return _context.TestBootstrapState!.Dependencies;

        return GetDefaultDependencies(ResolveTestFramework(testContext, sourceProject));
    }

    private bool CanUseBootstrapStateFor(string sourceProjectPath)
    {
        return _context.TestBootstrapState != null &&
               string.Equals(
                   Path.GetFullPath(_context.TestBootstrapState.SourceProjectPath),
                   Path.GetFullPath(sourceProjectPath),
                   StringComparison.OrdinalIgnoreCase);
    }

    private string ResolveTestNamespace(
        TestContextCandidate? testContext,
        string sourceNamespace,
        CSharpProjectModel sourceProject)
    {
        if (!string.IsNullOrWhiteSpace(testContext?.TestClass.Namespace)) return testContext.TestClass.Namespace;

        if (!string.IsNullOrWhiteSpace(sourceNamespace)) return $"{sourceNamespace}.Tests";

        var testProjectPath = ResolveTestProjectPath(testContext, sourceProject);
        return Path.GetFileNameWithoutExtension(testProjectPath)
            .Replace(".csproj", string.Empty, StringComparison.OrdinalIgnoreCase);
    }

    private static string BuildCoverageGapSummary(
        IReadOnlyCollection<Persistence.Ef.Entities.Coverage.CoverageGapEntity> coverageGaps)
    {
        if (coverageGaps.Count == 0) return "No line-level coverage gap data is available for this method.";

        var gapLines = coverageGaps
            .Select(gap =>
            {
                var kind = string.Equals(gap.GapKind, CoverageGapKind.PartialBranch.ToString(),
                    StringComparison.OrdinalIgnoreCase)
                    ? "partial branch"
                    : "uncovered line";
                var sourceText = string.IsNullOrWhiteSpace(gap.SourceText)
                    ? string.Empty
                    : $" - `{gap.SourceText}`";

                return
                    $"- Line {gap.LineNumber}: {kind}, hits={gap.Hits}{(string.IsNullOrWhiteSpace(gap.ConditionCoverage) ? string.Empty : $", condition={gap.ConditionCoverage}")}{sourceText}";
            })
            .Distinct()
            .Take(12);

        return "Coverage gaps to target:\n" + string.Join("\n", gapLines);
    }

    private static string BuildMutationSummary(IReadOnlyCollection<UndetectedMutant> mutants)
    {
        if (mutants.Count == 0) return "No surviving or no-coverage mutants are available for this method.";

        var mutantLines = mutants
            .Select(found =>
            {
                var (result, mutant, firstLine, tests) = found;
                var id = string.IsNullOrWhiteSpace(result.StrykerMutantId)
                    ? mutant.Id.ToString()
                    : result.StrykerMutantId;

                // Location: show single line or range (1-based for readability).
                var startLine = firstLine + mutant.StartLine + 1;
                var endLine   = firstLine + mutant.EndLine + 1;
                var location  = startLine == endLine
                    ? $"line {startLine}"
                    : $"lines {startLine}-{endLine}";

                var sb = new StringBuilder();
                sb.Append($"- Mutant {id}: {result.Status}, {mutant.MutatorName}, {location}");

                if (!string.IsNullOrWhiteSpace(mutant.OriginalCode))
                    sb.Append($"\n  before: `{mutant.OriginalCode}`");

                if (!string.IsNullOrWhiteSpace(mutant.Replacement))
                    sb.Append($"\n  after:  `{mutant.Replacement}`");

                if (!string.IsNullOrWhiteSpace(result.StatusReason))
                    sb.Append($"\n  reason: {result.StatusReason}");

                if (tests.Count > 0)
                    sb.Append($"\n  run by: {string.Join(", ", tests.Take(3))}" +
                              (tests.Count > 3 ? $" and {tests.Count - 3} more" : string.Empty));

                return sb.ToString();
            })
            .Distinct()
            .Take(12);

        return "Mutation evidence to target:\n" + string.Join("\n", mutantLines);
    }

    private async Task<int> GetReachableTestSignalCountAsync(
        int memberId,
        BaselineCallers callers,
        CancellationToken cancellationToken)
    {
        var invocationSignals = await (
                from invocation in _dbContext.Invocations
                join member in _dbContext.Members on invocation.MemberId equals member.Id
                where invocation.InvokedMemberId == memberId
                      && member.IsTestMember
                      && member.OriginKind == MemberOrigin.Baseline
                select invocation)
            .CountAsync(cancellationToken);

        var known = await LoadCallersAsync(callers, cancellationToken);
        var maxDepth = _context.Project.Config.TestingConfig.GenerationConfig.TargetSelection
            .MaxIndirectInvocationDepth;
        var reachableEntrypointIds = FindCallerPaths(memberId, known.All, maxDepth)
            .Keys
            .ToList();
        var indirectInvocationSignals = reachableEntrypointIds.Count == 0
            ? 0
            : await (
                    from invocation in _dbContext.Invocations
                    join member in _dbContext.Members on invocation.MemberId equals member.Id
                    where invocation.InvokedMemberId.HasValue &&
                          reachableEntrypointIds.Contains(invocation.InvokedMemberId.Value) &&
                          member.IsTestMember &&
                          member.OriginKind == MemberOrigin.Baseline
                    select invocation)
                .CountAsync(cancellationToken);

        return invocationSignals + indirectInvocationSignals;
    }

    /// <summary>
    /// Returns the undetected mutants of the latest repository baseline that covers the member.
    /// Attempts and targeted baselines record mutants for the same member, so mixing them in would
    /// show one arm the outcome of another.
    /// </summary>
    private async Task<List<UndetectedMutant>> GetUndetectedMutantsAsync(
        int memberId,
        DateTime? baselineRecordedBefore,
        CancellationToken cancellationToken)
    {
        var baseline = await _dbContext.MutationTestingReports
            .AsNoTracking()
            .Where(x => x.ReportRole == TestReportRole.RepositoryBaseline)
            .Where(x => baselineRecordedBefore == null || x.CreatedAt <= baselineRecordedBefore)
            .Where(x => _dbContext.MutantResults.Any(result =>
                result.MutationTestingReportId == x.Id && result.Mutant!.MemberId == memberId))
            .OrderByDescending(x => x.Id)
            .Select(x => new { x.Id, x.TestRunId })
            .FirstOrDefaultAsync(cancellationToken);
        if (baseline == null) return [];

        // One baseline run can write several reports, for example one per solution.
        var reportIds = _dbContext.MutationTestingReports
            .Where(x => x.Id == baseline.Id ||
                        (baseline.TestRunId != null &&
                         x.TestRunId == baseline.TestRunId &&
                         x.ReportRole == TestReportRole.RepositoryBaseline))
            .Select(x => x.Id);
        var results = await _dbContext.MutantResults
            .AsNoTracking()
            .Include(x => x.Mutant)
            .Where(x => x.Mutant!.MemberId == memberId && reportIds.Contains(x.MutationTestingReportId))
            .Where(x => x.Status == "Survived" || x.Status == "NoCoverage")
            .ToListAsync(cancellationToken);
        if (results.Count == 0) return [];

        var resultIds = results.Select(x => x.Id).ToList();
        var testsByResult = (await (
                from test in _dbContext.MutantTests
                join member in _dbContext.Members on test.TestMemberId equals member.Id
                join type in _dbContext.Objects on member.ObjectEntityId equals type.Id
                where resultIds.Contains(test.MutantResultId)
                select new { test.MutantResultId, member.Id, Name = type.Name + "." + member.Name })
            .ToListAsync(cancellationToken))
            .OrderBy(x => x.Id)
            .ToLookup(x => x.MutantResultId, x => x.Name);
        var firstLine = await _dbContext.Members
            .Where(x => x.Id == memberId)
            .Select(x => x.Location.StartLineNumber)
            .SingleAsync(cancellationToken);

        return results
            .OrderBy(x => x.Mutant!.StartLine)
            .ThenBy(x => x.StrykerMutantId)
            .Select(x => new UndetectedMutant(x, x.Mutant!, firstLine, testsByResult[x.Id].ToList()))
            .ToList();
    }

    /// <param name="FirstLine">The method's first line in the file, counted from 0.</param>
    /// <param name="Tests">The tests that ran the mutant and didn't notice it.</param>
    private sealed record UndetectedMutant(
        MutantResultEntity Result, MutantEntity Mutant, int FirstLine, IReadOnlyList<string> Tests);

    private Task<int> GetTestSmellCountAsync(int testMemberId, CancellationToken cancellationToken)
    {
        return _dbContext.TestSmells
            .AsNoTracking()
            .CountAsync(x => x.MemberId == testMemberId, cancellationToken);
    }

    private static CandidateTestAssessment DetermineTestAssessment(
        TestContextCandidate? testContext,
        int testSignals,
        double baselineCoverage,
        int coverageGapCount,
        int undetectedMutantCount,
        int exampleTestSmellCount)
    {
        if (testContext?.ExampleTestMemberId == null)
            return new CandidateTestAssessment(
                CandidateTestState.NoKnownTest,
                CandidateActionKind.GenerateNewTest,
                "No related baseline test was identified for this source method.");

        var weakQualitySignals = new List<string>();
        var extensionSignals = new List<string>();

        if (exampleTestSmellCount > 0) weakQualitySignals.Add($"test smell count={exampleTestSmellCount}");

        if (testSignals <= 0) weakQualitySignals.Add("no direct or indirect test signals were found");

        if (coverageGapCount > 0) extensionSignals.Add($"coverage gaps={coverageGapCount}");

        if (undetectedMutantCount > 0) extensionSignals.Add($"undetected mutants={undetectedMutantCount}");

        if (baselineCoverage < 0.99) extensionSignals.Add($"baseline coverage={baselineCoverage:P0}");

        if (weakQualitySignals.Count > 0)
            return new CandidateTestAssessment(
                CandidateTestState.NeedsTestImprovement,
                CandidateActionKind.ImproveExistingTest,
                "Existing test coverage was found, but the baseline suggests quality issues: " +
                string.Join(", ", weakQualitySignals) + ".");

        if (extensionSignals.Count > 0)
            return new CandidateTestAssessment(
                CandidateTestState.NeedsTestExtension,
                CandidateActionKind.ExtendExistingTestSuite,
                "Existing tests appear usable, but the baseline indicates additional scenarios are still missing: " +
                string.Join(", ", extensionSignals) + ".");

        return new CandidateTestAssessment(
            CandidateTestState.LikelySufficient,
            CandidateActionKind.Skip,
            "Existing tests appear sufficient for the current baseline signals.");
    }

    [Rule(RuleGroup.Selection, 5, "example-test", "Which test of a method is its example?",
        Steps =
        [
            "The kind of link decides first: a test that calls the method itself (`Direct`), then one that calls it " +
            "through code of the tests, such as a helper method or a fixture (`Helper`), then one that calls a " +
            "method of production code that calls it in turn (`Indirect`), then one that may call it (`Possible`).",
            "Among equal kinds the one with the fewest calls in between.",
            "Then the one that ran the largest part of the method's mutants in the baseline's mutation testing. A " +
            "test that Stryker's report says nothing about comes before one that ran none of them.",
            "Then the first by the compiler's id of the test."
        ],
        Notes =
        [
            "Only tests of the repository count, never one that an attempt wrote.",
            "A link is only possible when the call goes through an interface or a virtual method, and the code " +
            "doesn't say which of several classes it reaches.",
            "`MaxIndirectInvocationDepth` limits how many methods of production code can be in between.",
            "A method without such a test has no example. An experiment takes it only when it is " +
            "[untested](#untested-method) and the config asks for that."
        ],
        Recorded = "`candidate_inventory.context_evidence_kind`, `candidate_inventory.trace_json`")]
    private async Task<TestContextCandidate?> FindBestTestContextAsync(
        int sourceMemberId,
        string sourceMemberName,
        ObjectModel sourceObject,
        CSharpProjectModel sourceProject,
        int? onlyTestMemberId,
        BaselineCallers callers,
        CancellationToken cancellationToken)
    {
        var maxDepth = _context.Project.Config.TestingConfig.GenerationConfig.TargetSelection
            .MaxIndirectInvocationDepth;
        var known = await LoadCallersAsync(callers, cancellationToken);
        var surePaths = FindCallerPaths(sourceMemberId, known.Sure, maxDepth);
        var allPaths = FindCallerPaths(sourceMemberId, known.All, maxDepth);
        var reached = allPaths.Keys.Append(sourceMemberId).ToList();

        var links = await (
                from mapping in _dbContext.SourceTestMappings.AsNoTracking()
                join testMember in _dbContext.Members.AsNoTracking() on mapping.TestMemberId equals testMember.Id
                join testObject in _dbContext.Objects.AsNoTracking() on testMember.ObjectEntityId equals testObject.Id
                join testFile in _dbContext.Files.AsNoTracking() on testObject.FileId equals testFile.Id
                join testProject in _dbContext.CSharpProjects.AsNoTracking() on testFile.CSharpProjectId equals testProject.Id
                where EF.Parameter(reached).Contains(mapping.SourceMemberId)
                      && (onlyTestMemberId == null || mapping.TestMemberId == onlyTestMemberId)
                      // Attempt-time mappings persist alongside the baseline ones. Context comes only from
                      // the repository's own tests, never from a test an earlier attempt generated.
                      && testMember.OriginKind == MemberOrigin.Baseline
                      && testMember.IsTestMember
                      && testMember.Kind == "method"
                      && testObject.IsTestObject
                      && testProject.SolutionId == sourceProject.SolutionId
                select new
                {
                    mapping.Id,
                    mapping.SourceMemberId,
                    mapping.TestMemberId,
                    mapping.LinkKind,
                    mapping.PathLength,
                    mapping.MutantsReached,
                    testMember.Signature
                })
            .ToListAsync(cancellationToken);

        var best = links
            .Select(x =>
            {
                var isOwn = x.SourceMemberId == sourceMemberId;
                var path = isOwn ? [sourceMemberId] : surePaths.GetValueOrDefault(x.SourceMemberId);
                var isSure = path != null && x.LinkKind != LinkKind.Possible;
                path ??= allPaths[x.SourceMemberId];
                return new
                {
                    Link = x,
                    Path = path,
                    Kind = !isSure ? ExampleKind.Possible
                        : !isOwn ? ExampleKind.Indirect
                        : x.LinkKind == LinkKind.Direct ? ExampleKind.Direct
                        : ExampleKind.Helper,
                    Steps = x.PathLength + path.Count - 1,
                    // What the test ran of the method in between says nothing about this one.
                    Reached = isOwn ? x.MutantsReached : null
                };
            })
            .OrderBy(x => x.Kind)
            .ThenBy(x => x.Steps)
            .ThenByDescending(x => x.Reached ?? double.Epsilon)
            .ThenBy(x => x.Link.Signature, StringComparer.Ordinal)
            .ThenBy(x => x.Link.TestMemberId)
            .FirstOrDefault();
        if (best == null) return null;

        var row = await (
                from testMember in _dbContext.Members.AsNoTracking()
                join testObject in _dbContext.Objects.AsNoTracking() on testMember.ObjectEntityId equals testObject.Id
                join testFile in _dbContext.Files.AsNoTracking() on testObject.FileId equals testFile.Id
                join testProject in _dbContext.CSharpProjects.AsNoTracking() on testFile.CSharpProjectId equals testProject.Id
                where testMember.Id == best.Link.TestMemberId
                select new { testMember, testObject, testFile, testProject })
            .FirstAsync(cancellationToken);
        var mappingRow = await _dbContext.SourceTestMappings
            .AsNoTracking()
            .Include(x => x.TraceSteps)
            .FirstAsync(x => x.Id == best.Link.Id, cancellationToken);
        var entrypoint = await (
                from member in _dbContext.Members.AsNoTracking()
                join entrypointObject in _dbContext.Objects.AsNoTracking() on member.ObjectEntityId equals entrypointObject.Id
                where member.Id == best.Link.SourceMemberId
                select new { Member = member, entrypointObject.Kind })
            .FirstAsync(cancellationToken);

        var visibility = ResolveMemberVisibility(entrypoint.Member, entrypoint.Kind);
        var pathIds = mappingRow.TraceSteps
            .OrderBy(x => x.StepIndex)
            .Select(x => x.ToMemberId)
            .DefaultIfEmpty(best.Link.SourceMemberId)
            .Concat(best.Path.Skip(1))
            .ToList();
        var isDirectCall = best.Link.SourceMemberId == sourceMemberId;
        var accessPath = new AccessPath
        {
            TargetMemberId = sourceMemberId,
            EntrypointMemberId = pathIds[0],
            PathMemberIds = pathIds,
            Strategy = mappingRow.PathLength > 1 ? TestAccessStrategy.HelperMediatedPath
                : isDirectCall ? ResolveDirectAccessStrategy(visibility)
                : ResolveCallerPathStrategy(visibility),
            IsLegalFromTest = visibility is MemberVisibility.Public or MemberVisibility.Internal ||
                              (isDirectCall && visibility == MemberVisibility.Protected),
            RequiresReflection = false
        };
        var summary = isDirectCall
            ? mappingRow.Summary
            : $"{best.Kind}: test method '{row.testObject.Name}.{row.testMember.Name}' invokes entrypoint " +
              $"'{entrypoint.Member.Name}', which reaches source member '{sourceMemberName}' through invocation path " +
              $"{string.Join(" -> ", best.Path)}.";

        return await BuildTestContextAsync(
            new TestContextEvidenceRow(
                row.testMember,
                row.testObject,
                row.testFile,
                row.testProject,
                best.Kind.ToString(),
                summary,
                accessPath,
                pathIds)
            {
                SourceTestMappingId = mappingRow.Id
            },
            sourceObject.Name,
            cancellationToken);
    }

    private async Task<TestContextCandidate> BuildTestContextAsync(
        TestContextEvidenceRow evidence,
        string sourceObjectName,
        CancellationToken cancellationToken)
    {
        var testClass = evidence.TestObject.ToDomain();
        var testFile = evidence.TestFile.ToDomain();
        var testProject = evidence.TestProject.ToDomain();
        var testMembers = await _dbContext.Members
            .Where(x => x.ObjectEntityId == evidence.TestObject.Id && x.OriginKind == MemberOrigin.Baseline)
            .ToListAsync(cancellationToken);
        var testFramework = DetermineTestFramework(
            evidence.TestMember.TestFramework, testClass.TestFramework, testProject);
        var dependencies = BuildDependencies(testFile, testFramework);
        var testFileContents = await TryReadFileAsync(testFile.FilePath, cancellationToken)
                               ?? testClass.FullString;
        var supportContext = BuildSupportContext(testMembers, evidence.TestMember);

        return new TestContextCandidate(
            testClass,
            testFile,
            testProject)
        {
            ExampleTestMemberId = evidence.TestMember.Id,
            ExampleTestMethodName = evidence.TestMember.Name,
            ExampleTest = evidence.TestMember.FullString,
            ExampleTestMemberLocation = evidence.TestMember.Location,
            TestFramework = testFramework,
            Dependencies = dependencies,
            TestFileContents = testFileContents,
            SupportContext = supportContext,
            SupportBindings = DiscoverContextBindings(testMembers, evidence.TestMember, sourceObjectName),
            EvidenceKind = evidence.EvidenceKind,
            EvidenceSummary = evidence.EvidenceSummary,
            AccessPath = evidence.AccessPath,
            MappingPathMemberIds = evidence.PathMemberIds,
            SourceTestMappingId = evidence.SourceTestMappingId
        };
    }

    /// <summary>
    /// The context for the first test of a method. A test of the same project shows the style, and isn't linked to the method.
    /// </summary>
    private async Task<TestContextCandidate> BuildFirstTestContextAsync(
        FirstTestPlaces places,
        FirstTestPlace place,
        FileModel sourceFile,
        ObjectModel sourceObject,
        CSharpProjectModel sourceProject,
        CancellationToken cancellationToken)
    {
        var row = await (
                from testMember in _dbContext.Members.AsNoTracking()
                join testObject in _dbContext.Objects.AsNoTracking() on testMember.ObjectEntityId equals testObject.Id
                join testFile in _dbContext.Files.AsNoTracking() on testObject.FileId equals testFile.Id
                join testProject in _dbContext.CSharpProjects.AsNoTracking() on testFile.CSharpProjectId equals testProject.Id
                where testMember.Id == place.ExampleTestMemberId
                select new { testMember, testObject, testFile, testProject })
            .FirstAsync(cancellationToken);
        var example = await BuildTestContextAsync(
            new TestContextEvidenceRow(
                row.testMember, row.testObject, row.testFile, row.testProject, "None",
                place.IsInTestClass
                    ? "No test of this method is known. Its first one goes into the class that tests other methods of its type."
                    : "No test of this method is known. Its first one gets a file of its own.",
                null, []),
            sourceObject.Name,
            cancellationToken);
        example = example with
        {
            ExampleTestMemberId = null,
            ExampleTestMethodName = null,
            ExampleTestMemberLocation = null,
            ExampleTest = $"No test of this method is known. This test of the same project shows the style:\n\n{example.ExampleTest}"
        };
        if (place.IsInTestClass) return example;

        var testNamespace = string.Join('.', (sourceObject.Namespace.Length > 0
                ? $"{sourceObject.Namespace}.Tests"
                : Path.GetFileNameWithoutExtension(example.Project.FilePath))
            .Split('.').Select(ToIdentifier));
        var name = ToIdentifier(sourceObject.Name);
        var (path, className) = places.FindFreeName(
            example.Project.Id,
            FindFallbackTestFilePath(sourceFile.FilePath, name, sourceProject.FilePath, example.Project.FilePath),
            testNamespace,
            $"{name}Tests");
        // The file of the example can use a second framework, and then "Assert" would mean both.
        var others = new[] { "xUnit", "NUnit", "MSTest", "TUnit" }.Except([example.TestFramework]).Select(UsingOf).ToList();
        var usings = string.Join(
            Environment.NewLine,
            (example.Dependencies ?? string.Empty).Split(Environment.NewLine).Where(x => !others.Contains(x)));
        var text = CreateFallbackTestClass(testNamespace, className, example.TestFramework, usings);
        return example with
        {
            Dependencies = usings,
            TestClass = new ObjectModel(
                [], [], new Models.Code.Location(0, 0, 0, 0), @namespace: testNamespace, name: className, kind: "class",
                fullString: text, isTestObject: true, testFramework: example.TestFramework),
            TestFile = new FileModel(example.TestFile.UsingStatements, example.Project.Id, path),
            // An earlier method of the same run can have put its test there already.
            TestFileContents = await TryReadFileAsync(path, cancellationToken) ?? text,
            SupportContext = null,
            SupportBindings = []
        };
    }

    private static string ToIdentifier(string text)
    {
        var name = new string(text.Select(x => char.IsLetterOrDigit(x) || x == '_' ? x : '_').ToArray());
        return name.Length == 0 || char.IsDigit(name[0]) ? $"_{name}" : name;
    }

    private static async Task<string?> TryReadFileAsync(string path, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path)) return null;

        return await File.ReadAllTextAsync(path, cancellationToken);
    }

    private static string AppendContextMappingReason(string reason, TestContextCandidate? testContext)
    {
        var contextReason = testContext == null
            ? "Context mapping: no test context selected."
            : $"Context mapping: {testContext.EvidenceKind}; {testContext.EvidenceSummary}";

        return string.IsNullOrWhiteSpace(reason)
            ? contextReason
            : $"{reason} {contextReason}";
    }

    private void LogContextMapping(
        MemberModel sourceMember,
        ObjectModel sourceObject,
        TestContextCandidate? testContext)
    {
        _context.Project.Logger?.Information(
            "Generation context mapping: SourceMemberId={SourceMemberId}, Source={SourceNamespace}.{SourceClass}.{SourceMethod}, ExistingTestMemberId={TestMemberId}, Test={TestNamespace}.{TestClass}.{TestMethod}, EvidenceKind={EvidenceKind}, EvidenceSummary={EvidenceSummary}",
            sourceMember.Id,
            sourceObject.Namespace,
            sourceObject.Name,
            sourceMember.Name,
            testContext?.ExampleTestMemberId,
            testContext?.TestClass.Namespace,
            testContext?.TestClass.Name,
            testContext?.ExampleTestMethodName,
            testContext?.EvidenceKind ?? "None",
            testContext?.EvidenceSummary ?? "No test context selected.");
    }

    private static string ExtractMethodSignature(string sourceCode, string methodName)
    {
        if (string.IsNullOrWhiteSpace(sourceCode)) return $"public void {methodName}()";

        var lines = sourceCode.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var signature = lines.FirstOrDefault(line =>
            line.Contains(methodName, StringComparison.Ordinal) &&
            line.Contains('('));

        return signature ?? $"public void {methodName}()";
    }

    private static string FindFallbackTestFilePath(
        string sourceFilePath,
        string sourceObjectName,
        string sourceProjectPath,
        string testProjectPath)
    {
        var sourceProjectDirectory = Path.GetDirectoryName(sourceProjectPath) ?? string.Empty;
        var testProjectDirectory = Path.GetDirectoryName(testProjectPath) ?? sourceProjectDirectory;
        var sourceDirectory = Path.GetDirectoryName(sourceFilePath) ?? sourceProjectDirectory;
        var relativeDirectory = string.Empty;

        try
        {
            relativeDirectory = Path.GetRelativePath(sourceProjectDirectory, sourceDirectory);
        }
        catch
        {
            relativeDirectory = string.Empty;
        }

        if (string.Equals(relativeDirectory, ".", StringComparison.Ordinal)) relativeDirectory = string.Empty;

        var directory = string.IsNullOrWhiteSpace(relativeDirectory)
            ? testProjectDirectory
            : Path.Combine(testProjectDirectory, relativeDirectory);
        var fileName = Path.GetFileNameWithoutExtension(sourceFilePath);
        var testFileName = string.IsNullOrWhiteSpace(fileName) ? $"{sourceObjectName}Tests.cs" : $"{fileName}Tests.cs";
        return Path.Combine(directory, testFileName);
    }

    private static string ResolveTargetBuildFramework(CSharpProjectModel? testProject, CSharpProjectModel sourceProject)
    {
        // Bootstrap mode may inject a runtime test project that is not present in the analysis database yet.
        var selectedProject = testProject ?? sourceProject;
        return selectedProject.BuildMetadata.DefaultBuildTarget;
    }

    /// <summary>
    /// The framework of the test that serves as the example, else the one of its class, else the only one that the test
    /// project uses. Empty when none is known: a guess would ask for a test that can't compile.
    /// </summary>
    private static string DetermineTestFramework(
        string? exampleFramework, string? classFramework, CSharpProjectModel? testProject)
    {
        if (!string.IsNullOrWhiteSpace(exampleFramework)) return exampleFramework;
        if (!string.IsNullOrWhiteSpace(classFramework)) return classFramework;
        return testProject?.BuildMetadata.TestFrameworks is [var only] ? only : string.Empty;
    }

    private static string BuildDependencies(FileModel testFile, string framework)
    {
        var dependencies = testFile.UsingStatements
            .Where(x => !string.IsNullOrWhiteSpace(x))
            .Select(x => x.Trim())
            .Distinct(StringComparer.Ordinal)
            .ToList();

        if (UsingOf(framework) is { } frameworkUsing && !dependencies.Contains(frameworkUsing, StringComparer.Ordinal))
            dependencies.Insert(0, frameworkUsing);

        return string.Join(Environment.NewLine, dependencies);
    }

    private static string? UsingOf(string framework)
    {
        return framework switch
        {
            "xUnit" => "using Xunit;",
            "NUnit" => "using NUnit.Framework;",
            "MSTest" => "using Microsoft.VisualStudio.TestTools.UnitTesting;",
            "TUnit" => "using TUnit.Core;",
            _ => null
        };
    }

    private static string CreateFallbackExampleTest(string methodName, string framework)
    {
        var (attribute, signature, assertion) = framework switch
        {
            "xUnit" => ("[Fact]", "public void", "Assert.NotNull(result);"),
            "NUnit" => ("[Test]", "public void", "Assert.That(result, Is.Not.Null);"),
            "MSTest" => ("[TestMethod]", "public void", "Assert.IsNotNull(result);"),
            "TUnit" => ("[Test]", "public async Task", "await Assert.That(result).IsNotNull();"),
            _ => (string.Empty, string.Empty, string.Empty)
        };
        if (attribute.Length == 0) return "No example, because the project's test framework isn't known.";

        return $@"
{attribute}
{signature} {methodName}_Example()
{{
    // Arrange
    var sut = new SystemUnderTest();

    // Act
    var result = sut.DoSomething();

    // Assert
    {assertion}
}}";
    }

    private static string CreateFallbackTestClass(
        string testNamespace, string testClassName, string framework, string? dependencies = null)
    {
        var classAttribute = framework switch
        {
            "MSTest" => "[TestClass]",
            "NUnit" => "[TestFixture]",
            _ => string.Empty
        };

        return $@"
{(string.IsNullOrWhiteSpace(dependencies) ? GetDefaultDependencies(framework) : dependencies)}

namespace {testNamespace};

{classAttribute}
public class {testClassName}
{{
}}".Trim();
    }

    private static string GetDefaultDependencies(string framework)
    {
        const string always = "using System;";
        return UsingOf(framework) is { } frameworkUsing ? frameworkUsing + Environment.NewLine + always : always;
    }

    private static string BuildSupportContext(
        IReadOnlyCollection<Persistence.Ef.Entities.Code.MemberEntity> members,
        Persistence.Ef.Entities.Code.MemberEntity? selectedExample)
    {
        var helperMembers = members
            .Where(x => !x.IsGenerated)
            .Where(x => x.OriginKind == TestMap.Models.Code.MemberOrigin.Baseline)
            .Where(x => x.Id != selectedExample?.Id)
            .Where(x =>
                !x.IsTestMember ||
                x.Name.Contains("SetUp", StringComparison.OrdinalIgnoreCase) ||
                x.Name.Contains("Setup", StringComparison.OrdinalIgnoreCase) ||
                x.Name.Contains("Initialize", StringComparison.OrdinalIgnoreCase) ||
                x.Name.Contains("Fixture", StringComparison.OrdinalIgnoreCase))
            .Select(x => $"// {x.Kind} {x.Name}\n{x.FullString}")
            .Distinct(StringComparer.Ordinal)
            .Take(6)
            .ToList();

        return helperMembers.Count == 0
            ? "No additional helper methods, setup hooks, or support members were discovered in the selected test file."
            : string.Join("\n\n", helperMembers);
    }

    private sealed record TestContextCandidate(
        ObjectModel TestClass,
        FileModel TestFile,
        CSharpProjectModel Project)
    {
        public int? ExampleTestMemberId { get; init; }
        public string? ExampleTestMethodName { get; init; }
        public string? ExampleTest { get; init; }
        public Models.Code.Location? ExampleTestMemberLocation { get; init; }
        public string TestFramework { get; init; } = string.Empty;
        public string? Dependencies { get; init; }
        public string? TestFileContents { get; init; }
        public string? SupportContext { get; init; }
        public string EvidenceKind { get; init; } = "None";
        public string EvidenceSummary { get; init; } = string.Empty;
        public AccessPath? AccessPath { get; init; }
        public IReadOnlyList<int> MappingPathMemberIds { get; init; } = [];
        public IReadOnlyList<ContextBinding> SupportBindings { get; init; } = [];
        public int? SourceTestMappingId { get; init; }
    }

    /// <summary>
    /// Loads who calls whom in the baseline, the first time a method needs it. The other methods of the same
    /// selection use it again, since nothing saves calls in between.
    /// </summary>
    private async Task<Callers> LoadCallersAsync(
        BaselineCallers callers,
        CancellationToken cancellationToken)
    {
        if (callers.Known is { } known) return known;

        var calls = await (
                from invocation in _dbContext.Invocations.AsNoTracking()
                join caller in _dbContext.Members.AsNoTracking() on invocation.MemberId equals caller.Id
                where invocation.InvokedMemberId.HasValue && caller.OriginKind == MemberOrigin.Baseline
                select new
                {
                    Caller = invocation.MemberId, Invoked = invocation.InvokedMemberId!.Value, invocation.LinkKind
                })
            .ToListAsync(cancellationToken);
        var all = calls.Where(x => x.Caller != x.Invoked).ToLookup(x => x.LinkKind == LinkKind.Possible);
        return callers.Known = new Callers(
            ByInvoked(all[false].Select(x => (x.Caller, x.Invoked))),
            ByInvoked(all.SelectMany(x => x).Select(x => (x.Caller, x.Invoked))));

        static Dictionary<int, List<int>> ByInvoked(IEnumerable<(int Caller, int Invoked)> calls)
        {
            return calls
                .GroupBy(x => x.Invoked)
                .ToDictionary(x => x.Key, x => x.Select(call => call.Caller).Distinct().OrderBy(id => id).ToList());
        }
    }

    private static IReadOnlyDictionary<int, IReadOnlyList<int>> FindCallerPaths(
        int targetMemberId,
        IReadOnlyDictionary<int, List<int>> callersByInvokedMemberId,
        int maxDepth)
    {
        var pathsByEntrypoint = new Dictionary<int, IReadOnlyList<int>>();
        var queue = new Queue<IReadOnlyList<int>>();
        queue.Enqueue([targetMemberId]);

        while (queue.Count > 0)
        {
            var currentPath = queue.Dequeue();
            var currentMemberId = currentPath[0];
            var currentDepth = currentPath.Count - 1;
            if (currentDepth >= maxDepth) continue;

            if (!callersByInvokedMemberId.TryGetValue(currentMemberId, out var callers)) continue;

            foreach (var callerMemberId in callers)
            {
                if (currentPath.Contains(callerMemberId)) continue;

                var path = new[] { callerMemberId }.Concat(currentPath).ToList();
                if (callerMemberId != targetMemberId &&
                    (!pathsByEntrypoint.TryGetValue(callerMemberId, out var existingPath) ||
                     path.Count < existingPath.Count))
                    pathsByEntrypoint[callerMemberId] = path;

                queue.Enqueue(path);
            }
        }

        return pathsByEntrypoint;
    }

    private static SourceMemberTestability BuildSourceMemberTestability(
        int sourceMemberId,
        MemberVisibility visibility,
        TestContextCandidate? testContext,
        IReadOnlyList<TestEvidenceStatus> evidenceStatuses)
    {
        var mappingPath = testContext?.MappingPathMemberIds.Count > 0
            ? testContext.MappingPathMemberIds
            : [sourceMemberId];
        var mappings = testContext?.ExampleTestMemberId is int testMemberId
            ?
            [
                new TestMappingPath
                {
                    TestMemberId = testMemberId,
                    SourceMemberId = sourceMemberId,
                    PathMemberIds = mappingPath,
                    IsDirect = testContext.EvidenceKind == nameof(ExampleKind.Direct),
                    IsObservedByCoverage = evidenceStatuses.Contains(TestEvidenceStatus.ObservedCovered),
                    IsObservedByMutation = evidenceStatuses.Contains(TestEvidenceStatus.ObservedMutationExercised)
                }
            ]
            : Array.Empty<TestMappingPath>();
        var accessPaths = testContext?.AccessPath == null
            ? Array.Empty<AccessPath>()
            : [testContext.AccessPath];

        return new SourceMemberTestability
        {
            SourceMemberId = sourceMemberId,
            Visibility = visibility,
            TestMappings = mappings,
            AccessPaths = accessPaths,
            EvidenceStatuses = evidenceStatuses,
            SetupBindings = testContext?.SupportBindings.Count > 0
                ? testContext.SupportBindings
                : BuildContextBindings(testContext)
        };
    }

    private static IReadOnlyList<ContextBinding> BuildContextBindings(TestContextCandidate? testContext)
    {
        if (testContext == null || string.IsNullOrWhiteSpace(testContext.SupportContext)) return [];

        var bindings = new List<ContextBinding>();
        var lines = testContext.SupportContext
            .Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        foreach (var line in lines.Take(6))
        {
            if (!line.Contains("builder", StringComparison.OrdinalIgnoreCase) &&
                !line.Contains("factory", StringComparison.OrdinalIgnoreCase) &&
                !line.Contains("helper", StringComparison.OrdinalIgnoreCase) &&
                !line.Contains("create", StringComparison.OrdinalIgnoreCase) &&
                !line.Contains("setup", StringComparison.OrdinalIgnoreCase) &&
                !line.Contains("fixture", StringComparison.OrdinalIgnoreCase))
                continue;

            bindings.Add(new ContextBinding
            {
                NeedId = $"support:{bindings.Count + 1}",
                NeedKind = "ExistingTestSupport",
                BindingExpression = line,
                BindingKind = "HelperOrFixture",
                Reason = "Existing test support context mentions a helper, fixture, factory, builder, create, or setup member.",
                IsPreferred = true
            });
        }

        return bindings;
    }

    private static bool IsLikelyTestSupportMember(Persistence.Ef.Entities.Code.MemberEntity member)
    {
        var name = member.Name ?? string.Empty;
        var source = member.FullString ?? string.Empty;

        return name.Contains("helper", StringComparison.OrdinalIgnoreCase) ||
               name.Contains("factory", StringComparison.OrdinalIgnoreCase) ||
               name.Contains("builder", StringComparison.OrdinalIgnoreCase) ||
               name.Contains("build", StringComparison.OrdinalIgnoreCase) ||
               name.Contains("setup", StringComparison.OrdinalIgnoreCase) ||
               name.Contains("fixture", StringComparison.OrdinalIgnoreCase) ||
               name.Contains("create", StringComparison.OrdinalIgnoreCase) ||
               source.Contains("helper", StringComparison.OrdinalIgnoreCase) ||
               source.Contains("factory", StringComparison.OrdinalIgnoreCase) ||
               source.Contains("builder", StringComparison.OrdinalIgnoreCase) ||
               source.Contains("build", StringComparison.OrdinalIgnoreCase) ||
               source.Contains("setup", StringComparison.OrdinalIgnoreCase) ||
               source.Contains("fixture", StringComparison.OrdinalIgnoreCase);
    }

    private static IReadOnlyList<ContextBinding> DiscoverContextBindings(
        IReadOnlyCollection<Persistence.Ef.Entities.Code.MemberEntity> testMembers,
        Persistence.Ef.Entities.Code.MemberEntity? selectedExample,
        string sourceObjectName)
    {
        var bindings = new List<ContextBinding>();
        foreach (var member in testMembers
                     .Where(x => !x.IsGenerated)
                     .Where(x => x.OriginKind == TestMap.Models.Code.MemberOrigin.Baseline)
                     .Where(x => x.Id != selectedExample?.Id)
                     .OrderByDescending(x => IsPreferredSupportMember(x, sourceObjectName))
                     .ThenBy(x => GetSupportBindingRank(x))
                     .ThenBy(x => x.Name))
        {
            var binding = CreateContextBinding(member, bindings.Count + 1, sourceObjectName);
            if (binding != null) bindings.Add(binding);
            if (bindings.Count >= 12) break;
        }

        return bindings;
    }

    private static ContextBinding? CreateContextBinding(
        Persistence.Ef.Entities.Code.MemberEntity member,
        int index,
        string sourceObjectName)
    {
        var kind = (member.Kind ?? string.Empty).Trim();
        var name = member.Name ?? string.Empty;
        var bindingKind = ResolveSupportBindingKind(member, sourceObjectName);
        if (bindingKind == null) return null;

        return new ContextBinding
        {
            NeedId = $"support:{index}",
            NeedKind = ResolveSupportNeedKind(bindingKind),
            RequiredType = ResolveSupportRequiredType(member, bindingKind, sourceObjectName),
            BindingExpression = FormatSupportBindingExpression(member),
            BindingKind = bindingKind,
            SourceMemberId = member.Id,
            Reason = ResolveSupportReason(member, bindingKind, sourceObjectName),
            IsPreferred = IsPreferredSupportMember(member, sourceObjectName)
        };
    }

    private static string? ResolveSupportBindingKind(
        Persistence.Ef.Entities.Code.MemberEntity member,
        string sourceObjectName)
    {
        var kind = (member.Kind ?? string.Empty).Trim();
        var name = member.Name ?? string.Empty;
        if (IsSetupMember(member)) return "SetupMethod";
        if (kind.Equals("constructor", StringComparison.OrdinalIgnoreCase)) return "Constructor";
        if (kind.Equals("field", StringComparison.OrdinalIgnoreCase)) return "Field";
        if (kind.Equals("property", StringComparison.OrdinalIgnoreCase)) return "Property";
        if (!kind.Equals("method", StringComparison.OrdinalIgnoreCase)) return null;

        if (name.Contains("builder", StringComparison.OrdinalIgnoreCase)) return "Builder";
        if (name.Contains("build", StringComparison.OrdinalIgnoreCase)) return "Builder";
        if (name.Contains("factory", StringComparison.OrdinalIgnoreCase)) return "Factory";
        if (name.Contains("create", StringComparison.OrdinalIgnoreCase)) return "Factory";
        if (name.Contains("fixture", StringComparison.OrdinalIgnoreCase)) return "Fixture";
        if (name.Contains("helper", StringComparison.OrdinalIgnoreCase)) return "Helper";

        var returnType = ExtractReturnType(member);
        if (IsCompatibleSupportType(returnType, sourceObjectName)) return "CompatibleReturn";

        return null;
    }

    private static string ResolveSupportNeedKind(string bindingKind)
    {
        return bindingKind switch
        {
            "Constructor" => "FixtureConstruction",
            "SetupMethod" => "LifecycleSetup",
            "Field" or "Property" => "ReusableState",
            "Builder" or "Factory" or "Fixture" or "Helper" or "CompatibleReturn" => "ExistingTestSupport",
            _ => "ExistingTestSupport"
        };
    }

    private static string? ResolveSupportRequiredType(
        Persistence.Ef.Entities.Code.MemberEntity member,
        string bindingKind,
        string sourceObjectName)
    {
        if (bindingKind == "Constructor") return sourceObjectName;

        return member.Kind.Equals("method", StringComparison.OrdinalIgnoreCase)
            ? ExtractReturnType(member)
            : ExtractDeclaredType(member);
    }

    private static string ResolveSupportReason(
        Persistence.Ef.Entities.Code.MemberEntity member,
        string bindingKind,
        string sourceObjectName)
    {
        var type = ResolveSupportRequiredType(member, bindingKind, sourceObjectName);
        var compatible = IsCompatibleSupportType(type, sourceObjectName)
            ? " It appears compatible with the source object type."
            : string.Empty;
        return $"Discovered {bindingKind} support member '{member.Name}' from the selected test class.{compatible}";
    }

    private static string FormatSupportBindingExpression(Persistence.Ef.Entities.Code.MemberEntity member)
    {
        var summary = (member.FullString ?? string.Empty)
            .Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .FirstOrDefault();
        return string.IsNullOrWhiteSpace(summary)
            ? $"{member.Kind} {member.Name}"
            : summary;
    }

    private static int GetSupportBindingRank(Persistence.Ef.Entities.Code.MemberEntity member)
    {
        return ResolveSupportBindingKind(member, string.Empty) switch
        {
            "Constructor" => 0,
            "SetupMethod" => 1,
            "Field" => 2,
            "Property" => 3,
            "Builder" => 4,
            "Factory" => 5,
            "Fixture" => 6,
            "Helper" => 7,
            "CompatibleReturn" => 8,
            _ => 99
        };
    }

    private static bool IsPreferredSupportMember(
        Persistence.Ef.Entities.Code.MemberEntity member,
        string sourceObjectName)
    {
        var bindingKind = ResolveSupportBindingKind(member, sourceObjectName);
        if (bindingKind == null) return false;
        if (bindingKind is "Constructor" or "SetupMethod" or "Field" or "Property") return true;

        var requiredType = ResolveSupportRequiredType(member, bindingKind, sourceObjectName);
        return IsCompatibleSupportType(requiredType, sourceObjectName) ||
               IsLikelyTestSupportMember(member);
    }

    private static bool IsSetupMember(Persistence.Ef.Entities.Code.MemberEntity member)
    {
        return member.Name.Contains("setup", StringComparison.OrdinalIgnoreCase) ||
               member.Name.Contains("initialize", StringComparison.OrdinalIgnoreCase) ||
               member.Attributes.Any(x =>
                   x.Contains("SetUp", StringComparison.OrdinalIgnoreCase) ||
                   x.Contains("TestInitialize", StringComparison.OrdinalIgnoreCase) ||
                   x.Contains("OneTimeSetUp", StringComparison.OrdinalIgnoreCase));
    }

    private static bool IsCompatibleSupportType(string? typeName, string sourceObjectName)
    {
        if (string.IsNullOrWhiteSpace(typeName) || string.IsNullOrWhiteSpace(sourceObjectName)) return false;

        var normalizedType = NormalizeTypeName(typeName);
        var normalizedSource = NormalizeTypeName(sourceObjectName);
        return string.Equals(normalizedType, normalizedSource, StringComparison.OrdinalIgnoreCase) ||
               normalizedType.EndsWith($".{normalizedSource}", StringComparison.OrdinalIgnoreCase) ||
               normalizedType.Contains($"<{normalizedSource}>", StringComparison.OrdinalIgnoreCase);
    }

    private static string? ExtractReturnType(Persistence.Ef.Entities.Code.MemberEntity member)
    {
        if (!member.Kind.Equals("method", StringComparison.OrdinalIgnoreCase)) return null;

        var signature = ExtractSignaturePrefix(member);
        var nameIndex = signature.IndexOf(member.Name, StringComparison.Ordinal);
        if (nameIndex <= 0) return null;

        var prefix = signature[..nameIndex].Trim();
        var tokens = prefix.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Where(x => !IsModifierToken(x))
            .ToList();
        return tokens.LastOrDefault(x => !x.StartsWith("[", StringComparison.Ordinal));
    }

    private static string? ExtractDeclaredType(Persistence.Ef.Entities.Code.MemberEntity member)
    {
        var signature = ExtractSignaturePrefix(member);
        var nameIndex = signature.IndexOf(member.Name, StringComparison.Ordinal);
        if (nameIndex <= 0) return null;

        var prefix = signature[..nameIndex].Trim();
        var tokens = prefix.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Where(x => !IsModifierToken(x))
            .ToList();
        return tokens.LastOrDefault(x => !x.StartsWith("[", StringComparison.Ordinal));
    }

    private static string ExtractSignaturePrefix(Persistence.Ef.Entities.Code.MemberEntity member)
    {
        var source = member.FullString ?? string.Empty;
        var firstLine = source
            .Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .FirstOrDefault() ?? string.Empty;
        var parenIndex = firstLine.IndexOf('(');
        var equalsIndex = firstLine.IndexOf('=');
        var terminatorIndex = new[] { parenIndex, equalsIndex }
            .Where(x => x >= 0)
            .DefaultIfEmpty(firstLine.Length)
            .Min();
        return firstLine[..terminatorIndex].Trim();
    }

    private static string NormalizeTypeName(string typeName)
    {
        var normalized = typeName
            .Replace("?", string.Empty, StringComparison.Ordinal)
            .Replace("[]", string.Empty, StringComparison.Ordinal)
            .Trim();
        var genericTickIndex = normalized.IndexOf('`');
        if (genericTickIndex > 0) normalized = normalized[..genericTickIndex];
        return normalized;
    }

    private static bool IsModifierToken(string token)
    {
        return token is
            "public" or "private" or "protected" or "internal" or
            "static" or "readonly" or "volatile" or "async" or
            "sealed" or "override" or "virtual" or "abstract" or
            "extern" or "unsafe" or "new" or "partial";
    }

    private static IReadOnlyList<TestEvidenceStatus> ResolveEvidenceStatuses(
        TestContextCandidate? testContext,
        Persistence.Ef.Entities.Coverage.MemberCoverageEntity? coverage,
        int undetectedMutantCount)
    {
        var statuses = new List<TestEvidenceStatus>();
        if (testContext?.ExampleTestMemberId != null)
        {
            statuses.Add(testContext.EvidenceKind == nameof(ExampleKind.Direct)
                ? TestEvidenceStatus.DirectlyMappedToTest
                : TestEvidenceStatus.IndirectlyMappedToTest);
        }

        if (coverage == null)
        {
            statuses.Add(TestEvidenceStatus.EvidenceUnavailable);
        }
        else if (coverage.LinesCovered > 0 || coverage.LineRate > 0.0)
        {
            statuses.Add(TestEvidenceStatus.ObservedCovered);
        }
        else
        {
            statuses.Add(TestEvidenceStatus.ObservedUntested);
        }

        if (undetectedMutantCount > 0) statuses.Add(TestEvidenceStatus.ObservedMutationExercised);

        return statuses.Distinct().ToList();
    }

    private static string BuildAccessPathSummary(
        SourceMemberTestability testability,
        TestContextCandidate? testContext)
    {
        var evidence = string.Join(", ", testability.EvidenceStatuses);
        if (testability.AccessPaths.Count == 0)
            return $"Access: no legal access path resolved. Visibility={testability.Visibility}; evidence={evidence}.";

        var accessPath = testability.AccessPaths[0];
        var path = string.Join(" -> ", accessPath.PathMemberIds);
        var testMapping = testContext?.ExampleTestMethodName == null
            ? "No mapped example test."
            : $"Mapped example test: {testContext.ExampleTestMethodName}.";
        return
            $"Access: strategy={accessPath.Strategy}; visibility={testability.Visibility}; " +
            $"entrypointMemberId={accessPath.EntrypointMemberId}; targetMemberId={accessPath.TargetMemberId}; " +
            $"path={path}; legalFromTest={accessPath.IsLegalFromTest}; requiresReflection={accessPath.RequiresReflection}; " +
            $"evidence={evidence}. {testMapping}";
    }

    private static MemberVisibility ResolveMemberVisibility(
        Persistence.Ef.Entities.Code.MemberEntity member,
        string objectKind)
    {
        return MemberVisibilityResolver.Resolve(member.Modifiers, member.FullString, objectKind);
    }

    internal static TestAccessStrategy ResolveDirectAccessStrategy(MemberVisibility visibility)
    {
        return visibility switch
        {
            MemberVisibility.Public => TestAccessStrategy.DirectPublicCall,
            MemberVisibility.Internal => TestAccessStrategy.DirectInternalCall,
            MemberVisibility.Protected => TestAccessStrategy.ProtectedSubclassHarness,
            _ => TestAccessStrategy.NotReasonablyTestable
        };
    }

    private static TestAccessStrategy ResolveCallerPathStrategy(MemberVisibility visibility)
    {
        return visibility switch
        {
            MemberVisibility.Public => TestAccessStrategy.PublicCallerPath,
            MemberVisibility.Internal => TestAccessStrategy.InternalCallerPath,
            MemberVisibility.Protected => TestAccessStrategy.ProtectedSubclassHarness,
            _ => TestAccessStrategy.Unknown
        };
    }

    /// <summary>
    /// The callers of each member in the baseline. It lasts for one selection and no longer: an attempt adds calls.
    /// </summary>
    private sealed class BaselineCallers
    {
        public Callers? Known { get; set; }

        /// <summary>Loaded when a method turns out to have no test.</summary>
        public FirstTestPlaces? Places { get; set; }
    }

    /// <summary>How the example of a method was found. The better one comes first.</summary>
    private enum ExampleKind
    {
        Direct,
        Helper,

        /// <summary>The test calls another method of production code that calls this one.</summary>
        Indirect,
        Possible
    }

    /// <param name="All">Also calls that may go to another method.</param>
    private sealed record Callers(IReadOnlyDictionary<int, List<int>> Sure, IReadOnlyDictionary<int, List<int>> All);

    private sealed record TestContextEvidenceRow(
        Persistence.Ef.Entities.Code.MemberEntity TestMember,
        Persistence.Ef.Entities.Code.ObjectEntity TestObject,
        Persistence.Ef.Entities.Code.FileEntity TestFile,
        Persistence.Ef.Entities.Code.CSharpProjectEntity TestProject,
        string EvidenceKind,
        string EvidenceSummary,
        AccessPath? AccessPath,
        IReadOnlyList<int> PathMemberIds)
    {
        public int? SourceTestMappingId { get; init; }
    }

    private sealed record CandidateTestAssessment(
        CandidateTestState TestState,
        CandidateActionKind RecommendedAction,
        string Reason);

    private sealed record LatestBaselineTestOutcomes(
        int? TestRunId,
        string RunId,
        IReadOnlyDictionary<int, string> OutcomesByTestMemberId)
    {
        /// <returns>How the test ended. Empty without a test, or when it isn't in the results.</returns>
        public string OutcomeOf(int? testMemberId)
        {
            return testMemberId is { } id ? OutcomesByTestMemberId.GetValueOrDefault(id, string.Empty) : string.Empty;
        }
    }

    private sealed record EnrichedCandidateSelection(
        CandidateMethod Candidate,
        CandidateInventoryItem InventoryItem,
        string ContextEvidenceKind,
        int StrategyRank);
}
