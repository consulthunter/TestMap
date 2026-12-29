using System.Text.Json;
using System.Text.RegularExpressions;
using TestMap.App;
using TestMap.Models.Code;
using TestMap.Models.Coverage;
using TestMap.Models.Results;
using TestMap.Persistence.Ef.Repositories;
using TestMap.Persistence.Ef.Repositories.Testing;
using TestMap.Rules;
using TestMap.Services.ProjectDiscovery.Ci;
using TestMap.Services.TestExecution.Collection;
using TestMap.Services.TestExecution.Images;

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
    private readonly DockerCommandRunner _dockerCommandRunner;
    private readonly RepositoryImageService _repositoryImages;
    private readonly CollectedResultsStore _collectedResults;
    private DockerContainerIdentity _container = null!;
    private string _runId = string.Empty;
    private string _runDate = string.Empty;
    private string? _dockerContextOverride;
    private List<string> _completedMutationTargets = new();
    private IReadOnlyCollection<StrykerMutationResults> _latestMutationReports = [];

    /// <summary>Set once a baseline chose the repository's own image. From then on nothing runs in the shared one.</summary>
    private OwnImage? _ownImage;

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
        DockerCommandRunner dockerCommandRunner,
        RepositoryImageService repositoryImages,
        CollectedResultsStore collectedResults)
    {
        _context = context;
        _resultCollector = resultCollector;
        _projectRepository = projectRepository;
        _testRunRepository = testRunRepository;
        _testResultRepository = testResultRepository;
        _environmentRecordRepository = environmentRecordRepository;
        _callFailureService = callFailureService;
        _artifactCleanupService = artifactCleanupService;
        _pathMapper = pathMapper;
        _dockerCommandRunner = dockerCommandRunner;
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
        var solutionFilenames = request.Solutions
            .Where(x => !string.IsNullOrWhiteSpace(x))
            .Select(Path.GetFileName)
            .Where(x => !string.IsNullOrWhiteSpace(x))
            .Cast<string>()
            .ToList();

        // Outside of the part that stores a failure: when Docker doesn't answer here, that must not take the place of
        // results that are already collected.
        if (request.IsForExperiment && await FindEarlierBaselineAsync(solutionFilenames, request) is { } earlier)
            return earlier;

        try
        {
            if (request.IsBaseline)
            {
                await RunBaselineAsync(solutionFilenames, request);
            }
            else if (string.IsNullOrWhiteSpace(request.TargetProjectPath))
            {
                throw new InvalidOperationException("Iteration test runs require a target test project path.");
            }
            else if (_ownImage != null)
            {
                await RunMethodInOwnImageAsync(_ownImage, request);
            }
            else
            {
                await RunDockerTargetedTestsAsync(
                    request.TargetProjectPath,
                    request.TargetFramework,
                    ResolveCoverageCollectorArgument(request.TargetProjectPath));
                await WaitForActiveContainerAsync(true);

                if (!string.IsNullOrWhiteSpace(request.MutationSourceProjectPath))
                {
                    await RunDockerTargetedMutationAsync(
                        request.MutationSourceProjectPath,
                        request.TargetProjectPath,
                        request.TargetFramework);
                    await WaitForActiveContainerAsync(true);
                    _completedMutationTargets.Add(request.MutationSourceProjectPath);
                }
            }

            await CollectAndMapResultsAsync(_completedMutationTargets, request.CreateCoverageReportScope());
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
            await TryCaptureContainerLogsAsync();
            await EnsureDiagnosticLogAsync(processDiagnostics);
            LatestFailureAnalysis = await AnalyzeFailureAsync(processDiagnostics);
            _context.Project.Logger?.Error(ex, "Build/test process execution failed.");
        }
        catch (Exception ex)
        {
            processDiagnostics = ex.ToString();
            await TryCaptureContainerLogsAsync();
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

        var testRunId = await _testRunRepository.InsertOrUpdateAsync(result, _context.Project.DbId);
        result.DbId = testRunId;
        result.DbProjectId = _context.Project.DbId;
        await _resultCollector.LinkCoverageReportAsync(testRunId, LatestCoverageReport);
        if (LatestTestResults.Count > 0) await _testResultRepository.InsertAsync(LatestTestResults, testRunId);
        if (request.IsBaseline) await _resultCollector.CheckFoundTestsAsync(_runId);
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

        if (request.IsBaseline && _ownImage?.Image is { IsSaved: true } image && HasEveryResult(request))
            await _collectedResults.SaveAsync(_context.Project.DbId, _runId, CollectionKey(image));

        _artifactCleanupService.CleanupProjectDirectory(ShouldPreserveArtifactsAfterRun());
    }

    /// <summary>Whether a later experiment can do without running this baseline again.</summary>
    private bool HasEveryResult(BuildTestRunRequest request)
    {
        return LatestFailureAnalysis == null &&
               LatestTestResults.Count > 0 &&
               LatestCoverageReport?.HasUsableCoverage == true &&
               _latestMutationReports.Count == request.Solutions.Count;
    }

    private string CollectionKey(PreparedImage image)
    {
        return CollectionRules.Key(image.Id, StrykerConcurrency, CollectedResultsStore.Build);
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
            if (_ownImage != null) return await ValidateBuildInOwnImageAsync(_ownImage, projectPath, cancellationToken);

            await RunDockerDotnetAsync(
                [
                    "build",
                    GetContainerPath(projectPath),
                    "--nologo"
                ],
                Path.GetDirectoryName(projectPath));

            try
            {
                await WaitForContainerExitAsync(_container.Name);
            }
            finally
            {
                await TryCaptureContainerLogsAsync();
            }

            LatestStructuredErrors = null;
            return DockerCompilationValidationResult.Success(await ReadLatestLogAsync(cancellationToken));
        }
        catch (ProcessExecutionException ex)
        {
            await TryCaptureContainerLogsAsync();
            await EnsureDiagnosticLogAsync(ex.ToDiagnosticText());
            LatestStructuredErrors = SerializeBuildDiagnostics(
                await ReadLatestLogAsync(cancellationToken) ?? ex.ToDiagnosticText());
            return DockerCompilationValidationResult.Failure(
                await ReadLatestLogAsync(cancellationToken) ?? ex.ToDiagnosticText(),
                LatestStructuredErrors);
        }
        catch (Exception ex)
        {
            await TryCaptureContainerLogsAsync();
            await EnsureDiagnosticLogAsync(ex.ToString());
            LatestStructuredErrors = SerializeBuildDiagnostics(
                await ReadLatestLogAsync(cancellationToken) ?? ex.ToString());
            return DockerCompilationValidationResult.Failure(
                await ReadLatestLogAsync(cancellationToken) ?? ex.ToString(),
                LatestStructuredErrors);
        }
    }

    private bool ShouldPreserveArtifactsAfterRun()
    {
        return !LatestSuccess || _context.Project.Config.RuntimeConfig.Project.KeepProjectFiles;
    }

    public async Task RunDockerContainerAsync(string solutions)
    {
        _container = CreateContainerIdentity();
        var localDir = _context.Project.DirectoryPath!;
        var context = CurrentDockerContext;
        var imageName = ValidationDockerImage;
        var quotedRunId = QuoteDockerArgument(_runId);
        var quotedSolutions = QuoteDockerArgument(solutions);

        await _dockerCommandRunner.EnsureDockerContextReadyAsync(context);
        await RemoveLeftoverContainersAsync();

        var mount = _pathMapper.GetMountArgument(localDir, context);
        if (_pathMapper.IsWindowsContext(context))
        {
            var args =
                $"--context {context} run -d {string.Join(" ", _container.RunArguments)} " +
                $"{mount} {imageName} " +
                $"{DockerRuntimePathMapper.WindowsPythonCommand} -m testmap_runner main --run-id {quotedRunId} --solutions {quotedSolutions} --include-stryker" +
                BuildTestDockerCommandFactory.StrykerConcurrencyArgs(StrykerConcurrency);
            await _dockerCommandRunner.RunProcessAsync("docker", args);
        }
        else
        {
            var args =
                $"--context {context} run -d {string.Join(" ", _container.RunArguments)} {mount} {imageName} python3 -m testmap_runner main --run-id {quotedRunId} --solutions {quotedSolutions}";
            await _dockerCommandRunner.RunProcessAsync("docker", args);
        }
    }

    private async Task RunDockerTargetedTestsAsync(string testProjectPath, string? targetFramework, string? collector)
    {
        var localDir = _context.Project.DirectoryPath!;
        var context = CurrentDockerContext;
        var imageName = ValidationDockerImage;

        await _dockerCommandRunner.EnsureDockerContextReadyAsync(context);
        await RemoveLeftoverContainersAsync();

        var mount = _pathMapper.GetMountArgument(localDir, context);
        var args = BuildTestDockerCommandFactory.CreateTargetedTestsArgs(
            context,
            _container,
            mount,
            imageName,
            _runId,
            GetContainerPath(testProjectPath),
            targetFramework,
            collector,
            WindowsNetwork);
        await _dockerCommandRunner.RunProcessAsync("docker", args);
    }

    private async Task RunBaselineAsync(List<string> solutionFilenames, BuildTestRunRequest request)
    {
        if (solutionFilenames.Count == 0)
            throw new InvalidOperationException("Baseline test runs require at least one solution.");

        var environment = DecideEnvironment(solutionFilenames, request);
        var baselineFramework = environment.TargetFramework;
        var previousDockerContextOverride = _dockerContextOverride;
        _dockerContextOverride = ResolveDockerContext(environment.RequiresWindows);
        _ownImage = environment.ImageDotNet == null ? null : new OwnImage(CurrentDockerContext, environment, null);
        await SaveEnvironmentAsync(solutionFilenames, environment);

        if (string.IsNullOrWhiteSpace(baselineFramework))
            _context.Project.Logger?.Information(
                "Baseline solution run selected Docker context '{DockerContext}' without a common target framework; falling back to solution-level dotnet test.",
                CurrentDockerContext);
        else
            _context.Project.Logger?.Information(
                "Baseline solution run selected Docker context '{DockerContext}' and target framework '{TargetFramework}'.",
                CurrentDockerContext,
                baselineFramework);

        try
        {
            LatestDockerContext = CurrentDockerContext;
            LatestDockerOs = ResolveDockerOs(LatestDockerContext);

            if (environment.ImageDotNet != null)
            {
                await RunBaselineInOwnImageAsync(request, environment);
                _completedMutationTargets.AddRange(solutionFilenames);
                return;
            }

            await RunDockerDotnetBuildForSolutionsAsync(solutionFilenames, environment);
            await WaitForActiveContainerAsync();
            LatestRestoreSucceeded = true;
            LatestBuildSucceeded = true;

            await RunDockerBaselineTestsAsync(solutionFilenames, environment);
            await WaitForActiveContainerAsync(true);
            LatestTestsExecuted = true;

            await RunDockerBaselineMutationAsync(solutionFilenames);
            await WaitForActiveContainerAsync(true);
            _completedMutationTargets.AddRange(solutionFilenames);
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
    private async Task RunBaselineInOwnImageAsync(BuildTestRunRequest request, RepositoryEnvironment environment)
    {
        LatestLogPath = ContainerLogPath;
        var image = CreateImageRequest(CurrentDockerContext, environment, SolutionsInRepository(request));
        var prepared = await _repositoryImages.PrepareAsync(image);
        _ownImage = _ownImage! with { Image = prepared };
        try
        {
            LatestRestoreSucceeded = true;
            LatestBuildSucceeded = true;
            LatestTestsExecuted = true;

            await _repositoryImages.RunMutationAsync(image, prepared, StrykerConcurrency);
        }
        finally
        {
            if (!request.IsForExperiment) await ReleaseImageAsync();
        }
    }

    private RepositoryImageRequest CreateImageRequest(
        string dockerContext, RepositoryEnvironment environment, IReadOnlyList<string> solutions)
    {
        return new RepositoryImageRequest
        {
            DockerContext = dockerContext,
            Name = environment.Image,
            Commit = ImageCommit,
            ToolsImage = ValidationDockerImage,
            Solutions = solutions,
            Environment = environment,
            RunId = _runId,
            Container = _container,
            LogPath = ContainerLogPath
        };
    }

    /// <summary>
    /// Finds the baseline that an experiment can use again. Nothing is stored here, so that the rows about the last
    /// baseline stay as they are when it is used.
    /// </summary>
    private async Task<TestRunModel?> FindEarlierBaselineAsync(
        List<string> solutionFilenames, BuildTestRunRequest request)
    {
        var environment = DecideEnvironment(solutionFilenames, request);
        if (environment.ImageDotNet == null) return null;

        var dockerContext = ResolveDockerContext(environment.RequiresWindows);
        var earlier = await _collectedResults.FindAsync(_context.Project.DbId);
        if (earlier == null)
        {
            LogReuse(CollectionRules.Reuse(null, environment.Answers, string.Empty).Reason);
            return null;
        }

        PreparedImage? image;
        try
        {
            image = await _repositoryImages.FindSavedAsync(
                CreateImageRequest(dockerContext, environment, SolutionsInRepository(request)));
        }
        catch (RepositoryImageException)
        {
            // Preparing the image meets the same obstacle, and stores it as the result.
            return null;
        }

        if (image == null)
        {
            LogReuse("The repository has no saved image that is in the list.");
            return null;
        }

        var (canReuse, reason) = CollectionRules.Reuse(earlier, environment.Answers, CollectionKey(image));
        if (!canReuse || await _testRunRepository.GetByRunIdAsync(earlier.RunId) is not { } run)
        {
            LogReuse(reason);
            return null;
        }

        _context.Project.Logger?.Information("Using the results that are already collected. {Reason}", reason);
        _ownImage = new OwnImage(dockerContext, environment, image);
        LatestDockerContext = dockerContext;
        LatestDockerOs = ResolveDockerOs(LatestDockerContext);
        LatestRestoreSucceeded = LatestBuildSucceeded = LatestTestsExecuted = true;
        LatestSuccess = run.Success;
        LatestCoverage = run.Coverage;
        LatestMutationScore = run.MutationScore;
        LatestLogPath = run.LogPath;
        return run;
    }

    private void LogReuse(string reason)
    {
        _context.Project.Logger?.Information("Collecting the results of the repository first. {Reason}", reason);
    }

    /// <summary>
    /// Stops an experiment on a repository that should have an image and has none. Its attempts would otherwise run in
    /// another environment than its baseline, or fail one by one for a reason that isn't theirs.
    /// </summary>
    public void RequireImage()
    {
        if (_ownImage is { Image: null })
            throw new InvalidOperationException(
                "The experiment can't run, because the repository got no image of its own. project-validation.csv has the " +
                "reason.");
    }

    /// <summary>
    /// What this run measures with, for <see cref="CollectionRules.MeasuredWith"/>. Only known after the baseline.
    /// </summary>
    public async Task<string> DescribeMeasurementAsync()
    {
        RequireImage();
        var image = _ownImage?.Image?.Id ??
                    $"shared, {await _repositoryImages.ReadSharedToolsAsync(LatestDockerContext, ValidationDockerImage)}";
        return CollectionRules.MeasuredWith(image, StrykerConcurrency);
    }

    /// <summary>Lets go of the repository's image. One that isn't saved, because the limit is reached, is removed.</summary>
    public async Task ReleaseImageAsync()
    {
        if (_ownImage is not { Image.IsSaved: false } own) return;
        await _repositoryImages.RemoveAsync(CreateImageRequest(own.DockerContext, own.Environment, []));
        _ownImage = own with { Image = null };
    }

    /// <summary>One method's tests, and the mutants of the project it is in, on a copy of the image with the changes.</summary>
    private async Task RunMethodInOwnImageAsync(OwnImage own, BuildTestRunRequest request)
    {
        RequireImage();
        LatestLogPath = ContainerLogPath;
        LatestDockerContext = own.DockerContext;
        LatestDockerOs = ResolveDockerOs(own.DockerContext);
        var image = CreateImageRequest(own.DockerContext, own.Environment, []);
        var changes = ReadChanges();
        var testProject = GetContainerPath(request.TargetProjectPath!, own.DockerContext);

        List<string> tests = ["dotnet-test-project", "--run-id", _runId, "--project", testProject];
        if (request.TargetFramework is { } framework) tests.Add($"--framework={framework}");
        tests.Add($"--collector={ResolveCoverageCollectorArgument(request.TargetProjectPath!)}");
        await _repositoryImages.RunWithChangesAsync(
            image, own.Image!, changes, testProject, "tests", tests, ContainerResults.CoverageFolder);

        if (string.IsNullOrWhiteSpace(request.MutationSourceProjectPath)) return;
        var sourceProject = GetContainerPath(request.MutationSourceProjectPath, own.DockerContext);
        List<string> mutation =
        [
            "dotnet-stryker-project", "--run-id", _runId,
            $"--report-name={Path.GetFileNameWithoutExtension(sourceProject)}",
            "--project", sourceProject, "--test-project", testProject
        ];
        if (request.TargetFramework is { } target) mutation.Add($"--target-framework={target}");
        if (StrykerConcurrency > 0) mutation.AddRange(["--stryker-concurrency", StrykerConcurrency.ToString()]);
        await _repositoryImages.RunWithChangesAsync(
            image, own.Image!, changes, testProject, "mutation", mutation, "mutation");
        _completedMutationTargets.Add(request.MutationSourceProjectPath);
    }

    private async Task<DockerCompilationValidationResult> ValidateBuildInOwnImageAsync(
        OwnImage own, string projectPath, CancellationToken cancellationToken)
    {
        RequireImage();
        LatestLogPath = ContainerLogPath;
        var project = GetContainerPath(projectPath, own.DockerContext);
        var exitCode = await _repositoryImages.RunWithChangesAsync(
            CreateImageRequest(own.DockerContext, own.Environment, []), own.Image!, ReadChanges(), project, "build",
            ["dotnet", "build", project, "--nologo"], null);
        var log = await ReadLatestLogAsync(cancellationToken) ?? string.Empty;
        if (exitCode == 0) return DockerCompilationValidationResult.Success(log);

        LatestStructuredErrors = SerializeBuildDiagnostics(log);
        return DockerCompilationValidationResult.Failure(log, LatestStructuredErrors);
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

    /// <summary>The solutions from the top of the repository, as the recipe wants them.</summary>
    private List<string> SolutionsInRepository(BuildTestRunRequest request)
    {
        return request.Solutions
            .Select(x => Path.GetRelativePath(_context.Project.DirectoryPath, x).Replace('\\', '/'))
            .ToList();
    }

    private string CreateRepositoryImageName(BuildTestRunRequest request, ImageDotNet dotnet, string? configuration)
    {
        var includesGit = RepositorySourceArchive.NeedsGit(_context.Project.DirectoryPath, ImageCommit);
        return RepositoryImageName.Create(
            _context.Project.Owner, _context.Project.RepoName, ImageCommit,
            RepositoryImageRecipe.Fingerprint(dotnet, SolutionsInRepository(request), configuration, includesGit));
    }

    /// <summary>The pinned commit, or for a target without one the commit that the clone is at.</summary>
    private string ImageCommit => _context.VerifiedBaseCommit ?? _context.Project.Commit ?? string.Empty;

    private async Task RunDockerBaselineTestsAsync(List<string> solutionFilenames, RepositoryEnvironment environment)
    {
        var localDir = _context.Project.DirectoryPath!;
        var context = CurrentDockerContext;
        var imageName = ValidationDockerImage;

        await _dockerCommandRunner.EnsureDockerContextReadyAsync(context);
        await RemoveLeftoverContainersAsync();

        var mount = _pathMapper.GetMountArgument(localDir, context);
        var args = BuildTestDockerCommandFactory.CreateBaselineTestsArgs(
            context,
            _container,
            mount,
            imageName,
            _runId,
            solutionFilenames,
            environment.TargetFramework,
            WindowsNetwork,
            environment.Configuration,
            environment.Filter);
        await _dockerCommandRunner.RunProcessAsync("docker", args);
    }

    private async Task RunDockerBaselineMutationAsync(List<string> solutionFilenames)
    {
        var localDir = _context.Project.DirectoryPath!;
        var context = CurrentDockerContext;
        var imageName = ValidationDockerImage;

        await _dockerCommandRunner.EnsureDockerContextReadyAsync(context);
        await RemoveLeftoverContainersAsync();

        var mount = _pathMapper.GetMountArgument(localDir, context);
        var args = BuildTestDockerCommandFactory.CreateBaselineMutationArgs(
            context,
            _container,
            mount,
            imageName,
            _runId,
            solutionFilenames,
            StrykerConcurrency,
            WindowsNetwork);
        await _dockerCommandRunner.RunProcessAsync("docker", args);
    }

    private async Task RunDockerDotnetBuildForSolutionsAsync(
        List<string> solutionFilenames,
        RepositoryEnvironment environment)
    {
        var localDir = _context.Project.DirectoryPath!;
        var context = CurrentDockerContext;
        var imageName = ValidationDockerImage;

        await _dockerCommandRunner.EnsureDockerContextReadyAsync(context);
        await RemoveLeftoverContainersAsync();

        var mount = _pathMapper.GetMountArgument(localDir, context);
        var args = BuildTestDockerCommandFactory.CreateBaselineBuildArgs(
            context,
            _container,
            mount,
            imageName,
            _runId,
            solutionFilenames,
            WindowsNetwork,
            environment.Configuration);
        await _dockerCommandRunner.RunProcessAsync("docker", args);
    }

    private async Task RunDockerTargetedMutationAsync(
        string sourceProjectPath,
        string testProjectPath,
        string? targetFramework)
    {
        var localDir = _context.Project.DirectoryPath!;
        var context = CurrentDockerContext;
        var imageName = ValidationDockerImage;

        await _dockerCommandRunner.EnsureDockerContextReadyAsync(context);
        await RemoveLeftoverContainersAsync();

        var mount = _pathMapper.GetMountArgument(localDir, context);
        var args = BuildTestDockerCommandFactory.CreateTargetedMutationArgs(
            context,
            _container,
            mount,
            imageName,
            _runId,
            GetContainerPath(sourceProjectPath),
            GetContainerPath(testProjectPath),
            targetFramework,
            StrykerConcurrency,
            WindowsNetwork);
        await _dockerCommandRunner.RunProcessAsync("docker", args);
    }

    private async Task<int> WaitForActiveContainerAsync(bool allowNonZeroExit = false)
    {
        try
        {
            return await WaitForContainerExitAsync(_container.Name, allowNonZeroExit);
        }
        finally
        {
            await TryCaptureContainerLogsAsync();
        }
    }

    private async Task RunDockerDotnetAsync(IReadOnlyList<string> dotnetArgs, string? workingDirectory = null)
    {
        var localDir = _context.Project.DirectoryPath!;
        var context = CurrentDockerContext;
        var imageName = ValidationDockerImage;

        await _dockerCommandRunner.EnsureDockerContextReadyAsync(context);
        await RemoveLeftoverContainersAsync();

        var mount = _pathMapper.GetMountArgument(localDir, context);
        var args = BuildTestDockerCommandFactory.CreateDotnetPassthroughArgs(
            context,
            _container,
            mount,
            imageName,
            dotnetArgs,
            string.IsNullOrWhiteSpace(workingDirectory) ? null : GetContainerPath(workingDirectory),
            WindowsNetwork);
        await _dockerCommandRunner.RunProcessAsync("docker", args);
    }

    private string GetContainerPath(string hostPath)
    {
        return GetContainerPath(hostPath, CurrentDockerContext);
    }

    private string GetContainerPath(string hostPath, string dockerContext)
    {
        return _pathMapper.GetContainerPath(hostPath, _context.Project.DirectoryPath!, dockerContext);
    }

    private static string QuoteDockerArgument(string value)
    {
        return DockerCommandRunner.QuoteDockerArgument(value);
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
        _completedMutationTargets = new List<string>();
        _latestMutationReports = [];
    }

    private async Task<int> WaitForContainerExitAsync(string containerName, bool allowNonZeroExit = false)
    {
        _context.Project.Logger?.Information("Waiting for container '{ContainerName}' to exit...", containerName);
        var context = CurrentDockerContext;

        while (true)
        {
            var inspection = await _dockerCommandRunner.RunProcessAllowFailureAsync(
                "docker",
                $"--context {context} inspect --format=\"{{{{.State.Status}}}}\" {containerName}");
            var status = inspection.StdOut.Trim().Trim('"');

            if (inspection.ExitCode != 0)
                throw new ProcessExecutionException(
                    "docker",
                    $"--context {context} inspect --format=\"{{{{.State.Status}}}}\" {containerName}",
                    inspection.StdOut,
                    inspection.StdErr,
                    inspection.ExitCode);

            if (status == "exited" || status == "dead") break;

            await Task.Delay(2000);
        }

        var exitCodeResult = await _dockerCommandRunner.RunProcessAllowFailureAsync(
            "docker",
            $"--context {context} inspect --format=\"{{{{.State.ExitCode}}}}\" {containerName}");
        var exitCodeText = exitCodeResult.StdOut.Trim().Trim('"');

        if (exitCodeResult.ExitCode != 0)
            throw new ProcessExecutionException(
                "docker",
                $"--context {context} inspect --format=\"{{{{.State.ExitCode}}}}\" {containerName}",
                exitCodeResult.StdOut,
                exitCodeResult.StdErr,
                exitCodeResult.ExitCode);

        if (int.TryParse(exitCodeText, out var exitCode) && exitCode != 0)
        {
            if (allowNonZeroExit)
            {
                _context.Project.Logger?.Information(
                    "Container '{ContainerName}' exited with code {ExitCode}; continuing so test artifacts can be collected.",
                    containerName,
                    exitCode);
                return exitCode;
            }

            throw new ProcessExecutionException(
                "docker",
                $"container {containerName}",
                $"Container '{containerName}' exited with code {exitCode}.",
                string.Empty,
                exitCode);
        }

        return int.TryParse(exitCodeText, out var parsedExitCode) ? parsedExitCode : 0;
    }

    private async Task CollectAndMapResultsAsync(List<string> mutationTargets, CoverageReportScope coverageScope)
    {
        var collectedResults = await _resultCollector.CollectAndMapAsync(
            _runId, _runDate, mutationTargets, coverageScope);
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

        return LatestTestResults.All(x =>
            !string.Equals(x.Outcome, "Failed", StringComparison.OrdinalIgnoreCase) &&
            !string.Equals(x.Outcome, "Error", StringComparison.OrdinalIgnoreCase) &&
            !string.Equals(x.Outcome, "Aborted", StringComparison.OrdinalIgnoreCase));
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

    private async Task TryCaptureContainerLogsAsync()
    {
        if (!await ContainerExistsAsync(_container.Name)) return;

        await CaptureContainerLogsAsync();
    }

    private async Task<bool> ContainerExistsAsync(string containerName)
    {
        var result = await _dockerCommandRunner.RunProcessAllowFailureAsync(
            "docker",
            $"--context {CurrentDockerContext} inspect {containerName}");
        return result.ExitCode == 0;
    }

    private DockerContainerIdentity CreateContainerIdentity()
    {
        return DockerNames.ForValidationRun(_context.Project.RepoName, _runId, _context.Project.DirectoryPath!);
    }

    /// <summary>
    /// An interrupted run leaves its container behind, and that container may still be writing to the
    /// workspace. Only this version's containers on this workspace are removed.
    /// </summary>
    private async Task RemoveLeftoverContainersAsync()
    {
        var listed = await _dockerCommandRunner.RunProcessAllowFailureAsync(
            "docker",
            DockerNames.CreateListArguments(CurrentDockerContext, _container));
        if (listed.ExitCode != 0) return;

        foreach (var containerId in listed.StdOut.Split(
                     ['\r', '\n'],
                     StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            _context.Project.Logger?.Warning(
                "Removing container '{ContainerId}', left behind on this workspace by an earlier run.",
                containerId);
            await _dockerCommandRunner.RunProcessAllowFailureAsync(
                "docker",
                $"--context {CurrentDockerContext} rm -f {containerId}");
        }
    }

    private async Task CaptureContainerLogsAsync()
    {
        var logsFilePath = ContainerLogPath;
        var context = CurrentDockerContext;
        var logs = await _dockerCommandRunner.RunProcessAllowFailureAsync(
            "docker",
            $"--context {context} logs --since 24h {_container.Name}");
        var content = string.Join(Environment.NewLine,
            new[] { logs.StdOut, logs.StdErr }.Where(x => !string.IsNullOrWhiteSpace(x)));
        var logEntry = string.Join(
            Environment.NewLine,
            [
                $"===== Docker container logs: {_container.Name} ({DateTimeOffset.Now:O}) =====",
                content,
                string.Empty
            ]);
        await File.AppendAllTextAsync(logsFilePath, logEntry);
        LatestLogPath = logsFilePath;

        await _dockerCommandRunner.RunProcessAllowFailureAsync(
            "docker",
            $"--context {context} rm {_container.Name}");
    }

    private string ContainerLogPath =>
        (_context.Project.LogsFilePath ?? throw new InvalidOperationException("LogsFilePath is null.")).Replace(
            ".log",
            "") + $"-docker-{_runId}.log";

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

    private string? ResolveCoverageCollectorArgument(string projectPath)
    {
        var project = _context.Project.Projects.FirstOrDefault(x =>
            string.Equals(Path.GetFullPath(x.FilePath), Path.GetFullPath(projectPath),
                StringComparison.OrdinalIgnoreCase));
        return ResolveCoverageCollectorArgument(project?.BuildMetadata.CoverageCollector ??
                                                CoverageCollectorType.Unknown);
    }

    private static string ResolveCoverageCollectorArgument(CoverageCollectorType collectorType)
    {
        return BuildTestDockerCommandFactory.ResolveCoverageCollectorArgument(collectorType);
    }

    private string CurrentDockerContext =>
        string.IsNullOrWhiteSpace(_dockerContextOverride)
            ? _context.Project.Config.RuntimeConfig.Docker.DefaultContext
            : _dockerContextOverride;

    private string WindowsNetwork =>
        _context.Project.Config.RuntimeConfig.Docker.WindowsNetwork;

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
        return BuildTestDockerCommandFactory.ResolveDockerContext(
            _context.Project.Config.RuntimeConfig.Docker.DefaultContext,
            requiresWindows,
            _pathMapper);
    }

    /// <summary>Decides which environment the tests of these solutions run in.</summary>
    private RepositoryEnvironment DecideEnvironment(
        List<string> solutionFilenames,
        BuildTestRunRequest request)
    {
        return EnvironmentRules.Decide(new EnvironmentInput
        {
            RepositoryDirectory = _context.Project.DirectoryPath!,
            Solutions = solutionFilenames,
            Projects = GetProjectsForSolutions(solutionFilenames).ToList(),
            Ci = CiWorkflowReader.Read(_context.Project.DirectoryPath!),
            RepositoryImage = request.UseRepositoryImage
                ? (dotnet, configuration) => CreateRepositoryImageName(request, dotnet, configuration)
                : null
        });
    }

    /// <summary>
    /// Saves the answers before anything runs, so that they are also there for a repository that doesn't build. They
    /// replace the ones of the last baseline, also what is stored for using its results again.
    /// </summary>
    private async Task SaveEnvironmentAsync(List<string> solutionFilenames, RepositoryEnvironment environment)
    {
        await _environmentRecordRepository.ReplaceAsync(_context.Project.DbId, environment);
        foreach (var answer in environment.Answers)
            _context.Project.Logger?.Information(
                "Environment: {Question} is {Value}, from {Source}. {Reason}",
                answer.Question,
                answer.Value,
                answer.File.Length > 0 ? $"{answer.File}, line {answer.Line}" : answer.Source,
                answer.Reason);
        if (environment.Warning is { } warning) _context.Project.Logger?.Warning("{Warning}", warning);

        var projects = GetProjectsForSolutions(solutionFilenames).ToList();
        if (projects.Any(project => project.BuildMetadata.IsTestProject)) return;
        var close = projects
            .Where(project => project.BuildMetadata.IsTestCode)
            .Select(project => $" {Path.GetFileName(project.FilePath)}: {project.BuildMetadata.TestProjectReason}");
        throw new InvalidOperationException(
            $"No test projects were found for baseline solution(s): {string.Join(", ", solutionFilenames)}." +
            string.Concat(close));
    }

    private IEnumerable<CSharpProjectModel> GetProjectsForSolutions(List<string> solutionFilenames)
    {
        var selectedSolutions = _context.Project.Solutions
            .Where(solution =>
                solutionFilenames.Contains(Path.GetFileName(solution.FilePath), StringComparer.OrdinalIgnoreCase))
            .ToList();

        var projectPaths = selectedSolutions
            .SelectMany(solution => solution.Projects)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        return _context.Project.Projects
            .Where(project => projectPaths.Contains(project.FilePath));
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
