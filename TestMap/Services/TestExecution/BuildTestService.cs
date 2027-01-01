using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using TestMap.App;
using TestMap.Models.Code;
using TestMap.Models.Configuration.Runtime;
using TestMap.Models.Coverage;
using TestMap.Models.Results;
using TestMap.Persistence.Ef.Repositories;
using TestMap.Persistence.Ef.Repositories.Testing;
using TestMap.Rules;
using TestMap.Services.AgentTools;
using TestMap.Services.ProjectDiscovery;
using TestMap.Services.ProjectDiscovery.Ci;
using TestMap.Services.StaticAnalysis;
using TestMap.Services.StaticAnalysis.Assertions;
using TestMap.Services.TestExecution.Collection;
using TestMap.Services.TestExecution.Images;
using TestMap.Services.TestExecution.Machine;
using TestMap.Services.TestExecution.Plan;

namespace TestMap.Services.TestExecution;

public class BuildTestService : IBuildTestService
{
    private readonly ProjectContext _context;
    private readonly BuildTestResultCollector _resultCollector;
    private readonly ProjectRepository _projectRepository;
    private readonly TestRunRepository _testRunRepository;
    private readonly TestResultRepository _testResultRepository;
    private readonly EnvironmentRecordRepository _environmentRecordRepository;
    private readonly CallFailureService _callFailureService;
    private readonly ProjectArtifactCleanupService _artifactCleanupService;
    private readonly DockerRuntimePathMapper _pathMapper;
    private readonly IDockerCli _docker;
    private readonly RepositoryImageService _repositoryImages;
    private readonly MachineService _machine;
    private readonly CollectedResultsStore _collectedResults;
    private DockerContainerIdentity _container = null!;
    private string _runId = string.Empty;
    private string _runDate = string.Empty;
    private string? _dockerContextOverride;
    private IReadOnlyList<PlannedMutation> _plannedMutations = [];
    private IReadOnlyCollection<StrykerMutationResults> _latestMutationReports = [];
    private IReadOnlyList<string> _withoutResults = [];

    /// <summary>Set once a baseline chose the repository's own image. From then on nothing runs in the shared one.</summary>
    private OwnImage? _ownImage;

    /// <summary>The image that <see cref="DescribeCollectionAsync"/> found.</summary>
    private OwnImage? _found;

    /// <summary>Set by <see cref="UseCollectedAsync"/>: the baseline that the experiment starts from.</summary>
    private TestRunModel? _collected;

    public string? LatestLogPath { get; private set; }
    public List<TestResultModel> LatestTestResults { get; private set; } = new();
    public string LatestTestResultRaw { get; private set; } = "";
    public string LatestCoverageReportRaw { get; private set; } = "";
    public string LatestCoverageReportNormalizedRaw { get; private set; } = "";
    public string LatestMutationReportRaw { get; private set; } = "";
    public double? LatestMutationScore { get; private set; }
    public string? LatestStructuredErrors { get; private set; }
    public CoverageReportModel? LatestCoverageReport { get; private set; }
    public FailureAnalysisModel? LatestFailureAnalysis { get; private set; }
    public bool LatestSuccess { get; private set; }
    public bool LatestRestoreSucceeded { get; private set; }
    public bool LatestBuildSucceeded { get; private set; }
    public bool LatestTestsExecuted { get; private set; }
    public string LatestDockerContext { get; private set; } = string.Empty;
    public string LatestDockerOs { get; private set; } = string.Empty;
    public int LatestCoverage { get; private set; }

    /// <summary>How long this repository has waited for its turns on the machine so far.</summary>
    public TimeSpan Waited => _machine.Waited;

    public BuildTestService(
        ProjectContext context,
        BuildTestResultCollector resultCollector,
        ProjectRepository projectRepository,
        TestRunRepository testRunRepository,
        TestResultRepository testResultRepository,
        EnvironmentRecordRepository environmentRecordRepository,
        CallFailureService callFailureService,
        ProjectArtifactCleanupService artifactCleanupService,
        DockerRuntimePathMapper pathMapper,
        IDockerCli docker,
        RepositoryImageService repositoryImages,
        CollectedResultsStore collectedResults,
        MachineService machine)
    {
        _machine = machine;
        _context = context;
        _resultCollector = resultCollector;
        _projectRepository = projectRepository;
        _testRunRepository = testRunRepository;
        _testResultRepository = testResultRepository;
        _environmentRecordRepository = environmentRecordRepository;
        _callFailureService = callFailureService;
        _artifactCleanupService = artifactCleanupService;
        _pathMapper = pathMapper;
        _docker = docker;
        _repositoryImages = repositoryImages;
        _collectedResults = collectedResults;
    }

    public async Task<TestRunModel> BuildTestAsync(BuildTestRunRequest request)
    {
        ResetLatestState();
        _artifactCleanupService.CleanupProjectDirectory(false);

        _runId = request.ReportRole switch
        {
            TestReportRole.RepositoryBaseline => "baseline_" + Guid.NewGuid(),
            TestReportRole.TargetedBaseline => "targeted_baseline_" + Guid.NewGuid(),
            _ => "attempt_" + Guid.NewGuid()
        };
        _container = CreateContainerIdentity();
        _runDate = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss");

        var result = request.IsBaseline ? new TestRunModel() : new GeneratedTestRunModel();
        string? processDiagnostics = null;
        if (request.IsForExperiment && _collected is { } earlier)
        {
            ShowCollected(earlier);
            return earlier;
        }

        try
        {
            if (request.IsBaseline)
                await RunBaselineAsync(request);
            else if (string.IsNullOrWhiteSpace(request.TargetProjectPath))
                throw new InvalidOperationException("Iteration test runs require a target test project path.");
            else
                await RunMethodAsync(request);

            await CollectAndMapResultsAsync(request.CreateCoverageReportScope(), request.Attempt);
            LatestCoverage = LatestCoverageReport != null ? (int)(LatestCoverageReport.LineRate * 100) : 0;

            if (LatestTestResults.Count == 0 && !string.IsNullOrWhiteSpace(LatestLogPath))
                LatestFailureAnalysis = await AnalyzeFailureFromLogsAsync();

            if (LatestFailureAnalysis == null &&
                LatestTestResults.Count == 0 &&
                LatestCoverageReport == null &&
                !string.IsNullOrWhiteSpace(LatestLogPath))
                LatestFailureAnalysis = new FailureAnalysisModel
                {
                    Stage = "test",
                    Category = "missing_test_artifacts",
                    Summary = "The container run did not produce test results or coverage artifacts.",
                    RemediationSuggestion =
                        "Inspect the stored docker log for test host, collector, or target framework failures.",
                    Evidence = await ReadLatestLogAsync(CancellationToken.None) ?? string.Empty,
                    Source = "runner"
                };

            // The other tests have results, which are stored. But a part that ran nothing must not pass for a success.
            if (LatestFailureAnalysis == null && _withoutResults.Count > 0)
                LatestFailureAnalysis = new FailureAnalysisModel
                {
                    Stage = "test",
                    Category = "tests_not_run",
                    Summary = $"No test ran in {string.Join(", ", _withoutResults)}.",
                    RemediationSuggestion =
                        "Look at the step's commands in steps/ and at the docker log: the target framework may not be one of the project's, or the time limit ended the tests.",
                    Evidence = string.Empty,
                    Source = "plan"
                };
        }
        catch (RepositoryImageException ex)
        {
            await EnsureDiagnosticLogAsync(ex.Message);
            LatestFailureAnalysis = ex.ToFailureAnalysis();
            LatestRestoreSucceeded = ex.Phase is ImagePhase.Build or ImagePhase.Check;
            LatestBuildSucceeded = ex.Phase is ImagePhase.Check;
            LatestTestsExecuted = ex.Phase is ImagePhase.Check;
            _context.Project.Logger?.Error(
                "The repository gets no image. Phase {Phase}: {Reason}", ex.Phase, ex.Message);
        }
        catch (ProcessExecutionException ex)
        {
            processDiagnostics = ex.ToDiagnosticText();
            await EnsureDiagnosticLogAsync(processDiagnostics);
            LatestFailureAnalysis = await AnalyzeFailureAsync(processDiagnostics);
            _context.Project.Logger?.Error(ex, "Build/test process execution failed.");
        }
        catch (Exception ex)
        {
            processDiagnostics = ex.ToString();
            await EnsureDiagnosticLogAsync(processDiagnostics);
            LatestFailureAnalysis = await AnalyzeFailureAsync(processDiagnostics);
            _context.Project.Logger?.Error(ex, "Build/test execution failed.");
        }
        finally
        {
            await SaveRunAsync(request, result);
        }

        return result;
    }

    private async Task SaveRunAsync(BuildTestRunRequest request, TestRunModel result)
    {
        LatestSuccess = DetermineSuccess();

        result.RunId = _runId;
        result.RunDate = _runDate;
        result.Coverage = LatestCoverage;
        result.MutationScore = LatestMutationScore;
        result.LogPath = LatestLogPath ?? string.Empty;
        result.Results = LatestTestResults;
        result.Success = LatestSuccess;
        result.FailureAnalysis = LatestFailureAnalysis;
        result.ReportRole = request.ReportRole;

        if (result is GeneratedTestRunModel generated)
        {
            generated.CoveredMethod = request.CoveredMethodName ?? string.Empty;
            var resolution = CoverageTargetResolver.Resolve(LatestCoverageReport, request.TargetMember);
            generated.MethodCoverage = resolution.LineRate;
            generated.MethodCoverageStatus = resolution.Status;
            generated.MethodCoverageReason = resolution.Reason;
        }

        var testRunId = await _testRunRepository.InsertOrUpdateAsync(result);
        result.DbId = testRunId;
        await _resultCollector.LinkCoverageReportAsync(testRunId, LatestCoverageReport);
        if (LatestTestResults.Count > 0) await _testResultRepository.InsertAsync(LatestTestResults, testRunId);
        if (request.IsBaseline) await _resultCollector.CheckFoundTestsAsync(testRunId);
        if (_latestMutationReports.Count > 0)
            await _resultCollector.PersistMutationReportsAsync(
                testRunId,
                _latestMutationReports,
                request.CreateMutationReportScope());

        var analyzedCommit = _context.Project.Commit ?? _context.CurrentCommit;
        if (!string.IsNullOrWhiteSpace(analyzedCommit))
        {
            _context.Project.LastAnalyzedCommit = analyzedCommit;
            await _projectRepository.InsertOrUpdateAsync(_context.Project);
        }

        if (request.IsBaseline && _ownImage is { Image: { IsSaved: true } image } own && HasEveryResult())
            await _collectedResults.SaveAsync(_runId, await CollectionKeyAsync(image, own));

        _artifactCleanupService.CleanupProjectDirectory(ShouldPreserveArtifactsAfterRun());
    }

    /// <summary>Whether a later experiment can do without running this baseline again.</summary>
    private bool HasEveryResult()
    {
        return LatestFailureAnalysis == null &&
               LatestTestResults.Count > 0 &&
               LatestCoverageReport?.HasUsableCoverage == true &&
               _latestMutationReports.Count > 0 && _latestMutationReports.Count == _plannedMutations.Count;
    }

    private async Task<string> CollectionKeyAsync(PreparedImage image, OwnImage own)
    {
        return CollectionRules.Key(new CollectionInputs
        {
            Image = image.Id,
            Tools = image.Tools,
            StrykerConcurrency = StrykerConcurrency,
            Machine = await _machine.DescribeAsync(own.DockerContext),
            Commit = ImageCommit,
            Plan = PlanChecksum(own.Environment),
            Assertions = ProjectAssertionList.ForRepository(
                _context.Project.Config.TestingConfig, _context.Project.Owner, _context.Project.RepoName).Checksum,
            CallDepth = _context.Project.Config.TestingConfig.GenerationConfig.TargetSelection.MaxTestCodeDepth,
            Layout = CollectedResultsStore.Layout,
            Libraries = AnalysisLibraries.Versions
        });
    }

    /// <summary>
    /// Of every command that the baseline runs. The time limits are the same for every config here, because they aren't part of
    /// what a collection is made with. The setting for Stryker's sessions is too, because the key names it by itself.
    /// </summary>
    private string PlanChecksum(RepositoryEnvironment environment)
    {
        var limits = new StepLimitConfig { BuildMinutes = 1, TestMinutes = 1, MutationMinutes = 1 };
        var plan = PlanWriter.ForRepository(
            "run", _pathMapper.GetProjectRoot(ResolveDockerContext(environment.RequiresWindows)), environment, limits,
            1).Plan;
        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(plan.ToJson())))[..12];
    }

    public async Task<DockerCompilationValidationResult> ValidateBuildAsync(
        string projectPath,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(projectPath) || !File.Exists(projectPath))
            return DockerCompilationValidationResult.Failure($"Test project file was not found: {projectPath}");

        ResetLatestState();
        _artifactCleanupService.CleanupProjectDirectory(false);
        _runId = $"compile_{Guid.NewGuid()}";
        _container = CreateContainerIdentity();
        _runDate = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss");

        try
        {
            LatestLogPath = ContainerLogPath;
            var exitCode = _ownImage != null
                ? await BuildInOwnImageAsync(_ownImage, projectPath)
                : await BuildInSharedImageAsync(projectPath);
            var log = await ReadLatestLogAsync(cancellationToken) ?? string.Empty;
            if (exitCode == 0) return DockerCompilationValidationResult.Success(log);

            LatestStructuredErrors = SerializeBuildDiagnostics(log);
            return DockerCompilationValidationResult.Failure(log, LatestStructuredErrors);
        }
        catch (ProcessExecutionException ex)
        {
            return await FailToBuildAsync(ex.ToDiagnosticText(), cancellationToken);
        }
        catch (Exception ex)
        {
            return await FailToBuildAsync(ex.ToString(), cancellationToken);
        }
    }

    private async Task<DockerCompilationValidationResult> FailToBuildAsync(
        string diagnostics, CancellationToken cancellationToken)
    {
        await EnsureDiagnosticLogAsync(diagnostics);
        var log = await ReadLatestLogAsync(cancellationToken) ?? diagnostics;
        LatestStructuredErrors = SerializeBuildDiagnostics(log);
        return DockerCompilationValidationResult.Failure(log, LatestStructuredErrors);
    }

    private bool ShouldPreserveArtifactsAfterRun()
    {
        return !LatestSuccess || _context.Project.Config.RuntimeConfig.Project.KeepProjectFiles;
    }

    private async Task RunBaselineAsync(BuildTestRunRequest request)
    {
        if (request.Solutions.Count == 0)
            throw new InvalidOperationException("Baseline test runs require at least one solution.");

        var environment = DecideEnvironment(request.Solutions, request.UseRepositoryImage);
        var baselineFramework = environment.TargetFramework;
        var previousDockerContextOverride = _dockerContextOverride;
        _dockerContextOverride = ResolveDockerContext(environment.RequiresWindows);
        _ownImage = environment.ImageDotNet == null ? null : new OwnImage(CurrentDockerContext, environment, null);
        await SaveEnvironmentAsync(request.Solutions, environment);

        if (string.IsNullOrWhiteSpace(baselineFramework))
            _context.Project.Logger?.Information(
                "The baseline runs in the Docker context '{DockerContext}', without a common target framework.",
                CurrentDockerContext);
        else
            _context.Project.Logger?.Information(
                "The baseline runs in the Docker context '{DockerContext}', with the target framework '{TargetFramework}'.",
                CurrentDockerContext,
                baselineFramework);

        try
        {
            LatestLogPath = ContainerLogPath;
            LatestDockerContext = CurrentDockerContext;
            LatestDockerOs = ResolveDockerOs(LatestDockerContext);
            var prepared = PlanWriter.ForRepository(
                _runId, _pathMapper.GetProjectRoot(CurrentDockerContext), environment, Limits, StrykerConcurrency);
            _plannedMutations = prepared.Mutations;

            if (environment.ImageDotNet != null)
            {
                await RunBaselineInOwnImageAsync(request, environment, prepared);
                return;
            }

            var steps = await StartSharedStepsAsync(prepared);
            var build = await steps.RunAsync(PlanSteps.Build, []);
            if (build.ExitCode != 0)
                throw new ProcessExecutionException(
                    "dotnet", "build", $"The step {PlanSteps.Build} ended with exit code {build.ExitCode}.", string.Empty,
                    build.ExitCode);
            LatestRestoreSucceeded = true;
            LatestBuildSucceeded = true;

            var tests = await TestsRun.RunAsync(prepared, steps.RunAsync);
            LatestTestsExecuted = true;
            await FinishCoverageAsync(tests, () => steps.RunAsync(PlanSteps.Merge, []));
            if (prepared.Mutations.Count > 0) WarnAboutTheLimit(await steps.RunAsync(PlanSteps.Mutation, []));
        }
        finally
        {
            _dockerContextOverride = previousDockerContextOverride;
        }
    }

    /// <summary>
    /// The first of the three check runs is the baseline, so the tests don't run a fourth time. No container
    /// gets the checkout: the results come out as files.
    /// </summary>
    private async Task RunBaselineInOwnImageAsync(
        BuildTestRunRequest request, RepositoryEnvironment environment, PreparedPlan prepared)
    {
        var image = await CreateImageRequestAsync(CurrentDockerContext, environment, prepared);
        var (own, tests) = await _repositoryImages.PrepareAsync(image);
        _ownImage = _ownImage! with { Image = own };
        try
        {
            LatestRestoreSucceeded = true;
            LatestBuildSucceeded = true;
            LatestTestsExecuted = true;

            await FinishCoverageAsync(tests, () => _repositoryImages.MergeCoverageAsync(image, own, tests, null));
            if (prepared.Mutations.Count > 0) WarnAboutTheLimit(await _repositoryImages.RunMutationAsync(image, own));
        }
        finally
        {
            if (!request.IsForExperiment) await ReleaseImageAsync();
        }
    }

    /// <summary>Merges the coverage files, when there are any, and writes down how they came about.</summary>
    private async Task FinishCoverageAsync(TestsRun tests, Func<Task<StepRecord>> merge)
    {
        _withoutResults = tests.WithoutResults();
        var record = tests.HasCoverage ? await merge() : null;
        var folder = Path.Combine(_context.Project.DirectoryPath, PlanWriter.CoverageFolder);
        Directory.CreateDirectory(folder);
        await File.WriteAllTextAsync(
            Path.Combine(folder, TestsRun.DescriptionFile(_runId)),
            tests.DescribeCoverage(record, _context.Project.DirectoryPath));
    }

    private void WarnAboutTheLimit(StepRecord mutation)
    {
        foreach (var command in mutation.TimedOut)
            _context.Project.Logger?.Warning(
                "Stryker was ended after {Minutes} minutes, so there is no mutation score for {Target}. The limit is " +
                "Docker.Limits.MutationMinutes in the config.",
                Limits.MutationMinutes, _plannedMutations.FirstOrDefault(x => x.Name == command.Name)?.Target.Path);
    }

    /// <summary>The steps of one run in the shared image, with the checkout mounted.</summary>
    private async Task<SharedImageSteps> StartSharedStepsAsync(PreparedPlan prepared)
    {
        await RunnerFiles.WriteAsync(StepsDirectory, prepared.Plan);
        return new SharedImageSteps(
            _context, _docker, CurrentDockerContext, ValidationDockerImage, _container, WindowsNetwork, StepsDirectory,
            ContainerLogPath, _machine, _runId);
    }

    private async Task<RepositoryImageRequest> CreateImageRequestAsync(
        string dockerContext, RepositoryEnvironment environment, PreparedPlan prepared)
    {
        await RunnerFiles.SavePlanAsync(StepsDirectory, prepared.Plan);
        return CreateImageRequest(dockerContext, environment, prepared);
    }

    private RepositoryImageRequest CreateImageRequest(
        string dockerContext, RepositoryEnvironment environment, PreparedPlan prepared)
    {
        return new RepositoryImageRequest
        {
            DockerContext = dockerContext,
            Name = environment.Image,
            Commit = ImageCommit,
            ToolsImage = ValidationDockerImage,
            Environment = environment,
            Prepared = prepared,
            StepsDirectory = StepsDirectory,
            Container = _container,
            LogPath = ContainerLogPath
        };
    }

    /// <summary>For asking about an image without running anything in it.</summary>
    private PreparedPlan NoPlan(string dockerContext)
    {
        var root = _pathMapper.GetProjectRoot(dockerContext);
        return new PreparedPlan(_runId, null, new RunPlan(root, new Dictionary<string, IReadOnlyList<PlanCommand>>()), [], []);
    }

    /// <summary>
    /// What a collection of the repository would be made with now. Nothing runs and nothing is stored for that.
    /// </summary>
    public async Task<CollectionNow> DescribeCollectionAsync()
    {
        _found = null;
        var solutions = _context.Project.Solutions.Select(x => x.FilePath).ToList();
        if (solutions.Count == 0) return new CollectionNow(ImageRules.SharedImage, null, null, []);

        var environment = DecideEnvironment(solutions, true);
        if (environment.ImageDotNet == null)
            return new CollectionNow(environment.Image, null, null, environment.Answers);

        var dockerContext = ResolveDockerContext(environment.RequiresWindows);
        PreparedImage? image;
        try
        {
            image = await _repositoryImages.FindSavedAsync(
                CreateImageRequest(dockerContext, environment, NoPlan(dockerContext)));
        }
        catch (RepositoryImageException)
        {
            // Preparing the image meets the same obstacle, and stores it as the result.
            image = null;
        }

        if (image == null) return new CollectionNow(environment.Image, null, null, environment.Answers);
        _found = new OwnImage(dockerContext, environment, image);
        return new CollectionNow(environment.Image, image.Id, await CollectionKeyAsync(image, _found), environment.Answers);
    }

    /// <summary>
    /// From now on the baseline of the experiment is this run, which is in the database already. Its attempts run in the image
    /// that <see cref="DescribeCollectionAsync"/> found.
    /// </summary>
    public async Task UseCollectedAsync(string runId)
    {
        var found = _found ?? throw new InvalidOperationException("The repository has no saved image.");
        _collected = await _testRunRepository.GetByRunIdAsync(runId) ??
                     throw new InvalidOperationException($"The run {runId} isn't in the database.");
        _ownImage = found;
    }

    private void ShowCollected(TestRunModel run)
    {
        LatestDockerContext = _ownImage!.DockerContext;
        LatestDockerOs = ResolveDockerOs(LatestDockerContext);
        LatestRestoreSucceeded = LatestBuildSucceeded = LatestTestsExecuted = true;
        LatestSuccess = run.Success;
        LatestCoverage = run.Coverage;
        LatestMutationScore = run.MutationScore;
        LatestLogPath = run.LogPath;
    }

    /// <summary>What attempts run in, for an agent. Null when the repository uses the shared image.</summary>
    public AgentImage? ImageForAgents =>
        _ownImage is { Image: { } image } own ? new AgentImage(own.DockerContext, image.Id) : null;

    /// <summary>
    /// Stops before the first attempt on a repository that should have an image and has none. Its attempts would otherwise run in
    /// another environment than its baseline, or fail one by one for a reason that isn't theirs.
    /// </summary>
    public void RequireImage()
    {
        if (_ownImage is { Image: null })
            throw new InvalidOperationException(
                "No attempt can run, because the repository got no image of its own. The log has the reason, and for an " +
                "experiment also project-validation.csv.");
    }

    /// <summary>
    /// What this run measures with, for <see cref="CollectionRules.MeasuredWith"/>. Only known after the baseline.
    /// </summary>
    public async Task<string> DescribeMeasurementAsync()
    {
        RequireImage();
        var machine = await _machine.DescribeAsync(_ownImage?.DockerContext ?? LatestDockerContext);
        return _ownImage?.Image is { } image
            ? CollectionRules.MeasuredWith(image.Id, image.Tools, StrykerConcurrency, machine)
            : CollectionRules.MeasuredWith(
                ImageRules.SharedImage,
                await _repositoryImages.ReadSharedToolsAsync(LatestDockerContext, ValidationDockerImage),
                StrykerConcurrency, machine);
    }

    /// <summary>Lets go of the repository's image. One that isn't saved, because the limit is reached, is removed.</summary>
    public async Task ReleaseImageAsync()
    {
        if (_ownImage is not { Image.IsSaved: false } own) return;
        await _repositoryImages.RemoveAsync(CreateImageRequest(own.DockerContext, own.Environment, NoPlan(own.DockerContext)));
        _ownImage = own with { Image = null };
    }

    /// <summary>One method's tests, and the mutants of the project it is in: its own baseline, or an attempt.</summary>
    private async Task RunMethodAsync(BuildTestRunRequest request)
    {
        var testProject = InRepository(request.TargetProjectPath!);
        MutationTarget? mutation = null;
        if (request.MutationSourceProjectPath is { } source)
        {
            var path = InRepository(source);
            mutation = PlanRules.MutationSource(
                path, File.Exists(source) && !path.StartsWith("../", StringComparison.Ordinal), testProject);
        }

        if (_ownImage != null) RequireImage();
        var dockerContext = _ownImage?.DockerContext ?? CurrentDockerContext;
        LatestLogPath = ContainerLogPath;
        LatestDockerContext = dockerContext;
        LatestDockerOs = ResolveDockerOs(dockerContext);
        var prepared = PlanWriter.ForMethod(
            _runId, _pathMapper.GetProjectRoot(dockerContext), testProject, request.TargetFramework,
            CoverageToolOf(request.TargetProjectPath!), mutation, Limits, StrykerConcurrency);
        _plannedMutations = prepared.Mutations;

        if (_ownImage is { Image: { } own } environment)
        {
            var image = await CreateImageRequestAsync(dockerContext, environment.Environment, prepared);
            // Both a changed file and the coverage of it have to be the same for every step, so they are read once.
            var changes = ReadChanges();
            var restore = GetContainerPath(request.TargetProjectPath!, dockerContext);
            var tests = await _repositoryImages.RunTestsAsync(image, own, changes, restore);
            await FinishCoverageAsync(tests, () => _repositoryImages.MergeCoverageAsync(image, own, tests, changes));
            if (mutation != null)
                WarnAboutTheLimit(await _repositoryImages.RunMutationAsync(image, own, changes, restore));
            return;
        }

        var steps = await StartSharedStepsAsync(prepared);
        var run = await TestsRun.RunAsync(prepared, steps.RunAsync);
        await FinishCoverageAsync(run, () => steps.RunAsync(PlanSteps.Merge, []));
        if (mutation != null) WarnAboutTheLimit(await steps.RunAsync(PlanSteps.Mutation, []));
    }

    private async Task<int> BuildInOwnImageAsync(OwnImage own, string projectPath)
    {
        RequireImage();
        var prepared = PlanWriter.ForBuild(
            _runId, _pathMapper.GetProjectRoot(own.DockerContext), InRepository(projectPath), ".", Limits);
        return await _repositoryImages.BuildProjectAsync(
            await CreateImageRequestAsync(own.DockerContext, own.Environment, prepared), own.Image!, ReadChanges(),
            GetContainerPath(projectPath, own.DockerContext));
    }

    private async Task<int> BuildInSharedImageAsync(string projectPath)
    {
        var project = InRepository(projectPath);
        var folder = project.Contains('/') ? project[..project.LastIndexOf('/')] : ".";
        var prepared = PlanWriter.ForBuild(
            _runId, _pathMapper.GetProjectRoot(CurrentDockerContext), project, folder, Limits);
        return (await (await StartSharedStepsAsync(prepared)).RunAsync(PlanSteps.Build, [])).ExitCode;
    }

    private WorkspaceChanges ReadChanges()
    {
        var changes = WorkspaceChanges.Read(_context.Project.DirectoryPath!, ImageCommit);
        if (changes.Ignored.Count > 0)
            _context.Project.Logger?.Warning(
                "Left out {Count} source files that git ignores: {Files}.",
                changes.Ignored.Count, string.Join(", ", changes.Ignored.Take(5)));
        if (changes.Links.Count > 0)
            _context.Project.Logger?.Warning(
                "Left out {Count} links: {Files}.", changes.Links.Count, string.Join(", ", changes.Links.Take(5)));
        return changes;
    }

    /// <summary>From the top of the repository, as the rules and the plan want it.</summary>
    private string InRepository(string path)
    {
        return Path.GetRelativePath(_context.Project.DirectoryPath, path).Replace('\\', '/');
    }

    private string CreateRepositoryImageName(ImageDotNet dotnet, string? configuration, IReadOnlyList<string> targets)
    {
        var includesGit = RepositorySourceArchive.NeedsGit(_context.Project.DirectoryPath, ImageCommit);
        return RepositoryImageName.Create(
            _context.Project.Owner, _context.Project.RepoName, ImageCommit,
            RepositoryImageRecipe.Fingerprint(dotnet, targets, configuration, includesGit));
    }

    /// <summary>The pinned commit, or for a target without one the commit that the clone is at.</summary>
    private string ImageCommit => _context.VerifiedBaseCommit ?? _context.Project.Commit ?? string.Empty;

    private string GetContainerPath(string hostPath, string dockerContext)
    {
        return _pathMapper.GetContainerPath(hostPath, _context.Project.DirectoryPath!, dockerContext);
    }

    private void ResetLatestState()
    {
        LatestLogPath = null;
        LatestTestResults = new List<TestResultModel>();
        LatestTestResultRaw = string.Empty;
        LatestCoverageReportRaw = string.Empty;
        LatestCoverageReportNormalizedRaw = string.Empty;
        LatestMutationReportRaw = string.Empty;
        LatestMutationScore = null;
        LatestStructuredErrors = null;
        LatestCoverageReport = null;
        LatestFailureAnalysis = null;
        LatestSuccess = false;
        LatestRestoreSucceeded = false;
        LatestBuildSucceeded = false;
        LatestTestsExecuted = false;
        LatestDockerContext = CurrentDockerContext;
        LatestDockerOs = ResolveDockerOs(LatestDockerContext);
        LatestCoverage = 0;
        _plannedMutations = [];
        _latestMutationReports = [];
        _withoutResults = [];
    }

    private async Task CollectAndMapResultsAsync(CoverageReportScope coverageScope, MemberAnalysisOrigin? attempt)
    {
        var collectedResults = await _resultCollector.CollectAndMapAsync(
            _runId, _runDate, _plannedMutations.Select(x => x.Report).ToList(), coverageScope, attempt);
        LatestTestResults = collectedResults.TestResults;
        LatestTestResultRaw = collectedResults.TestResultRaw;
        LatestCoverageReport = collectedResults.CoverageReport;
        LatestCoverageReportRaw = collectedResults.CoverageReportRaw;
        LatestCoverageReportNormalizedRaw = collectedResults.CoverageReportNormalizedRaw;
        LatestMutationReportRaw = collectedResults.MutationReportRaw;
        LatestMutationScore = collectedResults.MutationScore;
        _latestMutationReports = collectedResults.MutationReports;
    }

    private bool DetermineSuccess()
    {
        if (LatestFailureAnalysis != null) return false;

        if (LatestTestResults.Count == 0) return false;

        return !LatestTestResults.Any(x => OutcomeRules.Failed(x.Outcome));
    }

    private async Task<FailureAnalysisModel?> AnalyzeFailureFromLogsAsync()
    {
        if (string.IsNullOrWhiteSpace(LatestLogPath) || !File.Exists(LatestLogPath)) return null;

        var logs = await File.ReadAllTextAsync(LatestLogPath);
        return _callFailureService.Analyze(logs);
    }

    private async Task<FailureAnalysisModel?> AnalyzeFailureAsync(string processDiagnostics)
    {
        string? logs = null;
        if (!string.IsNullOrWhiteSpace(LatestLogPath) && File.Exists(LatestLogPath))
            logs = await File.ReadAllTextAsync(LatestLogPath);

        return _callFailureService.Analyze(logs, processDiagnostics);
    }

    private DockerContainerIdentity CreateContainerIdentity()
    {
        return DockerNames.ForValidationRun(_context.Project.RepoName, _runId, _context.Project.DirectoryPath!);
    }

    private string ContainerLogPath =>
        (_context.Project.LogsFilePath ?? throw new InvalidOperationException("LogsFilePath is null.")).Replace(
            ".log",
            "") + $"-docker-{_runId}.log";

    /// <summary>The plan of this run and the record of each step.</summary>
    private string StepsDirectory =>
        Path.Combine(_context.Project.OutputPath ?? Path.GetDirectoryName(ContainerLogPath)!, "steps", _runId);

    private async Task EnsureDiagnosticLogAsync(string diagnostics)
    {
        if (!string.IsNullOrWhiteSpace(LatestLogPath) && File.Exists(LatestLogPath)) return;

        var diagnosticPath =
            (_context.Project.LogsFilePath ?? throw new InvalidOperationException("LogsFilePath is null.")).Replace(
                ".log",
                "") + $"-failure-{_runId}.log";
        await File.WriteAllTextAsync(diagnosticPath, diagnostics);
        LatestLogPath = diagnosticPath;
    }

    private async Task<string?> ReadLatestLogAsync(CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(LatestLogPath) || !File.Exists(LatestLogPath)) return null;

        return await File.ReadAllTextAsync(LatestLogPath, cancellationToken);
    }

    private static string? SerializeBuildDiagnostics(string logText)
    {
        var diagnostics = ParseBuildDiagnostics(logText);
        if (diagnostics.Count == 0) return null;

        return JsonSerializer.Serialize(diagnostics, new JsonSerializerOptions { WriteIndented = true });
    }

    private static List<BuildDiagnostic> ParseBuildDiagnostics(string logText)
    {
        var diagnostics = new List<BuildDiagnostic>();
        const string pattern =
            @"^(?<file>.*?)(?:\((?<line>\d+)(?:,(?<column>\d+))?\))?\s*:\s*(?<severity>error|warning)\s+(?<code>[A-Z]{2,}\d+)\s*:\s*(?<message>.*?)(?:\s+\[(?<project>[^\]]+)\])?$";

        foreach (var rawLine in logText.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries))
        {
            var line = rawLine.Trim();
            var match = Regex.Match(line, pattern, RegexOptions.IgnoreCase);
            if (!match.Success) continue;

            diagnostics.Add(new BuildDiagnostic(
                match.Groups["severity"].Value,
                match.Groups["code"].Value,
                match.Groups["message"].Value.Trim(),
                match.Groups["file"].Value.Trim(),
                ParseNullableInt(match.Groups["line"].Value),
                ParseNullableInt(match.Groups["column"].Value),
                match.Groups["project"].Value.Trim()));
        }

        return diagnostics;
    }

    private static int? ParseNullableInt(string value)
    {
        return int.TryParse(value, out var parsed) ? parsed : null;
    }

    /// <summary>The same tool as in the baseline of the repository, also for a test project that TestMap made.</summary>
    private CoverageCollectorType CoverageToolOf(string projectPath)
    {
        var path = InRepository(projectPath);
        if (_ownImage?.Environment.Choices.Tools.TryGetValue(path, out var chosen) == true) return chosen;

        var project = _context.Project.Projects.FirstOrDefault(x =>
                          string.Equals(Path.GetFullPath(x.FilePath), Path.GetFullPath(projectPath), StringComparison.OrdinalIgnoreCase)) ??
                      new CSharpProjectModel([], [], [], filePath: projectPath);
        var input = CreateEnvironmentInput(_context.Project.Solutions.Select(x => x.FilePath).ToList(), false);
        return PlanRules.CoverageTool(input, CiRules.Job(input), project).Tool;
    }

    private string CurrentDockerContext =>
        string.IsNullOrWhiteSpace(_dockerContextOverride)
            ? _context.Project.Config.RuntimeConfig.Docker.DefaultContext
            : _dockerContextOverride;

    private string WindowsNetwork =>
        _context.Project.Config.RuntimeConfig.Docker.WindowsNetwork;

    private StepLimitConfig Limits =>
        _context.Project.Config.RuntimeConfig.Docker.Limits;

    private int StrykerConcurrency =>
        _context.Project.Config.RuntimeConfig.Docker.StrykerConcurrency;

    private string ValidationDockerImage =>
        _context.Project.Config.RuntimeConfig.Docker.Images.ValidationSdkAll;

    private static string ResolveDockerOs(string dockerContext)
    {
        return dockerContext.Contains(DockerRuntimePathMapper.WindowsContextName, StringComparison.OrdinalIgnoreCase)
            ? "windows"
            : "linux";
    }

    private string ResolveDockerContext(bool requiresWindows)
    {
        return _pathMapper.ResolveContext(_context.Project.Config.RuntimeConfig.Docker.DefaultContext, requiresWindows);
    }

    /// <summary>Decides which environment the tests of these solutions run in, and what runs.</summary>
    private RepositoryEnvironment DecideEnvironment(IReadOnlyList<string> solutions, bool useRepositoryImage)
    {
        return EnvironmentRules.Decide(CreateEnvironmentInput(solutions, useRepositoryImage));
    }

    private EnvironmentInput CreateEnvironmentInput(IReadOnlyList<string> solutions, bool useRepositoryImage)
    {
        return EnvironmentInputs.Create(_context.Project, solutions, useRepositoryImage ? CreateRepositoryImageName : null);
    }

    /// <summary>
    /// Saves the answers before anything runs, so that they are also there for a repository that doesn't build. They
    /// replace the ones of the last baseline, also what is stored for using its results again.
    /// </summary>
    private async Task SaveEnvironmentAsync(IReadOnlyList<string> solutions, RepositoryEnvironment environment)
    {
        await _environmentRecordRepository.ReplaceAsync(environment);
        foreach (var answer in environment.Answers)
            _context.Project.Logger?.Information(
                "Environment: {Question} is {Value}, from {Source}. {Reason}",
                answer.Question,
                answer.Value,
                answer.File.Length > 0 ? $"{answer.File}, line {answer.Line}" : answer.Source,
                answer.Reason);
        if (environment.Warning is { } warning) _context.Project.Logger?.Warning("{Warning}", warning);

        var projects = EnvironmentInputs.ProjectsIn(_context.Project, solutions);
        if (projects.Any(project => project.BuildMetadata.IsTestProject)) return;
        var close = projects
            .Where(project => project.BuildMetadata.IsTestCode)
            .Select(project => $" {Path.GetFileName(project.FilePath)}: {project.BuildMetadata.TestProjectReason}");
        throw new InvalidOperationException(
            $"No test projects were found for baseline solution(s): {string.Join(", ", solutions.Select(InRepository))}." +
            string.Concat(close));
    }

    /// <param name="Image">Null until the image is there, and when there is none.</param>
    private sealed record OwnImage(string DockerContext, RepositoryEnvironment Environment, PreparedImage? Image);

    private sealed record BuildDiagnostic(
        string Severity,
        string Code,
        string Message,
        string File,
        int? Line,
        int? Column,
        string Project);
}

/// <summary>What a collection would be made with now.</summary>
/// <param name="Image">The name of the repository's own image, or <see cref="ImageRules.SharedImage"/>.</param>
/// <param name="ImageId">Null when the image isn't saved, so that what is collected can't be compared.</param>
/// <param name="Key">From <see cref="CollectionRules.Key"/>. Null in the same case.</param>
public sealed record CollectionNow(string Image, string? ImageId, string? Key, IReadOnlyList<EnvironmentAnswer> Answers);

public sealed record DockerCompilationValidationResult(bool IsSuccess, string? LogText, string? StructuredErrors)
{
    public static DockerCompilationValidationResult Success(string? logText)
    {
        return new DockerCompilationValidationResult(true, logText, null);
    }

    public static DockerCompilationValidationResult Failure(string logText, string? structuredErrors = null)
    {
        return new DockerCompilationValidationResult(false, logText, structuredErrors);
    }
}
