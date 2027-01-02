using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using TestMap.App;
using TestMap.Experiments.Measurement;
using TestMap.Experiments.Reporting;
using TestMap.Experiments.Selection;
using TestMap.Experiments.Tasks;
using TestMap.Experiments.Workspace;
using TestMap.Generation;
using TestMap.Generation.Agents;
using TestMap.Models.AgentTools;
using TestMap.Models.Code;
using TestMap.Models.Configuration;
using TestMap.Models.Configuration.AiProviders;
using TestMap.Models.Configuration.Experiment;
using TestMap.Models.Configuration.Testing.Generation;
using TestMap.Models.Experiment;
using TestMap.Models.Targets;
using TestMap.Models.Testing;
using TestMap.Persistence.Ef;
using TestMap.Persistence.Ef.Repositories.AgentTools;
using TestMap.Persistence.Ef.Repositories.Experiment;
using TestMap.Persistence.Ef.Repositories.Testing;
using TestMap.Rules;
using TestMap.Services.TestExecution.Images;
using TestMap.Services.Configuration;
using TestMap.Services.RepoOperations;
using TestMap.Services.StaticAnalysis;
using TestMap.Services.StaticAnalysis.Assertions;
using TestMap.Services.TestExecution;
using ExperimentTestExecution = TestMap.Models.Experiment.TestExecution;

namespace TestMap.Experiments.Execution;

public class ExperimentOrchestrationService : IExperimentOrchestrationService
{
    private readonly ProjectContext _context;
    private readonly TestMap.Models.Configuration.TestMapConfig _config;
    private readonly IMethodSelectionService _methodSelection;
    private readonly ExperimentRunRepository _experimentRunRepo;
    private readonly ExperimentMatrixWorkItemRepository _workItemRepo;
    private readonly CandidateMethodRepository _candidateMethodRepo;
    private readonly CandidateListService _candidateLists;
    private readonly GenerationAttemptRepository _attemptRepo;
    private readonly IGenerationExperimentMatrixGenerator _matrixGenerator;
    private readonly BuildTestService _buildTestService;
    private readonly IExperimentResumeService _resumeService;
    private readonly IExperimentResultsWriter _resultsWriter;
    private readonly ProjectArtifactCleanupService _artifactCleanupService;
    private readonly TestMapDbContext _dbContext;
    private readonly DockerToolRunner _dockerToolRunner;
    private readonly IAgentToolEnvironmentResolver _agentToolEnvironmentResolver;
    private readonly ToolAttemptRepository _toolAttemptRepo;
    private readonly ITargetedBaselineService _targetedBaselineService;
    private readonly IPatchMeasurementService _patchMeasurement;
    private readonly IAttemptMetricComparisonService _metricComparison;
    private readonly ModelPatchWriterFactory _models;

    private readonly RollbackWorkspaceService _workspace;
    private readonly IWorkspaceIntegrityService _workspaceIntegrity;
    private readonly TestAssertionStrengthRepository _assertionStrengthRepository;
    private readonly AssertionStrengthAnalyzer _assertionStrengthAnalyzer;
    private readonly ICandidateBaselineStore _candidateBaselineStore;
    private readonly TaskCatalog _tasks;
    private ExperimentConfig? _activeExperimentConfig;
    private ITaskDefinition _activeTask;
    private readonly Dictionary<int, TestChange?> _changes = [];
    private KnownFlakyTests? _flakyTests;
    private int? _activeExperimentRunId;

    // Baseline test smells and metrics as they stood at the pinned commit, keyed by test member
    // id. Captured before any attempt runs; see CaptureBaselineSnapshotAsync.
    private readonly Dictionary<int, string> _baselineSmellSnapshot = new();
    private readonly Dictionary<int, MemberCodeMetricColumns?> _baselineMetricSnapshot = new();

    public ExperimentOrchestrationService(
        ProjectContext context,
        TestMap.Models.Configuration.TestMapConfig config,
        IMethodSelectionService methodSelection,
        ExperimentRunRepository experimentRunRepo,
        ExperimentMatrixWorkItemRepository workItemRepo,
        CandidateMethodRepository candidateMethodRepo,
        CandidateListService candidateLists,
        GenerationAttemptRepository attemptRepo,
        IGenerationExperimentMatrixGenerator matrixGenerator,
        BuildTestService buildTestService,
        IExperimentResumeService resumeService,
        IExperimentResultsWriter resultsWriter,
        ProjectArtifactCleanupService artifactCleanupService,
        TestMapDbContext dbContext,
        DockerToolRunner dockerToolRunner,
        IAgentToolEnvironmentResolver agentToolEnvironmentResolver,
        ToolAttemptRepository toolAttemptRepo,
        ITargetedBaselineService targetedBaselineService,
        IPatchMeasurementService patchMeasurement,
        IAttemptMetricComparisonService metricComparison,
        ModelPatchWriterFactory models,
        RollbackWorkspaceService workspace,
        IWorkspaceIntegrityService workspaceIntegrity,
        TestAssertionStrengthRepository assertionStrengthRepository,
        ICandidateBaselineStore? candidateBaselineStore = null,
        TaskCatalog? tasks = null)
    {
        _context = context;
        _tasks = tasks ?? TaskCatalog.BuiltIn;
        _activeTask = _tasks.Get(new ExperimentConfig().Task);
        _candidateBaselineStore = candidateBaselineStore ?? new InMemoryCandidateBaselineStore();
        _config = config;
        _methodSelection = methodSelection;
        _experimentRunRepo = experimentRunRepo;
        _workItemRepo = workItemRepo;
        _candidateMethodRepo = candidateMethodRepo;
        _candidateLists = candidateLists;
        _attemptRepo = attemptRepo;
        _matrixGenerator = matrixGenerator;
        _buildTestService = buildTestService;
        _resumeService = resumeService;
        _resultsWriter = resultsWriter;
        _artifactCleanupService = artifactCleanupService;
        _dbContext = dbContext;
        _dockerToolRunner = dockerToolRunner;
        _agentToolEnvironmentResolver = agentToolEnvironmentResolver;
        _toolAttemptRepo = toolAttemptRepo;
        _targetedBaselineService = targetedBaselineService;
        _patchMeasurement = patchMeasurement;
        _metricComparison = metricComparison;
        _models = models;
        _workspace = workspace;
        _workspaceIntegrity = workspaceIntegrity;
        _assertionStrengthRepository = assertionStrengthRepository;
        _assertionStrengthAnalyzer =
            new AssertionStrengthAnalyzer(AssertionPatternCatalog.ForProject(context.Project));
    }

    public async Task<ExperimentRun> RunExperimentAsync(
        ExperimentConfig config,
        CancellationToken cancellationToken = default)
    {
        try
        {
            RequireImage();
            return await RunWithImageAsync(config, cancellationToken);
        }
        finally
        {
            await _buildTestService.ReleaseImageAsync();
        }
    }

    private void RequireImage()
    {
        try
        {
            _buildTestService.RequireImage();
        }
        catch (InvalidOperationException problem)
        {
            // The pipeline only names the kind of an error, and this one says what to do.
            _context.Project.Logger?.Error("{Problem}", problem.Message);
            throw;
        }
    }

    private async Task<ExperimentRun> RunWithImageAsync(ExperimentConfig config, CancellationToken cancellationToken)
    {
        _activeExperimentConfig = config;
        _activeTask = ExperimentConfigurationValidator.ValidateMatrixSettings(config, _tasks);
        config.Task = _activeTask.Name;
        ExperimentResultsWriter.RequireCurrentColumns(ResolveResultsFilePath(config));
        CandidateListService.PrepareConfiguration(config);
        // Held for the whole run. If the process dies mid-attempt, the next start finds the marker
        // unheld and knows the workspace's uncommitted changes are that attempt's leftovers.
        using var workspaceInUse = ExperimentWorkspaceMarker.Hold(_context.Project.DirectoryPath);
        await _workspace.EnsureWorkspaceReadyAsync(cancellationToken);
        var revision = _context.MaterializedRevision is { Status: MaterializationStatus.Available, ResolvedCommit: not null } materialized
            ? materialized
            : throw new InvalidOperationException("Measured experiments require an available pinned repository revision.");
        // A missing or unusable list stops the run here, before anything is measured.
        var savedList = config.CandidateCohort.Mode == CandidateCohortMode.Reuse
            ? await _candidateLists.ReadAsync(config, GetRepositoryIdentity(), GetCommitHash(), cancellationToken)
            : null;
        if (config.CandidateCohort.Mode == CandidateCohortMode.Create)
            _candidateLists.RequireNoList(config, GetRepositoryIdentity(), GetCommitHash());
        var startIntegrity = await WatchCheckout(_activeExperimentRunId).RequireAsync(
                IntegrityCheckpoint.ExperimentStart, null, cancellationToken);
        // What a repair is told isn't measured, but attempts under two settings don't belong in one experiment either.
        var measuredWith = await _buildTestService.DescribeMeasurementAsync() +
                           $"; repairs-see-scores={(RepairsSeeScores ? "yes" : "no")}";
        if (config.Resume.Enabled && ConfiguredResumeGroup is { } resumeGroup)
        {
            var started = await RequireSameTaskAsync(
                resumeGroup, GetRepositoryIdentity(), GetCommitHash(), _activeTask, cancellationToken);
            savedList = await RequireSameListAsync(config, resumeGroup, started, savedList, cancellationToken);
            await RequireSameMeasurementAsync(
                resumeGroup, GetRepositoryIdentity(), GetCommitHash(), _activeTask, measuredWith, cancellationToken);
        }

        _artifactCleanupService.CleanupProjectDirectory(false);
        var experimentStopwatch = Stopwatch.StartNew();

        _context.Project.Logger?.Information("=== Starting Experiment Run ===");
        _context.Project.Logger?.Information("Task: {Task}, which works on a {SubjectKind}", _activeTask.Name, _activeTask.WorksOn);
        _context.Project.Logger?.Information($"Providers: {string.Join(", ", config.IncludeProviders)}");
        _context.Project.Logger?.Information($"Budget Modes: {string.Join(", ", config.BudgetModes)}");
        _context.Project.Logger?.Information($"Approaches: {string.Join(", ", config.Approaches)}");
        _context.Project.Logger?.Information(
            $"Candidate selection override: {config.CandidateSelectionStrategy?.ToString() ?? "<global>"}");
        _context.Project.Logger?.Information($"Candidate limit: {config.CandidateLimit}");

        var experimentRun = new ExperimentRun
        {
            Name = $"Experiment_{DateTime.UtcNow:yyyyMMdd_HHmmss}",
            ConfigurationJson = JsonSerializer.Serialize(config),
            StartedAt = DateTime.UtcNow,
            RulesVersion = TaskVersions.For(_activeTask),
            Task = _activeTask.Name,
            CandidateSelectionStrategy = config.CandidateSelectionStrategy?.ToString()
                                         ?? string.Empty,
            CandidateLimit = config.CandidateLimit,
            ExperimentSeriesId = config.ExperimentSeriesId ?? string.Empty,
            ResultsFilePath = ResolveResultsFilePath(config),
            Status = "Running",
            TargetId = revision.TargetId,
            RepositoryIdentity = revision.RepositoryIdentity,
            RequestedCommit = revision.RequestedCommit,
            ResolvedCommit = revision.ResolvedCommit!,
            TargetManifestSha256 = revision.ManifestSha256,
            TargetSourceSha256 = revision.SourceSha256,
            MaterializedAtUtc = revision.MaterializedAtUtc?.UtcDateTime,
            WorkspaceIntegrityStatus = startIntegrity.Status.ToString(),
            ProvenancePolicyVersion = revision.PolicyVersion
        };

        experimentRun.Id = await _experimentRunRepo.InsertAsync(experimentRun, cancellationToken);
        _activeExperimentRunId = experimentRun.Id;

        try
        {
            var repositoryIdentity = GetRepositoryIdentity();
            var commitHash = GetCommitHash();
            DateTime? baselineRecordedBefore = null;

            var candidateMethods = await LoadResumedCandidatesAsync(
                config,
                ResolveResumeGroupId(experimentRun),
                repositoryIdentity,
                commitHash,
                cancellationToken);
            if (candidateMethods.Count > 0)
                // The resumed run has just measured a baseline of its own. Prompts keep using the
                // one the group started from, so arms that already ran stay comparable.
                baselineRecordedBefore = (await _experimentRunRepo.GetByIdAsync(
                    candidateMethods[0].ExperimentRunId, cancellationToken))?.StartedAt;
            else
                candidateMethods = await _methodSelection.SelectCandidateMethodsAsync(
                    config,
                    onlyEligible: true,
                    experimentRun.Id,
                    savedList?.List.Candidates,
                    cancellationToken);

            // An experiment that found nothing to work on has no list.
            if (savedList == null && (candidateMethods.Count > 0 || config.CandidateCohort.Mode == CandidateCohortMode.Create))
                savedList = await _candidateLists.CreateAsync(
                    config, repositoryIdentity, commitHash, candidateMethods, experimentRun.Name, cancellationToken);

            if (savedList != null)
            {
                experimentRun.CandidateList = savedList.Label;
                experimentRun.CandidateListSha256 = savedList.Sha256;
                await _experimentRunRepo.UpdateAsync(experimentRun, cancellationToken);
                _context.Project.Logger?.Information(
                    "Using the list {List} with checksum {Sha256}.", savedList.Label, savedList.Sha256);
            }
            _context.Project.Logger?.Information($"Selected {candidateMethods.Count} candidate(s)");

            foreach (var method in candidateMethods)
            {
                method.ExperimentRunId = experimentRun.Id;
                method.Id = await _candidateMethodRepo.InsertAsync(method, cancellationToken);
            }

            await CaptureBaselineSnapshotAsync(candidateMethods, cancellationToken);

            var matrix = new GenerationExperimentMatrix();
            if (config.Evaluation.TestMap.Enabled)
            {
                var arms = GetLlmArmsToTest(config);
                matrix = _matrixGenerator.Generate(config, arms);
                _context.Project.Logger?.Information("Expanded {MatrixCount} experiment matrix item(s).", matrix.Items.Count);
            }

            var configuredTools = ResolveConfiguredTools(config);
            var toolAvailabilityPlan = new AgentToolAvailabilityPlan();
            if (config.Evaluation.Tools.Enabled)
                toolAvailabilityPlan = await EnsureToolAvailabilityAsync(config, configuredTools, cancellationToken);

            var contextsByCandidateId = await ResolveCandidateContextsAsync(
                candidateMethods,
                baselineRecordedBefore,
                cancellationToken);
            var targetedBaselinesByCandidateId = await PrepareCandidateBaselinesAsync(
                experimentRun.Id,
                ResolveResumeGroupId(experimentRun),
                repositoryIdentity,
                commitHash,
                candidateMethods,
                contextsByCandidateId,
                config.Evaluation.TestMap.Enabled || toolAvailabilityPlan.ExecutableTools.Count > 0,
                measuredWith,
                cancellationToken);

            foreach (var candidateMethod in candidateMethods)
            {
                _context.Project.Logger?.Information($"\n--- Method: {candidateMethod.MethodName} ---");

                if (!contextsByCandidateId.TryGetValue(candidateMethod.Id, out var methodContext))
                {
                    _context.Project.Logger?.Warning($"Could not get context for method {candidateMethod.MethodName}");
                    continue;
                }

                var matrixApproaches = matrix.Items.Select(x => x.Approach).Distinct().ToList();
                if (config.Evaluation.TestMap.Enabled &&
                    matrixApproaches.Count > 0 &&
                    matrixApproaches.All(x =>
                        x != TestGenerationApproach.Deletion && _models.GetApproach(x).ShouldSkipGeneration(methodContext)))
                {
                    _context.Project.Logger?.Information(
                        "Skipping method {MethodName} because every matrix generation approach marked it as skip.",
                        candidateMethod.MethodName);
                    continue;
                }

                if (!targetedBaselinesByCandidateId.TryGetValue(candidateMethod.Id, out var targetedBaseline) ||
                    !targetedBaseline.Usable)
                {
                    _context.Project.Logger?.Warning(
                        "Skipping method {MethodName} in both lanes because its shared targeted baseline is unusable: {Reason}",
                        candidateMethod.MethodName,
                        targetedBaseline?.SkipReason ?? "No targeted baseline was prepared for this candidate.");
                    continue;
                }

                candidateMethod.ExistingTestMemberId = methodContext.Method.ExistingTestMemberId;
                candidateMethod.ExistingTestMethodName = methodContext.Method.ExistingTestMethodName;

                if (config.Evaluation.TestMap.Enabled)
                    foreach (var matrixItem in matrix.Items)
                        await ExecuteTestMapMatrixItemAsync(
                            experimentRun,
                            candidateMethod,
                            methodContext,
                            matrixItem,
                            targetedBaseline.TestRunId,
                            cancellationToken);

                if (config.Evaluation.Tools.Enabled)
                    await ExecuteToolEvaluationAsync(
                        experimentRun,
                        candidateMethod,
                        methodContext,
                        toolAvailabilityPlan,
                        targetedBaseline,
                        cancellationToken);
            }

            var finalIntegrity = await WatchCheckout(_activeExperimentRunId).RequireAsync(
                IntegrityCheckpoint.PreResultsPublication, null, cancellationToken);
            experimentStopwatch.Stop();
            experimentRun.CompletedAt = DateTime.UtcNow;
            experimentRun.Status = "Completed";
            experimentRun.WorkspaceIntegrityStatus = finalIntegrity.Status.ToString();
            await _experimentRunRepo.UpdateAsync(experimentRun, cancellationToken);

            _context.Project.Logger?.Information(
                $"\n=== Experiment Complete in {experimentStopwatch.Elapsed.TotalSeconds:F2}s ===");

            return experimentRun;
        }
        catch (Exception ex)
        {
            _context.Project.Logger?.Error(ex, "Experiment failed.");
            experimentStopwatch.Stop();
            experimentRun.CompletedAt = DateTime.UtcNow;
            experimentRun.Status = "Failed";
            await _experimentRunRepo.UpdateAsync(experimentRun, cancellationToken);
            throw;
        }
        finally
        {
            await JoinResultsAsync(experimentRun);
        }
    }

    private bool RepairsSeeScores => _config.TestingConfig.GenerationConfig.ShowScoresInRepairs ?? false;

    /// <summary>The attempts are done and saved, so a results file that can't be written now is no reason to fail.</summary>
    private async Task JoinResultsAsync(ExperimentRun experimentRun)
    {
        try
        {
            await _resultsWriter.JoinAsync(experimentRun);
        }
        catch (Exception problem) when (problem is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            var path = ExperimentResultsWriter.ResolvePath(experimentRun);
            _context.Project.Logger?.Error(
                "The results of this repository could not be added to {Path}: {Problem} They are in {Folder}, and the next " +
                "experiment with this results file adds them.",
                path, problem.Message, ExperimentResultsWriter.ResolvePartsFolder(path));
        }
    }

    /// <summary>
    /// Returns the candidates a resumed run must continue with, or an empty list when there is
    /// nothing to resume and candidates should be selected as usual.
    /// </summary>
    /// <remarks>
    /// Selecting again on resume is not safe even with a fixed seed. Earlier attempts leave their
    /// own versions of edited tests in the database, a test with several versions can no longer be
    /// matched to its baseline result, and its candidate then looks ineligible and is replaced.
    /// </remarks>
    internal async Task<List<CandidateMethod>> LoadResumedCandidatesAsync(
        ExperimentConfig config,
        string resumeGroupId,
        string repositoryIdentity,
        string commitHash,
        CancellationToken cancellationToken)
    {
        if (!config.Resume.Enabled || config.CandidateCohort.Mode != CandidateCohortMode.Disabled) return [];

        var recorded = await _candidateMethodRepo.GetForResumeGroupAsync(
            ExperimentResumeService.BuildResumeGroupKeyPrefixes(
                resumeGroupId, repositoryIdentity, commitHash, _tasks.Get(config.Task).Name),
            cancellationToken);
        if (recorded.Count == 0) return [];

        foreach (var candidate in recorded) candidate.Id = 0;

        _context.Project.Logger?.Information(
            "Resuming group {ResumeGroupId} with its {Count} recorded candidate(s); selection was not repeated.",
            resumeGroupId,
            recorded.Count);
        return recorded;
    }

    private async Task<Dictionary<int, CandidateMethodContext>> ResolveCandidateContextsAsync(
        IReadOnlyCollection<CandidateMethod> candidateMethods,
        DateTime? baselineRecordedBefore,
        CancellationToken cancellationToken)
    {
        var contexts = new Dictionary<int, CandidateMethodContext>();

        foreach (var candidateMethod in candidateMethods)
        {
            var context = await _methodSelection.GetMethodContextAsync(
                candidateMethod.MemberId,
                baselineRecordedBefore,
                candidateMethod.SubjectKind == SubjectKind.Method ? null : candidateMethod.ExistingTestMemberId,
                cancellationToken);

            if (context != null)
                contexts[candidateMethod.Id] = context;
        }

        return contexts;
    }

    private string ResolveResumeGroupId(ExperimentRun experimentRun)
    {
        return ConfiguredResumeGroup ?? experimentRun.Id.ToString();
    }

    /// <summary>Null when the experiment has no name to be resumed by. Every start is then a new one.</summary>
    private string? ConfiguredResumeGroup =>
        !string.IsNullOrWhiteSpace(_activeExperimentConfig?.Resume.ResumeRunId)
            ? _activeExperimentConfig.Resume.ResumeRunId
            : !string.IsNullOrWhiteSpace(_activeExperimentConfig?.ExperimentSeriesId)
                ? _activeExperimentConfig.ExperimentSeriesId
                : null;

    /// <summary>
    /// Stops an experiment that began with another task. Its attempts would be judged by two rules, and compared as if
    /// they had been asked for the same thing.
    /// </summary>
    /// <returns>The run that started the experiment, or null when it hasn't started yet.</returns>
    internal async Task<ExperimentRun?> RequireSameTaskAsync(
        string resumeGroupId,
        string repositoryIdentity,
        string commitHash,
        ITaskDefinition task,
        CancellationToken cancellationToken)
    {
        var earlier = await _experimentRunRepo.GetFirstOfGroupAsync(
            ExperimentResumeService.BuildResumeGroupKeyPrefixes(resumeGroupId, repositoryIdentity, commitHash),
            cancellationToken);
        if (earlier == null) return null;

        var problem = earlier.Task != task.Name
            ? $"it was started with the task '{earlier.Task}', and the config now has '{task.Name}'. Set " +
              "ExperimentConfig.Task back"
            : !TaskVersions.HasTask(earlier.RulesVersion, task)
                ? $"the task '{task.Name}' has changed since: it is now version {task.Version}. Use the TestMap that " +
                  "started it"
                : null;
        if (problem == null) return earlier;

        throw CannotGoOn(resumeGroupId, problem);
    }

    /// <summary>
    /// Stops an experiment that would go on with another choice than it started with. Its list has the settings that the
    /// choice was made with, so a config that changes later can't change a study that has started.
    /// </summary>
    /// <param name="started">The run that started the experiment, or null when it hasn't started yet.</param>
    /// <param name="named">The list that the config names, when it uses one.</param>
    /// <returns>The list to work on. Null when there is none yet.</returns>
    internal async Task<SavedCandidateList?> RequireSameListAsync(
        ExperimentConfig config,
        string resumeGroupId,
        ExperimentRun? started,
        SavedCandidateList? named,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrEmpty(started?.CandidateList)) return named;

        if (named != null)
            return named.Sha256 == started.CandidateListSha256
                ? named
                : throw CannotGoOn(resumeGroupId,
                    $"it works on the list '{started.CandidateList}', and the config now names '{named.Label}'. Set " +
                    "ExperimentConfig.CandidateCohort back");
        if (config.CandidateCohort.Mode == CandidateCohortMode.Create)
            throw CannotGoOn(resumeGroupId,
                $"it already has the list '{started.CandidateList}', and the config asks for a new one. Set " +
                "ExperimentConfig.CandidateCohort.Mode to 'disabled'");

        var (list, problem) = await _candidateLists.ReadAgainAsync(
            config, started.CandidateList, started.CandidateListSha256, cancellationToken);
        return problem == null ? list : throw CannotGoOn(resumeGroupId, problem);
    }

    private InvalidOperationException CannotGoOn(string resumeGroupId, string problem)
    {
        problem = $"The experiment '{resumeGroupId}' can't go on, because {problem}. To start again from the beginning, " +
                  "set another ExperimentSeriesId or ResumeRunId.";
        _context.Project.Logger?.Error("{Problem}", problem);
        return new InvalidOperationException(problem);
    }

    /// <summary>
    /// Stops an experiment whose earlier attempts were measured with another image, other tools or other settings. They
    /// would be skipped as done, and the rest would then not be comparable with them.
    /// </summary>
    internal async Task RequireSameMeasurementAsync(
        string resumeGroupId,
        string repositoryIdentity,
        string commitHash,
        ITaskDefinition task,
        string measuredWith,
        CancellationToken cancellationToken)
    {
        var keys = await _candidateBaselineStore.GetKeysAsync(
            ExperimentResumeService.BuildCandidateBaselineKeyPrefix(resumeGroupId, repositoryIdentity, commitHash),
            cancellationToken);
        var suffix = ExperimentResumeService.BuildCandidateBaselineKeySuffix(measuredWith);
        var other = keys.FirstOrDefault(x => !x.EndsWith(suffix, StringComparison.Ordinal));
        if (other == null &&
            (keys.Count > 0 || !await _workItemRepo.HasAnyAsync(
                ExperimentResumeService.BuildResumeGroupKeyPrefixes(
                    resumeGroupId, repositoryIdentity, commitHash, task.Name), cancellationToken))) return;

        var marker = ExperimentResumeService.BuildCandidateBaselineKeySuffix(string.Empty);
        var position = other?.LastIndexOf(marker, StringComparison.Ordinal) ?? -1;
        var earlier = position < 0 ? "unknown, from an earlier version of TestMap" : other![(position + marker.Length)..];
        var problem =
            $"The experiment '{resumeGroupId}' can't go on here, because its earlier attempts were measured with other " +
            $"things. Then: {earlier}. Now: {measuredWith}. Results from the two don't belong together. To start again " +
            "from the beginning, set another ExperimentSeriesId or ResumeRunId.";
        _context.Project.Logger?.Error("{Problem}", problem);
        throw new InvalidOperationException(problem);
    }

    private string GetRepositoryIdentity()
    {
        return _context.MaterializedRevision?.RepositoryIdentity
               ?? throw new InvalidOperationException("Pinned repository identity is unavailable.");
    }

    private string GetCommitHash()
    {
        return _context.VerifiedBaseCommit
               ?? throw new InvalidOperationException("Pinned resolved commit is unavailable.");
    }

    /// <summary>
    /// Measures each candidate once, before either lane, so the LLM lane and every agent tool
    /// compare against the same targeted baseline. A baseline stored by an earlier run in the
    /// same resume group is reused, so a resumed candidate never mixes two baselines.
    /// </summary>
    internal async Task<Dictionary<int, TargetedBaselineResult>> PrepareCandidateBaselinesAsync(
        int experimentRunId,
        string resumeGroupId,
        string repositoryIdentity,
        string commitHash,
        IReadOnlyCollection<CandidateMethod> candidateMethods,
        IReadOnlyDictionary<int, CandidateMethodContext> contextsByCandidateId,
        bool anyLaneEnabled,
        string measuredWith,
        CancellationToken cancellationToken)
    {
        var results = new Dictionary<int, TargetedBaselineResult>();
        if (!anyLaneEnabled)
            return results;

        foreach (var candidateMethod in candidateMethods)
        {
            cancellationToken.ThrowIfCancellationRequested();

            if (!contextsByCandidateId.TryGetValue(candidateMethod.Id, out var methodContext))
                continue;

            var stableKey = ExperimentResumeService.BuildCandidateBaselineKey(
                resumeGroupId,
                repositoryIdentity,
                commitHash,
                candidateMethod,
                measuredWith);
            var stored = await _candidateBaselineStore.GetAsync(stableKey, cancellationToken);
            if (stored != null)
            {
                _context.Project.Logger?.Information(
                    "Reusing targeted baseline {TestRunId} for {MethodName} from experiment run {ExperimentRunId}.",
                    stored.TestRunId,
                    candidateMethod.MethodName,
                    stored.ExperimentRunId);
                results[candidateMethod.Id] = new TargetedBaselineResult
                {
                    Ran = true,
                    TestRunId = stored.TestRunId,
                    Usable = stored.Usable,
                    SkipReason = stored.FailureReason
                };
                continue;
            }

            await WatchCheckout(_activeExperimentRunId).RequireAsync(
                IntegrityCheckpoint.PreBaseline, null, cancellationToken);

            try
            {
                var result = await _targetedBaselineService.RunAsync(
                    experimentRunId,
                    candidateMethod,
                    methodContext,
                    cancellationToken);
                results[candidateMethod.Id] = result;
                await _candidateBaselineStore.SaveAsync(
                    new CandidateBaselineRecord(
                        stableKey,
                        experimentRunId,
                        candidateMethod.Id,
                        candidateMethod.MemberId,
                        result.TestRunId,
                        result.Usable,
                        result.Usable ? string.Empty : result.SkipReason),
                    cancellationToken);

                if (!result.Usable)
                    _context.Project.Logger?.Warning(
                        "Targeted baseline for {MethodName} is unusable: {Reason}",
                        candidateMethod.MethodName,
                        result.SkipReason);
            }
            finally
            {
                // Baseline collection writes coverage, mutation, bin, and obj artifacts.
                // Clear them before either evaluation lane starts so the first lane/tool
                // sees the same clean workspace as later attempts.
                await _workspace.RollbackChangesAsync(cancellationToken);
                await WatchCheckout(_activeExperimentRunId).RequireAsync(
                IntegrityCheckpoint.PostRollback, null, cancellationToken);
            }
        }

        return results;
    }

    private async Task<ExperimentMatrixWorkItem> EnsureWorkItemAsync(
        ExperimentRun experimentRun,
        CandidateMethod candidateMethod,
        GenerationExperimentMatrixItem matrixItem,
        CancellationToken cancellationToken)
    {
        var resumeGroupId = ResolveResumeGroupId(experimentRun);
        var repositoryIdentity = GetRepositoryIdentity();
        var commitHash = GetCommitHash();
        var candidateWorkItem = _resumeService.CreateWorkItem(
            experimentRun.Id,
            resumeGroupId,
            repositoryIdentity,
            commitHash,
            _activeTask.Name,
            candidateMethod,
            matrixItem);
        var existing = await _workItemRepo.GetByStableKeyAsync(candidateWorkItem.StableKey, cancellationToken);
        if (existing != null) return existing;

        candidateWorkItem.Id = await _workItemRepo.UpsertAsync(candidateWorkItem, cancellationToken);
        return candidateWorkItem;
    }

    private async Task ExecuteTestMapMatrixItemAsync(
        ExperimentRun experimentRun,
        CandidateMethod candidateMethod,
        CandidateMethodContext methodContext,
        GenerationExperimentMatrixItem matrixItem,
        int? baselineTestRunId,
        CancellationToken cancellationToken)
    {
        var workItem = await EnsureWorkItemAsync(
            experimentRun,
            candidateMethod,
            matrixItem,
            cancellationToken);
        var resumeDecision = _resumeService.Evaluate(workItem, _activeExperimentConfig!.Resume);
        workItem = resumeDecision.WorkItem;
        if (resumeDecision.Reason.Length > 0)
            _context.Project.Logger?.Information("  {VariantId}: {Reason}", matrixItem.VariantId, resumeDecision.Reason);

        if (!resumeDecision.ShouldExecute)
        {
            await _workItemRepo.UpsertAsync(workItem, cancellationToken);
            return;
        }

        _context.Project.Logger?.Information("  Variant: {VariantId}", matrixItem.VariantId);

        try
        {
            await _workItemRepo.StartAsync(
                workItem.Id,
                matrixItem.EffectiveProfile?.ToStableJson(),
                cancellationToken);

            var checkout = WatchCheckout(experimentRun.Id, "testmap");
            var attempts = await WriteAndTryAsync(
                experimentRun.Id, candidateMethod, methodContext, matrixItem, workItem, baselineTestRunId, checkout, cancellationToken);

            // Track running cumulative for repair chains.  Resets at each independent
            // generation attempt (PassAt5) so that PassAt1RepairAt5 accumulates across
            // the whole chain while PassAt5 reports per-attempt costs.
            int? chainCumulativeInputTokens = 0;
            int? chainCumulativeOutputTokens = 0;
            foreach (var attempt in attempts)
            {
                // Cumulative resets at each fresh (non-repair) generation attempt.
                ApplyCumulativeTokenUsage(
                    attempt,
                    ref chainCumulativeInputTokens,
                    ref chainCumulativeOutputTokens);

                await SaveGenerationAttemptAsync(attempt, cancellationToken);
                await checkout.RequireAsync(
                    IntegrityCheckpoint.PreResultsPublication, attempt.AttemptNumber, cancellationToken);
                var resultRow = await CreateResultFileRowAsync(
                    experimentRun,
                    candidateMethod,
                    attempt,
                    workItem.StableKey,
                    cancellationToken);
                await _resultsWriter.AppendAsync(experimentRun, resultRow, cancellationToken);
            }

            await _workItemRepo.UpdateStatusAsync(
                workItem.Id,
                ExperimentMatrixWorkItemStatus.Completed,
                cancellationToken: cancellationToken);
        }
        catch (Exception ex)
        {
            await _workItemRepo.UpdateStatusAsync(
                workItem.Id,
                ExperimentMatrixWorkItemStatus.Failed,
                ex.Message,
                cancellationToken);
            _context.Project.Logger?.Error(
                ex,
                "Failed to execute {VariantId} for {MethodName}",
                matrixItem.VariantId,
                candidateMethod.MethodName);
        }
    }

    /// <summary>Has the model write its attempts, and measures each of them.</summary>
    private async Task<IReadOnlyList<GenerationAttempt>> WriteAndTryAsync(
        int experimentRunId,
        CandidateMethod candidateMethod,
        CandidateMethodContext methodContext,
        GenerationExperimentMatrixItem matrixItem,
        ExperimentMatrixWorkItem workItem,
        int? baselineTestRunId,
        ICheckoutWatch checkout,
        CancellationToken cancellationToken)
    {
        var change = await DescribeChangeAsync(candidateMethod, cancellationToken);
        var trial = new ModelTrial(
            _patchMeasurement,
            _metricComparison,
            _attemptRepo,
            _assertionStrengthAnalyzer,
            checkout,
            _activeTask,
            methodContext,
            experimentRunId,
            baselineTestRunId,
            RepairsSeeScores,
            change,
            attempt => CreateAttempt(candidateMethod, workItem, methodContext, matrixItem, attempt.Number));
        var writer = _models.Create(new ModelPatchOptions
        {
            Provider = matrixItem.Provider,
            ModelName = matrixItem.ModelName,
            Endpoint = matrixItem.Endpoint,
            Approach = matrixItem.Approach,
            MetricsPath = matrixItem.MetricsPath,
            ContextMode = matrixItem.ContextMode,
            Budget = matrixItem.BudgetMode,
            Steps = matrixItem.Steps,
            Temperature = matrixItem.Temperature,
            StepErrorRetries = Math.Max(0, _activeExperimentConfig?.StepErrorRetries ?? 0),
            StepRetryDelayMs = Math.Max(0, _activeExperimentConfig?.StepRetryDelayMs ?? 1000),
            ChecksBeforeBuild = _config.TestingConfig.GenerationConfig.Steps.EnableRoslynValidation
        });
        try
        {
            await writer.WriteAsync(TaskFor(candidateMethod, methodContext, change), trial, cancellationToken);
        }
        finally
        {
            await checkout.RestoreAsync(null, cancellationToken);
        }

        return trial.Attempts;
    }

    private PatchTask TaskFor(CandidateMethod candidateMethod, CandidateMethodContext methodContext, TestChange? change)
    {
        return new PatchTask(_activeTask.Name, methodContext, candidateMethod, _activeTask.MayChange, change?.Asked);
    }

    /// <summary>Asked once for each candidate, because a group of tests is looked up in all mutants of the baseline.</summary>
    private async Task<TestChange?> DescribeChangeAsync(CandidateMethod candidateMethod, CancellationToken cancellationToken)
    {
        if (_activeTask.WorksOn == SubjectKind.Method) return null;
        if (_changes.TryGetValue(candidateMethod.Id, out var known)) return known;

        _flakyTests ??= await KnownFlakyTests.LoadAsync(_context);
        return _changes[candidateMethod.Id] = await _activeTask.DescribeChangeAsync(
            _activeExperimentConfig!, _dbContext, _flakyTests, candidateMethod, cancellationToken);
    }

    private ICheckoutWatch WatchCheckout(int? experimentRunId, string? lane = null)
    {
        return new CheckoutWatch(_workspace, _workspaceIntegrity, _buildTestService, experimentRunId, lane);
    }

    private IReadOnlyList<ExperimentToolConfig> ResolveConfiguredTools(ExperimentConfig config)
    {
        if (!config.Evaluation.Tools.Enabled)
            return [];

        var tools = config.Tools.Count > 0
            ? config.Tools
            : config.Evaluation.Tools.ToolIds
                .Select(id => new ExperimentToolConfig { Id = id, ImageKey = id })
                .ToList();

        if (config.Evaluation.Tools.ToolIds.Count > 0)
        {
            var included = config.Evaluation.Tools.ToolIds.ToHashSet(StringComparer.OrdinalIgnoreCase);
            tools = tools.Where(x => included.Contains(x.Id)).ToList();
        }

        if (tools.Count == 0)
            throw new InvalidOperationException("Tool evaluation is enabled but no ExperimentConfig.Tools or Evaluation.Tools.ToolIds were configured.");

        return tools;
    }

    internal static IReadOnlyList<GenerationBudgetMode> ResolveAgentToolBudgetModes(ExperimentConfig config)
    {
        var modes = config.BudgetModes.Count == 0
            ? [GenerationBudgetMode.PassAt1]
            : config.BudgetModes;

        var resolved = modes
            .Where(x => x is GenerationBudgetMode.PassAt1 or GenerationBudgetMode.PassAt5)
            .Distinct()
            .ToList();

        return resolved.Count == 0
            ? [GenerationBudgetMode.PassAt1]
            : resolved;
    }

    internal static int GetAgentToolAttemptCount(GenerationBudgetMode budgetMode) =>
        budgetMode == GenerationBudgetMode.PassAt5 ? 5 : 1;

    private async Task<AgentToolAvailabilityPlan> EnsureToolAvailabilityAsync(
        ExperimentConfig config,
        IReadOnlyList<ExperimentToolConfig> tools,
        CancellationToken cancellationToken)
    {
        var results = new List<ToolAvailabilityResult>();
        foreach (var tool in tools)
        {
            var availability = await _dockerToolRunner.CheckAvailabilityAsync(tool, cancellationToken);
            results.Add(availability);
            if (availability.IsAvailable)
            {
                _context.Project.Logger?.Information(
                    "Agent tool '{ToolId}' is available via image '{ImageName}'.",
                    tool.Id,
                    availability.ImageName);
            }
        }

        var plan = AgentToolAvailabilityPlan.Create(
            tools,
            results,
            config.Evaluation.Tools.RequireAvailabilityInSetup);
        if (plan.SetupFailures.Count > 0)
            throw new InvalidOperationException(string.Join(
                Environment.NewLine,
                plan.SetupFailures.Select(x => $"Agent tool '{x.Tool.Id}' is unavailable. {x.Reason}")));

        foreach (var decision in plan.SkippedTools)
            _context.Project.Logger?.Warning(
                "Skipping unavailable agent tool '{ToolId}': {Reason}",
                decision.Tool.Id,
                decision.Reason);

        return plan;
    }

    private async Task ExecuteToolEvaluationAsync(
        ExperimentRun experimentRun,
        CandidateMethod candidateMethod,
        CandidateMethodContext methodContext,
        AgentToolAvailabilityPlan availabilityPlan,
        TargetedBaselineResult targetedBaseline,
        CancellationToken cancellationToken)
    {
        var tools = availabilityPlan.ExecutableTools;
        var budgetModes = ResolveAgentToolBudgetModes(_activeExperimentConfig!);
        var ignoredBudgetModes = _activeExperimentConfig!.BudgetModes
            .Where(x => x is not GenerationBudgetMode.PassAt1 and not GenerationBudgetMode.PassAt5)
            .Distinct()
            .ToList();
        foreach (var ignored in ignoredBudgetModes)
            _context.Project.Logger?.Warning(
                "Skipping unsupported agent-tool budget mode '{BudgetMode}'. Agent tools run only pass@1 and pass@5.",
                ignored);

        if (!targetedBaseline.Ran)
            _context.Project.Logger?.Warning(
                "Skipping targeted baseline for {MethodName}: {Reason}",
                candidateMethod.MethodName,
                targetedBaseline.SkipReason);

        foreach (var skipped in availabilityPlan.SkippedTools)
        {
            foreach (var budgetMode in budgetModes)
                await RecordSkippedToolAttemptAsync(
                    experimentRun,
                    candidateMethod,
                    methodContext,
                    skipped,
                    budgetMode,
                    targetedBaseline.TestRunId,
                    cancellationToken);
        }

        var change = await DescribeChangeAsync(candidateMethod, cancellationToken);
        foreach (var tool in tools)
        {
            foreach (var budgetMode in budgetModes)
            {
                var workItem = await EnsureToolWorkItemAsync(
                    experimentRun,
                    candidateMethod,
                    methodContext,
                    tool,
                    budgetMode,
                    cancellationToken);

                var resumeDecision = _resumeService.Evaluate(workItem, _activeExperimentConfig!.Resume);
                workItem = resumeDecision.WorkItem;

                if (!resumeDecision.ShouldExecute)
                {
                    await _workItemRepo.UpsertAsync(workItem, cancellationToken);
                    continue;
                }

                await _workItemRepo.UpdateStatusAsync(
                    workItem.Id,
                    ExperimentMatrixWorkItemStatus.Running,
                    cancellationToken: cancellationToken);

                try
                {
                    var checkout = WatchCheckout(experimentRun.Id, "agent-tool");
                    var trial = new AgentTrial(
                        _patchMeasurement,
                        _toolAttemptRepo,
                        checkout,
                        _activeTask,
                        methodContext,
                        change,
                        attempt => CreateToolAttempt(
                            experimentRun, workItem, candidateMethod, tool, targetedBaseline.TestRunId, attempt.Number),
                        FindLogFolder,
                        PublishAsync,
                        _context.Project.Logger);
                    var writer = new AgentPatchWriter(
                        _dockerToolRunner,
                        _agentToolEnvironmentResolver,
                        new AgentPatchOptions
                        {
                            Tool = tool,
                            Providers = _config.AiProviderConfig,
                            Generation = _config.TestingConfig.GenerationConfig,
                            WorkspacePath = _context.Project.DirectoryPath ?? string.Empty,
                            RepositoryImage = _buildTestService.ImageForAgents,
                            Attempts = GetAgentToolAttemptCount(budgetMode)
                        });
                    try
                    {
                        await writer.WriteAsync(TaskFor(candidateMethod, methodContext, change), trial, cancellationToken);
                    }
                    finally
                    {
                        await checkout.RestoreAsync(null, cancellationToken);
                    }

                    await _workItemRepo.UpdateStatusAsync(
                        workItem.Id,
                        trial.AnySucceeded
                            ? ExperimentMatrixWorkItemStatus.Completed
                            : ExperimentMatrixWorkItemStatus.Failed,
                        trial.LastError,
                        cancellationToken);

                    async Task PublishAsync(ToolAttempt attempt, CancellationToken token)
                    {
                        var rows = await CreateToolResultFileRowsAsync(
                            experimentRun,
                            candidateMethod,
                            methodContext,
                            workItem,
                            attempt,
                            attempt.AttemptNumber,
                            token);
                        foreach (var row in rows) await _resultsWriter.AppendAsync(experimentRun, row, token);
                    }
                }
                catch (Exception ex)
                {
                    await _workItemRepo.UpdateStatusAsync(
                        workItem.Id,
                        ExperimentMatrixWorkItemStatus.Failed,
                        ex.Message,
                        CancellationToken.None);
                    throw;
                }
            }
        }
    }

    private static ToolAttempt CreateToolAttempt(
        ExperimentRun experimentRun,
        ExperimentMatrixWorkItem workItem,
        CandidateMethod candidateMethod,
        ExperimentToolConfig tool,
        int? baselineTestRunId,
        int attemptNumber)
    {
        return new ToolAttempt
        {
            ExperimentRunId = experimentRun.Id,
            MatrixWorkItemId = workItem.Id,
            CandidateMethodId = candidateMethod.Id,
            AttemptNumber = attemptNumber,
            TargetedBaselineId = baselineTestRunId,
            ToolId = tool.Id,
            RunStatus = ToolRunStatus.Running,
            StartedAt = DateTime.UtcNow,
            TimeoutSeconds = tool.TimeoutMinutes * 60,
            UsageStatus = TokenUsageVocabulary.Missing,
            UsagePolicyVersion = TokenUsageVocabulary.Policy,
            WorkspaceIntegrityStatus = WorkspaceIntegrityStatus.VerifiedClean.ToString()
        };
    }

    private string FindLogFolder(ToolAttempt attempt)
    {
        return Path.Combine(
            _context.Project.OutputPath ?? _config.RuntimeConfig.FilePaths.OutputDirPath ??
            Path.Combine(Environment.CurrentDirectory, "Output"),
            "agent-tool-attempts",
            attempt.ExperimentRunId.ToString(),
            attempt.CandidateMethodId.ToString(),
            attempt.ToolId,
            attempt.Id.ToString());
    }

    private async Task RecordSkippedToolAttemptAsync(
        ExperimentRun experimentRun,
        CandidateMethod candidateMethod,
        CandidateMethodContext methodContext,
        AgentToolAvailabilityDecision decision,
        GenerationBudgetMode budgetMode,
        int? targetedBaselineId,
        CancellationToken cancellationToken)
    {
        var workItem = await EnsureToolWorkItemAsync(
            experimentRun,
            candidateMethod,
            methodContext,
            decision.Tool,
            budgetMode,
            cancellationToken);

        await _workItemRepo.UpdateStatusAsync(
            workItem.Id,
            ExperimentMatrixWorkItemStatus.Skipped,
            decision.Reason,
            cancellationToken);

        var attempt = new ToolAttempt
        {
            ExperimentRunId = experimentRun.Id,
            MatrixWorkItemId = workItem.Id,
            CandidateMethodId = candidateMethod.Id,
            AttemptNumber = 1,
            TargetedBaselineId = targetedBaselineId,
            ToolId = decision.Tool.Id,
            ImageName = decision.Availability.ImageName ?? string.Empty,
            RunStatus = ToolRunStatus.Skipped,
            ValidationOutcome = ToolValidationOutcome.Skipped,
            ObservedOutcome = ToolObservedOutcome.Skipped,
            StartedAt = DateTime.UtcNow,
            WorkspaceIntegrityStatus = WorkspaceIntegrityStatus.VerifiedClean.ToString(),
            CompletedAt = DateTime.UtcNow,
            TimeoutSeconds = decision.Tool.TimeoutMinutes * 60,
            Notes = decision.Reason
        };
        attempt.Id = await _toolAttemptRepo.InsertAsync(attempt, cancellationToken);

        var skippedRows = await CreateToolResultFileRowsAsync(
            experimentRun,
            candidateMethod,
            methodContext,
            workItem,
            attempt,
            1,
            cancellationToken);
        foreach (var skippedRow in skippedRows)
            await _resultsWriter.AppendAsync(experimentRun, skippedRow, cancellationToken);
    }

    private async Task<ExperimentMatrixWorkItem> EnsureToolWorkItemAsync(
        ExperimentRun experimentRun,
        CandidateMethod candidateMethod,
        CandidateMethodContext methodContext,
        ExperimentToolConfig tool,
        GenerationBudgetMode budgetMode,
        CancellationToken cancellationToken)
    {
        var resumeGroupId = ResolveResumeGroupId(experimentRun);
        var repositoryIdentity = GetRepositoryIdentity();
        var commitHash = GetCommitHash();
        var provider = tool.Provider ?? _config.TestingConfig.GenerationConfig.Provider;
        var modelName = tool.Model ?? _config.AiProviderConfig.GetProviderConfig(provider)?.Model ?? string.Empty;
        var stableKey = string.Join(
            "|",
            "tool",
            resumeGroupId,
            repositoryIdentity,
            commitHash,
            experimentRun.Task,
            ExperimentResumeService.BuildCandidateIdentity(candidateMethod),
            budgetMode,
            tool.Id,
            modelName);

        var candidateWorkItem = new ExperimentMatrixWorkItem
        {
            ExperimentRunId = experimentRun.Id,
            CandidateMethodId = candidateMethod.Id,
            MemberId = candidateMethod.MemberId,
            StableKey = stableKey,
            Status = ExperimentMatrixWorkItemStatus.Pending,
            Provider = provider,
            ModelName = modelName,
            Task = _activeTask.Name,
            Approach = TestMap.Models.Configuration.Testing.Generation.TestGenerationApproach.MetricsDriven,
            MetricsPath = _activeExperimentConfig?.MetricsPaths.FirstOrDefault(),
            ContextMode = _activeExperimentConfig?.ContextModes.FirstOrDefault()
                          ?? _config.TestingConfig.GenerationConfig.ContextMode,
            BudgetMode = budgetMode,
            AblationVariantId = tool.Id,
            StepConfigJson = "{}",
            CreatedAt = DateTime.UtcNow
        };

        var existing = await _workItemRepo.GetByStableKeyAsync(candidateWorkItem.StableKey, cancellationToken);
        if (existing != null) return existing;

        candidateWorkItem.Id = await _workItemRepo.UpsertAsync(candidateWorkItem, cancellationToken);
        return candidateWorkItem;
    }

    /// <summary>
    /// What the attempt worked on, for the results. They have the id of the method and not of the test, and two tests can be
    /// measured with one method. Empty for a method.
    /// </summary>
    private async Task<string> GetSubjectNameAsync(CandidateMethod candidate, CancellationToken cancellationToken)
    {
        if (candidate.SubjectKind != SubjectKind.Test) return candidate.SubjectName ?? string.Empty;

        var signature = await _dbContext.Members.AsNoTracking()
            .Where(x => x.Id == candidate.ExistingTestMemberId)
            .Select(x => x.Signature)
            .SingleAsync(cancellationToken);
        return signature.StartsWith("M:", StringComparison.Ordinal) ? signature["M:".Length..] : signature;
    }

    private async Task<ExperimentResultFileRow> CreateResultFileRowAsync(
        ExperimentRun experimentRun,
        CandidateMethod candidateMethod,
        GenerationAttempt attempt,
        string stableKey,
        CancellationToken cancellationToken)
    {
        var execution = attempt.TestExecution;
        // Not by the name of the test: another attempt can have one of the same name.
        var generatedTestMemberId = execution?.MemberId;
        var generatedTestCompiled = execution?.CompilationSuccess ?? false;
        var generatedTestExecuted = generatedTestCompiled && (execution?.TestsExecuted ?? false);
        var generatedTestPassed = generatedTestCompiled && generatedTestExecuted && (execution?.TestPassed ?? false);
        var subjectName = await GetSubjectNameAsync(candidateMethod, cancellationToken);
        var sourceMetrics = await QueryMemberCodeMetricsAsync(candidateMethod.MemberId, cancellationToken);
        var baselineMetrics = await GetBaselineMemberCodeMetricsAsync(candidateMethod.ExistingTestMemberId, cancellationToken);
        var generatedMetrics = await QueryMemberCodeMetricsAsync(generatedTestMemberId, cancellationToken);
        var baselineTestExecutionTimeMs = await GetBaselineTestExecutionTimeMsAsync(
            candidateMethod.ExistingTestMethodName,
            candidateMethod.ExistingTestMemberId,
            cancellationToken);
        var accessPath = AttemptAccessPath.FromJson(attempt.AccessPathJson);
        var classificationValidated = IsValidatedClassification(execution?.Classification);
        var impact = EvaluationImpactPolicy.Evaluate(
            generatedTestPassed && classificationValidated,
            execution?.CoverageImprovement,
            execution?.MutationScoreImprovement);
        var usageComplete = TokenUsageVocabulary.IsComplete(attempt.UsageStatus);
        var outcomeClassification = execution?.Classification.ToString() ?? TestClassification.ValidationFailed.ToString();
        var failureKind = execution?.FailureKind ?? attempt.FailureKind;
        var failureStage = execution?.FailureStage ?? attempt.FailureStage ?? string.Empty;
        var producedChange = failureKind != TestFailureKind.Generation &&
                             !failureStage.Equals("application", StringComparison.OrdinalIgnoreCase);
        var assertions = execution?.Assertions;

        return new ExperimentResultFileRow
        {
            AttemptId = AttemptKeyFactory.Create(
                $"{_context.Project.Owner}/{_context.Project.RepoName}",
                GetCommitHash(),
                experimentRun.ExperimentSeriesId,
                experimentRun.RunUid,
                "testmap",
                stableKey,
                attempt.AttemptNumber),
            ExperimentRunId = experimentRun.Id,
            ExperimentRunUid = experimentRun.RunUid,
            ExperimentSeriesId = experimentRun.ExperimentSeriesId,
            CandidateList = experimentRun.CandidateList,
            CandidateListSha256 = experimentRun.CandidateListSha256,
            RepoUrl = _context.Project.GitHubUrl,
            RepoOwner = _context.Project.Owner,
            RepoName = _context.Project.RepoName,
            CommitHash = GetCommitHash(),
            TargetId = experimentRun.TargetId,
            RepositoryIdentity = experimentRun.RepositoryIdentity,
            RequestedCommit = experimentRun.RequestedCommit,
            ResolvedCommit = experimentRun.ResolvedCommit,
            TargetManifestSha256 = experimentRun.TargetManifestSha256,
            TargetSourceSha256 = experimentRun.TargetSourceSha256,
            ProvenancePolicyVersion = experimentRun.ProvenancePolicyVersion,
            WorkspaceIntegrityStatus = attempt.WorkspaceIntegrityStatus,
            RunDate = DateTime.UtcNow,
            Task = experimentRun.Task,
            SubjectKind = candidateMethod.SubjectKind,
            SubjectName = subjectName,
            CoverageGap = candidateMethod.Gaps?.Coverage,
            MutationGap = candidateMethod.Gaps?.Mutation,
            GapGroup = candidateMethod.GapGroup,
            TargetSelectionStrategy = experimentRun.CandidateSelectionStrategy,
            GenerationApproach = attempt.GenerationApproach,
            MetricsPath = attempt.MetricsPath,
            SourceMethodMaintainabilityIndex = sourceMetrics?.MaintainabilityIndex,
            SourceMethodCyclomaticComplexity = sourceMetrics?.CyclomaticComplexity,
            SourceMethodClassCoupling = sourceMetrics?.ClassCoupling,
            SourceMethodDepthOfInheritance = sourceMetrics?.DepthOfInheritance,
            SourceMethodSourceLinesOfCode = sourceMetrics?.SourceLinesOfCode,
            SourceMethodExecutableLinesOfCode = sourceMetrics?.ExecutableLinesOfCode,
            BaselineTestMaintainabilityIndex = baselineMetrics?.MaintainabilityIndex,
            BaselineTestCyclomaticComplexity = baselineMetrics?.CyclomaticComplexity,
            BaselineTestClassCoupling = baselineMetrics?.ClassCoupling,
            BaselineTestDepthOfInheritance = baselineMetrics?.DepthOfInheritance,
            BaselineTestSourceLinesOfCode = baselineMetrics?.SourceLinesOfCode,
            BaselineTestExecutableLinesOfCode = baselineMetrics?.ExecutableLinesOfCode,
            GeneratedTestMaintainabilityIndex = generatedMetrics?.MaintainabilityIndex,
            GeneratedTestCyclomaticComplexity = generatedMetrics?.CyclomaticComplexity,
            GeneratedTestClassCoupling = generatedMetrics?.ClassCoupling,
            GeneratedTestDepthOfInheritance = generatedMetrics?.DepthOfInheritance,
            GeneratedTestSourceLinesOfCode = generatedMetrics?.SourceLinesOfCode,
            GeneratedTestExecutableLinesOfCode = generatedMetrics?.ExecutableLinesOfCode,
            BaselineTestSmells = await GetBaselineTestSmellsAsync(
                candidateMethod.ExistingTestMethodName,
                candidateMethod.ExistingTestMemberId,
                cancellationToken),
            GeneratedTestSmells = await QueryTestSmellSummaryAsync(
                null,
                generatedTestMemberId,
                cancellationToken),
            Provider = attempt.Provider,
            Model = attempt.ModelName ?? string.Empty,
            ContextMode = attempt.ContextMode,
            BudgetMode = attempt.BudgetMode,
            AblationVariantId = attempt.AblationVariantId,
            StepsIncluded = attempt.StepConfigJson,
            SourceMemberVisibility = accessPath.Visibility,
            AccessStrategy = accessPath.Strategy,
            AccessPathMemberIds = accessPath.PathMemberIds,
            TestMappingCount = accessPath.MappingCount,
            SetupBindingCount = accessPath.SetupBindingCount,
            AttemptNumber = attempt.AttemptNumber,
            RepairAttemptNumber = attempt.IsRepairAttempt ? attempt.AttemptNumber : null,
            SourceMemberId = candidateMethod.MemberId,
            SourceMethodName = candidateMethod.MethodName,
            SourceMethodSignature = candidateMethod.Signature,
            SourceMethodBaselineCoverage = candidateMethod.BaselineCoverage,
            SourceMethodComplexity = candidateMethod.ComplexityScore,
            BaselineTestState = candidateMethod.TestState.ToString(),
            BaselineTestMethod = candidateMethod.ExistingTestMethodName ?? string.Empty,
            GeneratedTestMethodName = execution?.GeneratedTestMethodName ?? string.Empty,
            GeneratedTestCompiled = generatedTestCompiled,
            GeneratedTestExecuted = generatedTestExecuted,
            GeneratedTestPassed = generatedTestPassed,
            CoverageBefore = execution?.CoverageBefore,
            CoverageAfter = execution?.CoverageAfter,
            CoverageDelta = execution?.CoverageImprovement,
            MutationScoreBefore = execution?.BaselineMutationScore,
            MutationScoreAfter = execution?.MutationScoreAfter,
            MutationScoreDelta = execution?.MutationScoreImprovement,
            MutantKilled = null,
            OutcomeClassification = outcomeClassification,
            TaskChecks = AttemptCheck.Summarize(attempt.Checks),
            TaskSucceeded = execution?.Classification == TestClassification.ValidatedEvidencePositive,
            ValidatedSuccess = impact.ValidatedSuccess,
            ValidatedEvidencePositive = impact.ValidatedEvidencePositive,
            ValidatedLowImpact = impact.ValidatedLowImpact,
            ImpactEvaluable = impact.ImpactEvaluable,
            MetricImproved = impact.MetricImproved,
            PositiveImpact = impact.PositiveImpact,
            ProducedChange = producedChange,
            CoverageMeasurementStatus = execution?.CoverageMeasurementStatus ?? "NotMeasured",
            MutationMeasurementStatus = execution?.MutationMeasurementStatus ?? "NotMeasured",
            ImpactMeasurementStatus = execution?.ImpactMeasurementStatus ?? "NotMeasured",
            AssertionCount = assertions?.Counts.Total,
            AssertionStrength = assertions?.Counts.Strength,
            AssertionKinds = assertions?.Counts.Describe(),
            AssertionBasis = assertions?.Basis,
            ToolObservedOutcome = outcomeClassification,
            FailureKind = failureKind == TestFailureKind.None ? string.Empty : failureKind.ToString(),
            FailureStage = failureStage,
            FailureCategory = execution?.FailureCategory ?? attempt.FailureCategory ?? string.Empty,
            FailureSummary = execution?.FailureSummary ?? attempt.ErrorMessage ?? string.Empty,
            RoslynValidationSucceeded = execution?.RoslynValidationSucceeded ?? true,
            RoslynValidationSkipped = execution?.RoslynValidationSkipped ?? false,
            RoslynDiagnosticsBeforeCount = execution?.RoslynDiagnosticsBeforeCount ?? 0,
            RoslynDiagnosticsAfterCount = execution?.RoslynDiagnosticsAfterCount ?? 0,
            NewRoslynDiagnosticsCount = execution?.NewRoslynDiagnosticsCount ?? 0,
            NewRoslynDiagnostics = execution?.NewRoslynDiagnostics ?? string.Empty,
            UsageAvailable = usageComplete,
            UsageStatus = attempt.UsageStatus,
            UsageSource = attempt.UsageSource ?? string.Empty,
            UsagePolicyVersion = attempt.UsagePolicyVersion ?? string.Empty,
            InputTokens = attempt.InputTokens,
            OutputTokens = attempt.OutputTokens,
            TotalTokens = attempt.TotalTokensUsed,
            CumulativeInputTokens = attempt.ChainCumulativeInputTokens ??
                                    (!attempt.IsRepairAttempt ? attempt.InputTokens : null),
            CumulativeOutputTokens = attempt.ChainCumulativeOutputTokens ??
                                     (!attempt.IsRepairAttempt ? attempt.OutputTokens : null),
            CumulativeTokens = attempt.IsRepairAttempt
                ? attempt.ChainCumulativeTokensUsed
                : attempt.ChainCumulativeTokensUsed ?? attempt.TotalTokensUsed,
            GenerationDurationSeconds = attempt.GenerationDurationSeconds,
            ValidationDurationSeconds = attempt.ValidationDurationSeconds,
            TotalAttemptDurationSeconds = attempt.TotalDurationSeconds,
            BaselineTestExecutionTimeMs = baselineTestExecutionTimeMs,
            GeneratedTestExecutionTimeMs = execution?.ExecutionTimeMs,
            PromptVersion = attempt.GenerationSteps.FirstOrDefault(x => !string.IsNullOrWhiteSpace(x.PromptVersion))?.PromptVersion ?? string.Empty,
            GenerationAttemptId = attempt.Id,
            TestExecutionId = execution?.Id,
            GeneratedTestMemberId = generatedTestMemberId,
            ResumeStableKey = stableKey
        };
    }

    internal static bool IsValidatedClassification(TestClassification? classification)
    {
        return classification is
            TestClassification.ValidatedEvidencePositive or
            TestClassification.ValidatedLowImpact or
            TestClassification.ValidatedImpactUnknown;
    }

    /// <summary>
    /// Builds separate attempt-, generated-test-, and test-result-grain rows. Attempt-level
    /// coverage and mutation deltas are repeated on child rows with explicit attribution.
    /// </summary>
    private async Task<IReadOnlyList<ExperimentResultFileRow>> CreateToolResultFileRowsAsync(
        ExperimentRun experimentRun,
        CandidateMethod candidateMethod,
        CandidateMethodContext methodContext,
        ExperimentMatrixWorkItem workItem,
        ToolAttempt attempt,
        int attemptNumber,
        CancellationToken cancellationToken)
    {
        var subjectName = await GetSubjectNameAsync(candidateMethod, cancellationToken);
        var sourceMetrics = await QueryMemberCodeMetricsAsync(candidateMethod.MemberId, cancellationToken);
        var baselineMetrics = await GetBaselineMemberCodeMetricsAsync(candidateMethod.ExistingTestMemberId, cancellationToken);
        var baselineTestSmells = await GetBaselineTestSmellsAsync(
            candidateMethod.ExistingTestMethodName,
            candidateMethod.ExistingTestMemberId,
            cancellationToken);
        var testability = methodContext.Testability;
        var selectedAccessPath = testability?.AccessPaths.FirstOrDefault();

        var impact = EvaluationImpactPolicy.Evaluate(
            attempt.ValidationOutcome == ToolValidationOutcome.Passed,
            attempt.CoverageDelta,
            attempt.MutationScoreDelta);

        var compiled = attempt.Compiled == true;
        var ran = attempt.TestsRan;
        var allPassed = attempt.ValidationOutcome == ToolValidationOutcome.Passed;
        var toolFailed = attempt.RunStatus is not
            (ToolRunStatus.Completed or ToolRunStatus.CompletedNoChange or ToolRunStatus.Skipped);

        // Pre-fetch linked test members with IDs so code metrics and test smells can be
        // looked up per-test-method and written into each row.
        var linkedMembers = await GetLinkedTestMembersAsync(attempt.Id, cancellationToken);
        var metricsByMemberId = new Dictionary<int, MemberCodeMetricColumns?>(linkedMembers.Count);
        var smellsByMemberId = new Dictionary<int, string>(linkedMembers.Count);
        var assertionsByMemberId = await _assertionStrengthRepository.GetForMembersAsync(
            linkedMembers.Select(member => member.MemberId).ToList(), cancellationToken);
        foreach (var (memberId, memberName) in linkedMembers)
        {
            metricsByMemberId[memberId] = await QueryMemberCodeMetricsAsync(memberId, cancellationToken);
            smellsByMemberId[memberId] = await QueryTestSmellSummaryAsync(memberName, memberId, cancellationToken);
        }

        // Match a test result name (possibly fully-qualified, e.g. "ClassName.MethodName")
        // back to a linked member ID by checking equality then suffix.
        // [Theory] tests append parameter values in parens ("TestMethod(x: 1)") so strip
        // everything from the first '(' before comparing against the bare member name.
        int? FindMemberId(string testName)
        {
            return ResolveLinkedMemberId(testName, linkedMembers);
        }

        // Reusable factory for the shared fields. Looks up generated-test code metrics and
        // test smells from the pre-fetched dictionaries using the resolved member ID.
        ExperimentResultFileRow MakeRow(
            string testName,
            bool testCompiled,
            bool testExecuted,
            bool testPassed,
            double? executionTimeMs = null,
            string rowKind = "generated_test",
            int? memberIdOverride = null,
            int? testResultId = null)
        {
            var memberId = memberIdOverride ?? FindMemberId(testName);
            var generatedMetrics = memberId.HasValue && metricsByMemberId.TryGetValue(memberId.Value, out var gm) ? gm : null;
            var generatedSmells = memberId.HasValue && smellsByMemberId.TryGetValue(memberId.Value, out var gs) ? gs : string.Empty;
            // The row of an attempt counts all its tests together. A row for one result of a test, such as one
            // case of a theory, repeats that test, so it stays empty.
            var assertions = rowKind switch
            {
                "attempt" => TestAssertions.Sum(assertionsByMemberId.Values),
                "generated_test" when memberId.HasValue => assertionsByMemberId.GetValueOrDefault(memberId.Value),
                _ => null
            };
            return new()
            {
                RowKind = rowKind,
                AttemptId = AttemptKeyFactory.Create(
                    $"{_context.Project.Owner}/{_context.Project.RepoName}",
                    GetCommitHash(),
                    experimentRun.ExperimentSeriesId,
                    experimentRun.RunUid,
                    "agent-tool",
                    workItem.StableKey,
                    attemptNumber),
                ExperimentRunId = experimentRun.Id,
                ExperimentRunUid = experimentRun.RunUid,
                ExperimentSeriesId = experimentRun.ExperimentSeriesId,
                CandidateList = experimentRun.CandidateList,
                CandidateListSha256 = experimentRun.CandidateListSha256,
                ProducerLane = "agent-tool",
                ToolId = attempt.ToolId,
                ToolRunStatus = attempt.RunStatus.ToString(),
                ToolValidationOutcome = attempt.ValidationOutcome.ToString(),
                ToolArtifactPath = attempt.ArtifactPath,
                ToolChangedFilesCount = attempt.ChangedFilesCount,
                ToolProductionFilesChanged = attempt.ProductionFilesChanged,
                ToolTestFilesChanged = attempt.TestFilesChanged,
                ToolProjectFilesChanged = attempt.ProjectFilesChanged,
                ToolDeletedFilesCount = attempt.DeletedFilesCount,
                ToolAttemptId = attempt.Id,
                ToolAttemptTargetedBaselineId = attempt.TargetedBaselineId,
                ToolPostAttemptTestRunId = attempt.PostAttemptTestRunId,
                RepoUrl = _context.Project.GitHubUrl,
                RepoOwner = _context.Project.Owner,
                RepoName = _context.Project.RepoName,
                CommitHash = GetCommitHash(),
                TargetId = experimentRun.TargetId,
                RepositoryIdentity = experimentRun.RepositoryIdentity,
                RequestedCommit = experimentRun.RequestedCommit,
                ResolvedCommit = experimentRun.ResolvedCommit,
                TargetManifestSha256 = experimentRun.TargetManifestSha256,
                TargetSourceSha256 = experimentRun.TargetSourceSha256,
                ProvenancePolicyVersion = experimentRun.ProvenancePolicyVersion,
                WorkspaceIntegrityStatus = attempt.WorkspaceIntegrityStatus,
                RunDate = DateTime.UtcNow,
                Task = experimentRun.Task,
                SubjectKind = candidateMethod.SubjectKind,
                SubjectName = subjectName,
                CoverageGap = candidateMethod.Gaps?.Coverage,
                MutationGap = candidateMethod.Gaps?.Mutation,
                GapGroup = candidateMethod.GapGroup,
                TargetSelectionStrategy = experimentRun.CandidateSelectionStrategy,
                GenerationApproach = workItem.Approach,
                MetricsPath = workItem.MetricsPath,
                SourceMethodMaintainabilityIndex = sourceMetrics?.MaintainabilityIndex,
                SourceMethodCyclomaticComplexity = sourceMetrics?.CyclomaticComplexity,
                SourceMethodClassCoupling = sourceMetrics?.ClassCoupling,
                SourceMethodDepthOfInheritance = sourceMetrics?.DepthOfInheritance,
                SourceMethodSourceLinesOfCode = sourceMetrics?.SourceLinesOfCode,
                SourceMethodExecutableLinesOfCode = sourceMetrics?.ExecutableLinesOfCode,
                BaselineTestMaintainabilityIndex = baselineMetrics?.MaintainabilityIndex,
                BaselineTestCyclomaticComplexity = baselineMetrics?.CyclomaticComplexity,
                BaselineTestClassCoupling = baselineMetrics?.ClassCoupling,
                BaselineTestDepthOfInheritance = baselineMetrics?.DepthOfInheritance,
                BaselineTestSourceLinesOfCode = baselineMetrics?.SourceLinesOfCode,
                BaselineTestExecutableLinesOfCode = baselineMetrics?.ExecutableLinesOfCode,
                BaselineTestSmells = baselineTestSmells,
                GeneratedTestMaintainabilityIndex = generatedMetrics?.MaintainabilityIndex,
                GeneratedTestCyclomaticComplexity = generatedMetrics?.CyclomaticComplexity,
                GeneratedTestClassCoupling = generatedMetrics?.ClassCoupling,
                GeneratedTestDepthOfInheritance = generatedMetrics?.DepthOfInheritance,
                GeneratedTestSourceLinesOfCode = generatedMetrics?.SourceLinesOfCode,
                GeneratedTestExecutableLinesOfCode = generatedMetrics?.ExecutableLinesOfCode,
                GeneratedTestSmells = generatedSmells,
                Provider = workItem.Provider,
                Model = workItem.ModelName,
                ContextMode = workItem.ContextMode,
                BudgetMode = workItem.BudgetMode,
                AblationVariantId = workItem.AblationVariantId,
                StepsIncluded = workItem.StepConfigJson,
                SourceMemberVisibility = testability?.Visibility.ToString() ?? string.Empty,
                AccessStrategy = selectedAccessPath?.Strategy.ToString() ?? string.Empty,
                AccessPathMemberIds = selectedAccessPath == null
                    ? string.Empty
                    : string.Join(">", selectedAccessPath.PathMemberIds),
                TestMappingCount = testability?.TestMappings.Count ?? 0,
                SetupBindingCount = testability?.SetupBindings.Count ?? 0,
                AttemptNumber = attemptNumber,
                SourceMemberId = candidateMethod.MemberId,
                SourceMethodName = candidateMethod.MethodName,
                SourceMethodSignature = candidateMethod.Signature,
                SourceMethodBaselineCoverage = candidateMethod.BaselineCoverage,
                SourceMethodComplexity = candidateMethod.ComplexityScore,
                BaselineTestState = candidateMethod.TestState.ToString(),
                BaselineTestMethod = candidateMethod.ExistingTestMethodName ?? string.Empty,
                GeneratedTestMethodName = testName,
                GeneratedTestCompiled = testCompiled,
                GeneratedTestExecuted = testExecuted,
                GeneratedTestPassed = testPassed,
                CoverageBefore = attempt.CoverageBefore,
                CoverageAfter = attempt.CoverageAfter,
                CoverageDelta = attempt.CoverageDelta,
                MutationScoreBefore = attempt.MutationScoreBefore,
                MutationScoreAfter = attempt.MutationScoreAfter,
                MutationScoreDelta = attempt.MutationScoreDelta,
                MutantKilled = null,
                OutcomeClassification = attempt.ObservedOutcome.ToString(),
                TaskChecks = AttemptCheck.Summarize(attempt.Checks),
                TaskSucceeded = attempt.ObservedOutcome == ToolObservedOutcome.ValidatedEvidencePositive,
                ValidatedSuccess = impact.ValidatedSuccess,
                ValidatedEvidencePositive = impact.ValidatedEvidencePositive,
                ValidatedLowImpact = impact.ValidatedLowImpact,
                ImpactEvaluable = impact.ImpactEvaluable,
                MetricImproved = impact.MetricImproved,
                PositiveImpact = impact.PositiveImpact,
                ProducedChange = attempt.ChangedFilesCount > 0,
                CoverageMeasurementStatus = attempt.CoverageMeasurementStatus,
                MutationMeasurementStatus = attempt.MutationMeasurementStatus,
                ImpactMeasurementStatus = attempt.ImpactMeasurementStatus,
                MeasurementPolicyVersion = attempt.MeasurementPolicyVersion,
                AssertionCount = assertions?.Counts.Total,
                AssertionStrength = assertions?.Counts.Strength,
                AssertionKinds = assertions?.Counts.Describe(),
                AssertionBasis = assertions?.Basis,
                ToolObservedOutcome = attempt.ObservedOutcome.ToString(),
                FailureKind = toolFailed ? "ToolExecution"
                    : attempt.FailureKind == TestFailureKind.None ? string.Empty : attempt.FailureKind.ToString(),
                FailureStage = toolFailed ? "tool" : attempt.FailureStage ?? string.Empty,
                FailureCategory = attempt.FailureCategory ?? attempt.RunStatus.ToString(),
                FailureSummary = attempt.FailureSummary ?? attempt.Notes,
                RoslynValidationSucceeded = false,
                RoslynValidationSkipped = true,
                UsageAvailable = attempt.UsageAvailable,
                UsageStatus = attempt.UsageStatus,
                UsageSource = attempt.UsageSource,
                UsagePolicyVersion = attempt.UsagePolicyVersion ?? string.Empty,
                InputTokens = attempt.InputTokens,
                OutputTokens = attempt.OutputTokens,
                EstimatedPromptTokens = attempt.EstimatedPromptTokens,
                TotalTokens = attempt.TotalTokens,
                CumulativeInputTokens = attempt.InputTokens,
                CumulativeOutputTokens = attempt.OutputTokens,
                CumulativeTokens = attempt.TotalTokens,
                GenerationDurationSeconds = attempt.GenerationDurationSeconds,
                ValidationDurationSeconds = attempt.ValidationDurationSeconds,
                TotalAttemptDurationSeconds = attempt.TotalAttemptDurationSeconds,
                GeneratedTestExecutionTimeMs = executionTimeMs,
                PromptVersion = AgentTaskCard.VersionFor(_activeTask.MayChange),
                GenerationAttemptId = 0,
                TestExecutionId = null,
                GeneratedTestMemberId = memberId,
                TestResultId = testResultId,
                ResumeStableKey = workItem.StableKey
            };
        }

        var rows = new List<ExperimentResultFileRow>
        {
            MakeRow(string.Empty, compiled, ran, allPassed, rowKind: "attempt")
        };

        var testResultDetails = attempt.PostAttemptTestRunId.HasValue
            ? await GetPostAttemptTestResultDetailsAsync(attempt.PostAttemptTestRunId.Value, cancellationToken)
            : [];
        var resolvedTestResults = testResultDetails
            .Select(x => (Result: x, MemberId: ResolvePostAttemptResultMemberId(x.MethodId, x.TestName, linkedMembers)))
            .ToList();

        foreach (var (memberId, memberName) in linkedMembers)
        {
            var memberResults = resolvedTestResults
                .Where(x => x.MemberId == memberId)
                .Select(x => x.Result)
                .ToList();
            rows.Add(MakeRow(
                memberName,
                compiled,
                memberResults.Count > 0,
                memberResults.Count > 0 &&
                memberResults.All(x => string.Equals(x.Outcome, "Passed", StringComparison.OrdinalIgnoreCase)),
                memberResults.Count > 0 ? memberResults.Sum(x => x.DurationMs) : null,
                "generated_test",
                memberId));
        }

        // Test-case rows are diagnostic only and are written to a separate export.
        if (attempt.PostAttemptTestRunId.HasValue)
        {
            foreach (var (testResult, memberId) in resolvedTestResults)
            {
                if (!memberId.HasValue) continue;
                rows.Add(MakeRow(
                    testResult.TestName,
                    compiled,
                    true,
                    string.Equals(testResult.Outcome, "Passed", StringComparison.OrdinalIgnoreCase),
                    testResult.DurationMs,
                    "test_result",
                    memberId,
                    testResult.Id));
            }
        }

        return rows;
    }

    /// <summary>
    /// Links a post-attempt test result to one of the attempt's generated test members.
    /// Result ingestion already resolved <paramref name="methodId"/> using the class-qualified
    /// name, so when it is set it decides the link: a baseline test sharing a generated test's
    /// method name (StudentListTest.TestRemoveStudent vs ProgramTest.TestRemoveStudent) resolves
    /// to its own member and is not credited to the tool. Name matching is only the fallback for
    /// results ingestion could not resolve (<paramref name="methodId"/> is 0).
    /// </summary>
    internal static int? ResolvePostAttemptResultMemberId(
        int? methodId,
        string testName,
        IReadOnlyList<(int MemberId, string Name)> linkedMembers)
    {
        if (methodId != null)
            return linkedMembers.Any(x => x.MemberId == methodId) ? methodId : null;

        return ResolveLinkedMemberId(testName, linkedMembers);
    }

    internal static int? ResolveLinkedMemberId(
        string testName,
        IReadOnlyList<(int MemberId, string Name)> linkedMembers)
    {
        if (string.IsNullOrEmpty(testName)) return null;
        var bare = StripTestArguments(testName);
        foreach (var (memberId, memberName) in linkedMembers)
        {
            if (string.Equals(bare, memberName, StringComparison.OrdinalIgnoreCase) ||
                bare.EndsWith("." + memberName, StringComparison.OrdinalIgnoreCase))
                return memberId;
        }

        return null;
    }

    /// <summary>
    /// Returns the aggregate coverage line rate and mutation score for a given test run.
    /// Returns (null, null) when <paramref name="testRunId"/> is null or no reports are found.
    /// </summary>
    internal async Task<(double? Coverage, double? MutationScore)> GetTestRunMetricsAsync(
        int? testRunId,
        CancellationToken cancellationToken)
    {
        if (!testRunId.HasValue) return (null, null);

        var coverage = await _dbContext.CoverageReports
            .Where(x => x.TestRunId == testRunId.Value)
            .OrderByDescending(x => x.Id)
            .Select(x => (double?)x.LineRate)
            .FirstOrDefaultAsync(cancellationToken);

        var mutation = await _dbContext.MutationTestingReports
            .Where(x => x.TestRunId == testRunId.Value)
            .OrderByDescending(x => x.Id)
            .Select(x => (double?)x.MutationScore)
            .FirstOrDefaultAsync(cancellationToken);

        return (coverage, mutation);
    }

    internal async Task<double?> GetMemberCoverageForTestRunAsync(
        int? testRunId,
        int memberId,
        CancellationToken cancellationToken)
    {
        if (!testRunId.HasValue || memberId <= 0) return null;

        return await (
            from report in _dbContext.CoverageReports
            join memberCoverage in _dbContext.MemberCoverages on report.Id equals memberCoverage.CoverageReportId
            where report.TestRunId == testRunId.Value
                  && report.MeasurementPolicyVersion == "coverage-integrity-v1"
                  && report.HasUsableCoverage
                  && memberCoverage.MemberId == memberId
                  && memberCoverage.AttributionStatus == "Mapped"
            orderby report.Id descending, memberCoverage.Id descending
            select (double?)memberCoverage.LineRate
        ).FirstOrDefaultAsync(cancellationToken);
    }

    /// <summary>
    /// Returns all test results for a post-attempt test run as (TestName, Outcome) pairs.
    /// </summary>
    internal async Task<List<(string TestName, string Outcome)>> GetPostAttemptTestResultsAsync(
        int testRunId,
        CancellationToken cancellationToken)
    {
        var rows = await _dbContext.TestResults
            .Where(x => x.TestRunId == testRunId)
            .OrderBy(x => x.TestName)
            .Select(x => new { x.TestName, x.Outcome })
            .ToListAsync(cancellationToken);
        return rows.Select(x => (x.TestName, x.Outcome)).ToList();
    }

    private async Task<List<PostAttemptTestResultDetail>> GetPostAttemptTestResultDetailsAsync(
        int testRunId,
        CancellationToken cancellationToken)
    {
        return await _dbContext.TestResults
            .Where(x => x.TestRunId == testRunId)
            .OrderBy(x => x.TestName)
            .Select(x => new PostAttemptTestResultDetail(
                x.Id,
                x.MethodId,
                x.TestName,
                x.Outcome,
                x.Duration.TotalMilliseconds))
            .ToListAsync(cancellationToken);
    }

    internal async Task<Dictionary<string, double>> GetPostAttemptTestDurationsAsync(
        int testRunId,
        CancellationToken cancellationToken)
    {
        var rows = await _dbContext.TestResults
            .Where(x => x.TestRunId == testRunId)
            .Select(x => new { x.TestName, x.Duration })
            .ToListAsync(cancellationToken);

        return rows
            .GroupBy(x => x.TestName, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(
                x => x.Key,
                x => x.Sum(row => row.Duration.TotalMilliseconds),
                StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Returns the member IDs and names of test members linked to a tool attempt via
    /// <c>attempt_tests</c>, ordered by name.
    /// </summary>
    internal async Task<List<(int MemberId, string Name)>> GetLinkedTestMembersAsync(
        int toolAttemptId,
        CancellationToken cancellationToken)
    {
        var rows = await (
            from test in _dbContext.AttemptTests
            join member in _dbContext.Members on test.MemberId equals member.Id
            where test.AttemptId == toolAttemptId
            orderby member.Name
            select new { MemberId = member.Id, member.Name }
        ).ToListAsync(cancellationToken);
        return rows.Select(x => (x.MemberId, x.Name)).ToList();
    }

    /// <summary>
    /// Returns the member names of test members linked to a tool attempt via
    /// <c>attempt_tests</c>.
    /// </summary>
    internal async Task<List<string>> GetLinkedTestMemberNamesAsync(
        int toolAttemptId,
        CancellationToken cancellationToken)
    {
        var members = await GetLinkedTestMembersAsync(toolAttemptId, cancellationToken);
        return members.Select(x => x.Name).ToList();
    }

    /// <summary>
    /// Strips display arguments appended by test frameworks to parameterized test names.
    /// xUnit [Theory] tests write names like "Ns.Class.Method(x: 1, y: 2)" into TRX files;
    /// stripping to "Ns.Class.Method" lets the name match the bare Roslyn member name.
    /// </summary>
    internal static string StripTestArguments(string testName)
    {
        var idx = testName.IndexOf('(');
        return idx >= 0 ? testName[..idx].TrimEnd() : testName;
    }

    private sealed record PostAttemptTestResultDetail(
        int Id,
        int? MethodId,
        string TestName,
        string Outcome,
        double DurationMs);

    /// <summary>
    /// Returns the most recent recorded execution duration for the baseline test, in milliseconds.
    /// Looks up by member ID first (exact), then falls back to a name prefix match.
    /// Returns null when no data is available.
    /// </summary>
    private async Task<double?> GetBaselineTestExecutionTimeMsAsync(
        string? testMethodName,
        int? memberId,
        CancellationToken cancellationToken)
    {
        if (_context.Project.DbId == 0 || (string.IsNullOrWhiteSpace(testMethodName) && !memberId.HasValue))
            return null;

        if (memberId.HasValue)
        {
            var byMemberId =
                from testResult in _dbContext.TestResults
                join testRun in _dbContext.TestRuns on testResult.TestRunId equals testRun.Id
                where testResult.MethodId == memberId.Value
                orderby testRun.Id descending, testResult.Id descending
                select (double?)testResult.Duration.TotalMilliseconds;

            var resultByMemberId = await byMemberId.FirstOrDefaultAsync(cancellationToken);
            if (resultByMemberId.HasValue) return resultByMemberId;
        }

        if (string.IsNullOrWhiteSpace(testMethodName)) return null;

        return await (
                from testResult in _dbContext.TestResults
                join testRun in _dbContext.TestRuns on testResult.TestRunId equals testRun.Id
                where testResult.TestName == testMethodName ||
                      EF.Functions.Like(testResult.TestName, "%." + testMethodName) ||
                      EF.Functions.Like(testResult.TestName, "%+" + testMethodName)
                orderby testRun.Id descending, testResult.Id descending
                select (double?)testResult.Duration.TotalMilliseconds)
            .FirstOrDefaultAsync(cancellationToken);
    }

    /// <summary>
    /// Records the baseline test's smells and code metrics while the workspace still matches the
    /// pinned commit. Both are read from the database, and the tool lane re-runs project
    /// analysis, code metrics and smell collection on the workspace an attempt produced. Reading
    /// them later therefore describes the attempt's tests rather than the baseline: a generated
    /// test that repeats an existing assertion makes the untouched baseline method acquire a
    /// duplicate-assertion smell it does not have at the pinned commit. Snapshotting once keeps
    /// the baseline identical across attempts and comparable between lanes.
    /// </summary>
    private async Task CaptureBaselineSnapshotAsync(
        IReadOnlyList<CandidateMethod> candidateMethods,
        CancellationToken cancellationToken)
    {
        foreach (var method in candidateMethods)
        {
            if (!method.ExistingTestMemberId.HasValue) continue;
            var memberId = method.ExistingTestMemberId.Value;

            if (!_baselineSmellSnapshot.ContainsKey(memberId))
                _baselineSmellSnapshot[memberId] = await QueryTestSmellSummaryAsync(
                    method.ExistingTestMethodName,
                    memberId,
                    cancellationToken);

            if (!_baselineMetricSnapshot.ContainsKey(memberId))
                _baselineMetricSnapshot[memberId] = await QueryMemberCodeMetricsAsync(
                    memberId,
                    cancellationToken);
        }
    }

    /// <summary>
    /// Returns the snapshotted baseline smells when one was captured, so the value cannot drift
    /// as later analysis passes refresh the database. Falls back to a live query.
    /// </summary>
    private async Task<string> GetBaselineTestSmellsAsync(
        string? testName,
        int? memberId,
        CancellationToken cancellationToken)
    {
        if (memberId.HasValue && _baselineSmellSnapshot.TryGetValue(memberId.Value, out var snapshot))
            return snapshot;

        return await QueryTestSmellSummaryAsync(testName, memberId, cancellationToken);
    }

    private async Task<MemberCodeMetricColumns?> GetBaselineMemberCodeMetricsAsync(
        int? memberId,
        CancellationToken cancellationToken)
    {
        if (memberId.HasValue && _baselineMetricSnapshot.TryGetValue(memberId.Value, out var snapshot))
            return snapshot;

        return await QueryMemberCodeMetricsAsync(memberId, cancellationToken);
    }

    private async Task<MemberCodeMetricColumns?> QueryMemberCodeMetricsAsync(
        int? memberId,
        CancellationToken cancellationToken)
    {
        if (!memberId.HasValue) return null;

        var metric = await _dbContext.CodeMetrics
            .Where(x => x.MemberId == memberId.Value)
            .OrderByDescending(x => x.Id)
            .FirstOrDefaultAsync(cancellationToken);

        return metric == null
            ? null
            : new MemberCodeMetricColumns(
                metric.MaintainabilityIndex,
                metric.CyclomaticComplexity,
                metric.ClassCoupling,
                metric.DepthOfInheritance,
                metric.SourceLinesOfCode,
                metric.ExecutableLinesOfCode);
    }

    private async Task<string> QueryTestSmellSummaryAsync(
        string? testName,
        int? memberId,
        CancellationToken cancellationToken)
    {
        if (_context.Project.DbId == 0 && !memberId.HasValue && string.IsNullOrWhiteSpace(testName))
            return string.Empty;

        var query = _dbContext.TestSmells.AsQueryable();

        if (memberId.HasValue)
            query = query.Where(x => x.MemberId == memberId.Value);
        else if (!string.IsNullOrWhiteSpace(testName))
            query = query.Where(x => x.TestMethodName == testName);
        else
            return string.Empty;

        var smells = await query
            .GroupBy(x => x.SmellName)
            .Select(x => new { Name = x.Key, Count = x.Count() })
            .OrderByDescending(x => x.Count)
            .ThenBy(x => x.Name)
            .ToListAsync(cancellationToken);

        return smells.Count == 0
            ? "None"
            : string.Join("; ", smells.Select(x => $"{x.Name}={x.Count}"));
    }

    private static string ResolveResultsFilePath(ExperimentConfig config)
    {
        return ExperimentResultsWriter.ResolveResultsFilePath(config);
    }

    /// <summary>
    /// Resolves the generation-lane arms for a run. An explicit ExperimentConfig.LlmArms list wins;
    /// otherwise one arm is produced per included provider using that provider's configured model,
    /// which is what configs written before arms existed expect.
    /// </summary>
    private List<GenerationLlmArm> GetLlmArmsToTest(ExperimentConfig config)
    {
        // Only a model needs one.
        if (config.Approaches.All(x => x == TestGenerationApproach.Deletion)) return [];

        if (config.LlmArms.Count == 0)
            return GetProvidersToTest(config)
                .Select(x => GenerationLlmArm.ForProvider(x, ResolveModelName(x)))
                .ToList();

        var defaultProvider = _config.TestingConfig.GenerationConfig.Provider;

        return config.LlmArms
            .Select(arm =>
            {
                var provider = arm.Provider ?? defaultProvider;
                var providerConfig = _config.AiProviderConfig.GetProviderConfig(provider)
                                     ?? throw new InvalidOperationException(
                                         $"LLM arm '{arm.Id}' names provider '{provider}', which has no config section.");

                return new GenerationLlmArm
                {
                    Id = arm.Id,
                    Provider = provider,
                    ModelName = string.IsNullOrWhiteSpace(arm.Model) ? providerConfig.Model : arm.Model,
                    Endpoint = string.IsNullOrWhiteSpace(arm.Endpoint) ? null : arm.Endpoint
                };
            })
            .ToList();
    }

    private List<AiProvider> GetProvidersToTest(ExperimentConfig config)
    {
        var providers = config.IncludeProviders.Any()
            ? config.IncludeProviders.Select(ParseConfiguredProvider).Distinct().ToList()
            : _config.AiProviderConfig.ProviderConfigs
                .Where(AiProviderConfigurationRules.IsUsable)
                .Select(x => x.Provider)
                .Distinct()
                .ToList();

        if (providers.Count == 0)
            throw new InvalidOperationException(
                "No usable AI providers were found in AiProviderConfig. Configure at least one provider before running experiments.");

        if (!string.IsNullOrWhiteSpace(config.PreferredProvider))
        {
            var preferred = ParseConfiguredProvider(config.PreferredProvider);
            if (providers.Remove(preferred))
                providers.Insert(0, preferred);
        }

        return providers;
    }

    private AiProvider ParseConfiguredProvider(string providerName)
    {
        if (!Enum.TryParse<AiProvider>(providerName, true, out var provider) || provider == AiProvider.None)
            throw new InvalidOperationException($"Unknown AI provider '{providerName}'.");

        var providerConfig = _config.AiProviderConfig.GetProviderConfig(provider);
        if (providerConfig == null || !AiProviderConfigurationRules.IsUsable(providerConfig))
        {
            var detail = providerConfig == null
                ? "Provider config section is missing."
                : AiProviderConfigurationRules.GetValidationError(providerConfig) ?? "Provider config is invalid.";
            throw new InvalidOperationException(
                $"Provider '{provider}' is not configured for experiment use. {detail}");
        }

        return provider;
    }

    private string ResolveModelName(AiProvider provider)
    {
        return _config.AiProviderConfig.GetProviderConfig(provider)?.Model ?? string.Empty;
    }

    private async Task SaveGenerationAttemptAsync(GenerationAttempt attempt, CancellationToken cancellationToken)
    {
        try
        {
            await _attemptRepo.EndAsync(attempt, cancellationToken);
            if (attempt.TestExecution is { Id: > 0, Assertions: { } assertions } test)
                await _assertionStrengthRepository.SaveForAttemptTestAsync(test.Id, assertions, cancellationToken);
        }
        catch (DbUpdateException ex)
        {
            var detail = BuildPersistenceErrorDetails(ex);
            _context.Project.Logger?.Error(
                "Failed to persist generation attempt {CandidateMethodId}/{Provider}/{BudgetMode}/{AttemptNumber}: {Details}",
                attempt.CandidateMethodId,
                attempt.Provider,
                attempt.BudgetMode,
                attempt.AttemptNumber,
                detail);
            throw new InvalidOperationException(
                $"Failed to persist generation attempt {attempt.CandidateMethodId}/{attempt.Provider}/{attempt.BudgetMode}/{attempt.AttemptNumber}: {detail}",
                ex);
        }
    }

    private GenerationAttempt CreateAttempt(
        CandidateMethod candidate,
        ExperimentMatrixWorkItem workItem,
        CandidateMethodContext context,
        GenerationExperimentMatrixItem matrixItem,
        int attemptNumber)
    {
        return new GenerationAttempt
        {
            CandidateMethodId = candidate.Id,
            ExperimentMatrixWorkItemId = workItem.Id,
            Provider = matrixItem.Provider,
            ModelName = matrixItem.ModelName,
            GenerationApproach = matrixItem.Approach,
            MetricsPath = matrixItem.MetricsPath,
            ContextMode = matrixItem.ContextMode,
            BudgetMode = matrixItem.BudgetMode,
            AblationVariantId = matrixItem.Steps.VariantId,
            StepConfigJson = JsonSerializer.Serialize(matrixItem.Steps),
            AttemptNumber = attemptNumber,
            AccessPathJson = DescribeAccessPath(context),
            WorkspaceIntegrityStatus = WorkspaceIntegrityStatus.VerifiedClean.ToString(),
            StartedAt = DateTime.UtcNow
        };
    }

    private static string DescribeAccessPath(CandidateMethodContext? context)
    {
        if (context?.Testability == null) return string.Empty;

        var testability = context.Testability;
        var selected = testability.AccessPaths.FirstOrDefault();
        return new AttemptAccessPath(
            testability.Visibility.ToString(),
            ResolveReportedAccessStrategy(testability).ToString(),
            selected == null ? string.Empty : string.Join(">", selected.PathMemberIds),
            testability.TestMappings.Count,
            testability.SetupBindings.Count).ToJson();
    }

    internal static void ApplyCumulativeTokenUsage(
        GenerationAttempt attempt,
        ref int? cumulativeInputTokens,
        ref int? cumulativeOutputTokens)
    {
        if (!attempt.IsRepairAttempt)
        {
            cumulativeInputTokens = 0;
            cumulativeOutputTokens = 0;
        }

        cumulativeInputTokens = cumulativeInputTokens.HasValue && attempt.InputTokens.HasValue
            ? checked(cumulativeInputTokens.Value + attempt.InputTokens.Value)
            : null;
        cumulativeOutputTokens = cumulativeOutputTokens.HasValue && attempt.OutputTokens.HasValue
            ? checked(cumulativeOutputTokens.Value + attempt.OutputTokens.Value)
            : null;
        attempt.ChainCumulativeInputTokens = cumulativeInputTokens;
        attempt.ChainCumulativeOutputTokens = cumulativeOutputTokens;
    }

    private static string BuildPersistenceErrorDetails(DbUpdateException exception)
    {
        var messages = new List<string>();
        Exception? current = exception;

        while (current != null)
        {
            if (!string.IsNullOrWhiteSpace(current.Message)) messages.Add(current.Message);

            current = current.InnerException;
        }

        return string.Join(" | ", messages.Distinct());
    }

    internal static TestAccessStrategy ResolveReportedAccessStrategy(SourceMemberTestability testability)
    {
        return testability.AccessPaths.FirstOrDefault()?.Strategy ?? TestAccessStrategy.Unknown;
    }

    private sealed record MemberCodeMetricColumns(
        int MaintainabilityIndex,
        int CyclomaticComplexity,
        int ClassCoupling,
        int DepthOfInheritance,
        int SourceLinesOfCode,
        int ExecutableLinesOfCode);

}
