using TestMap.App;
using TestMap.Models.Configuration;
using TestMap.Models.Configuration.Experiment;
using TestMap.Models.Configuration.AiProviders;
using TestMap.Models.Configuration.Testing.Generation;
using TestMap.Models.Experiment;
using TestMap.Services.Configuration;
using TestMap.Services.Experiment.Execution;
using TestMap.Services.Tasks;
using TestMap.Services.TestExecution;
using TestMap.Services.TestGeneration.Bootstrap;
using TestMap.Services.Measurement;
using TestMap.Services.TestGeneration.Patches;
using TestMap.Services.TestGeneration.Strategies;
using TestMap.Services.TestGeneration.TargetSelection;
using TestMap.Services.TestGeneration.Workspace;

namespace TestMap.Services.TestGeneration;

/// <summary>
/// Service for regular test generation using the shared decomposed pipeline.
/// Uses the configured AI provider to generate tests for low-coverage methods.
/// </summary>
public class GenerateTestService : IGenerateTestService
{
    private readonly ProjectContext _context;
    private readonly TestMapConfig _config;
    private readonly ITestBootstrapService _testBootstrapService;
    private readonly IMethodSelectionService _methodSelectionService;

    private readonly ModelPatchWriterFactory _models;
    private readonly IBuildTestService _buildTest;
    private readonly IPatchMeasurementService _measurement;
    private readonly TaskCatalog _tasks;
    private readonly IGenerationWorkspaceService _workspace;

    public GenerateTestService(
        ProjectContext context,
        TestMapConfig config,
        ITestBootstrapService testBootstrapService,
        IMethodSelectionService methodSelectionService,
        ModelPatchWriterFactory models,
        IBuildTestService buildTest,
        IPatchMeasurementService measurement,
        TaskCatalog tasks,
        IGenerationWorkspaceService workspace)
    {
        _context = context;
        _config = config;
        _testBootstrapService = testBootstrapService;
        _methodSelectionService = methodSelectionService;
        _models = models;
        _buildTest = buildTest;
        _measurement = measurement;
        _tasks = tasks;
        _workspace = workspace;
    }

    public async Task GenerateTestAsync()
    {
        _context.Project.Logger?.Information("Starting test generation using decomposed pipeline...");

        var generationConfig = _config.TestingConfig.GenerationConfig;
        var provider = generationConfig.Provider;
        var budgetMode = generationConfig.BudgetMode;
        var temperature = generationConfig.Temperature;
        var stepErrorRetries = generationConfig.StepErrorRetries;
        var stepRetryDelayMs = generationConfig.StepRetryDelayMs;
        var generationApproach = _models.GetApproach(generationConfig.Strategy);
        var task = _tasks.ForGenerateTests(_config);

        ValidateGenerationConfiguration(
            task,
            provider,
            generationConfig.Strategy,
            generationConfig.Executor,
            budgetMode,
            temperature,
            stepErrorRetries,
            stepRetryDelayMs);
        await _workspace.EnsureWorkspaceReadyAsync();
        try
        {
            if (await EnsureBootstrapInfrastructureAsync()) await _workspace.KeepChangesAsync();
            await GenerateTestsAsync(task, generationApproach);
        }
        finally
        {
            await _workspace.RestoreAsync();
        }
    }

    private async Task GenerateTestsAsync(ITaskDefinition task, ITestGenerationApproach generationApproach, CancellationToken cancellationToken = default)
    {
        var generationConfig = _config.TestingConfig.GenerationConfig;
        var selectionConfig = CreateSelectionConfiguration(task);
        var candidateMethods = await _methodSelectionService.SelectCandidateMethodsAsync(selectionConfig);

        if (candidateMethods.Count == 0)
        {
            _context.Project.Logger?.Warning("No candidate methods were found for test generation.");
            return;
        }

        var successCount = 0;

        foreach (var candidateMethod in candidateMethods)
        {
            var methodContext = await _methodSelectionService.GetMethodContextAsync(
                candidateMethod.MemberId,
                testMemberId: candidateMethod.SubjectKind == SubjectKind.Test ? candidateMethod.ExistingTestMemberId : null);
            if (methodContext == null)
            {
                _context.Project.Logger?.Warning(
                    "Skipping method {MethodName} because context could not be resolved.",
                    candidateMethod.MethodName);
                continue;
            }

            if (generationApproach.ShouldSkipGeneration(methodContext))
            {
                _context.Project.Logger?.Information(
                    "Skipping method {MethodName} because the active generation strategy marked it as skip.",
                    candidateMethod.MethodName);
                continue;
            }

            if (await GenerateForMethodAsync(task, methodContext, candidateMethod, cancellationToken)) successCount++;
        }

        _context.Project.Logger?.Information(
            "Test generation complete. Generated {SuccessCount} successful tests from {CandidateCount} candidates.",
            successCount,
            candidateMethods.Count);
    }

    /// <summary>Asks for a test until one is good enough, or the budget is used up.</summary>
    /// <returns>Whether a test was kept.</returns>
    private async Task<bool> GenerateForMethodAsync(
        ITaskDefinition task,
        CandidateMethodContext method,
        CandidateMethod chosen,
        CancellationToken cancellationToken)
    {
        var config = _config.TestingConfig.GenerationConfig;
        // Every attempt is compared with the method as it is now. A test that an earlier method got is part of that.
        var baseline = await _buildTest.BuildTestAsync(
            BuildTestRunRequest.CreateIteration(
                method.TestProjectPath,
                method.TargetBuildFramework,
                method.ToTargetMemberDescriptor(),
                string.IsNullOrWhiteSpace(method.SourceProjectPath) ? null : method.SourceProjectPath,
                null,
                isMutationBaseline: true));
        if (!PatchMeasurementService.IsUsableBaseline(baseline))
        {
            _context.Project.Logger?.Warning(
                "Skipping method {MethodName}, because its own tests couldn't be measured: {Reason}",
                method.Method.MethodName,
                baseline.FailureAnalysis?.Summary ?? "no test ran.");
            return false;
        }

        var trial = new GenerateTestsTrial(
            _context,
            _measurement,
            _workspace,
            task,
            method,
            baseline.DbId > 0 ? baseline.DbId : null,
            config.Acceptance,
            config.ShowScoresInRepairs ?? true);
        var writer = _models.Create(new ModelPatchOptions
        {
            Provider = config.Provider,
            Approach = config.Strategy,
            MetricsPath = config.Strategy == TestGenerationApproach.Naive ? null : config.MetricsPath,
            ContextMode = config.ContextMode,
            Budget = config.BudgetMode,
            Steps = config.Steps,
            Temperature = config.Temperature,
            StepErrorRetries = config.StepErrorRetries,
            StepRetryDelayMs = config.StepRetryDelayMs,
            ChecksBeforeBuild = config.Steps.EnableRoslynValidation
        });
        await writer.WriteAsync(new PatchTask(task.Name, method, chosen, task.MayChange), trial, cancellationToken);
        if (!trial.Kept)
            _context.Project.Logger?.Error(
                "No test for {MethodName} was kept, after {AttemptCount} attempt(s).",
                method.Method.MethodName,
                trial.Attempts);
        return trial.Kept;
    }

    private ExperimentConfig CreateSelectionConfiguration(ITaskDefinition task)
    {
        var generationConfig = _config.TestingConfig.GenerationConfig;
        var experimentConfig = _config.ExperimentConfig;
        var candidateLimit = generationConfig.TargetSelection.CandidateLimit;
        var bootstrapLimit = generationConfig.Bootstrap.InitialCandidateLimit;

        if (_context.TestBootstrapState != null && bootstrapLimit > 0)
            candidateLimit = candidateLimit > 0
                ? Math.Min(candidateLimit, bootstrapLimit)
                : bootstrapLimit;

        var gaps = generationConfig.TargetSelection.CandidateGaps;
        if (gaps.HasNumbers && _context.TestBootstrapState == null) candidateLimit = gaps.Total;

        return new ExperimentConfig
        {
            Task = task.Name,
            CandidateLimit = candidateLimit,
            CandidateGaps = gaps,
            CandidateCohort = new CandidateCohortConfig { RandomSeed = generationConfig.TargetSelection.RandomSeed },
            MinCoverageThreshold = experimentConfig.MinCoverageThreshold,
            MaxCoverageThreshold = experimentConfig.MaxCoverageThreshold,
            CandidateSelectionStrategy = generationConfig.TargetSelection.Strategy,
            Approaches = [generationConfig.Strategy]
        };
    }

    private void ValidateGenerationConfiguration(
        ITaskDefinition task,
        AiProvider provider,
        TestGenerationApproach approach,
        TestActionExecutorMode executor,
        GenerationBudgetMode budgetMode,
        double temperature,
        int stepErrorRetries,
        int stepRetryDelayMs)
    {
        ExperimentConfigurationValidator.ValidateGenerationConfig(task, approach, executor);

        _ = GenerationBudgetPlanner.Plan(budgetMode);

        if (temperature is < 0.0 or > 2.0)
            throw new InvalidOperationException(
                "TestingConfig.GenerationConfig.Temperature must be between 0.0 and 2.0.");

        if (stepErrorRetries < 0)
            throw new InvalidOperationException(
                "TestingConfig.GenerationConfig.StepErrorRetries must be greater than or equal to 0.");

        if (stepRetryDelayMs < 0)
            throw new InvalidOperationException(
                "TestingConfig.GenerationConfig.StepRetryDelayMs must be greater than or equal to 0.");

        var providerConfig = _config.AiProviderConfig.GetProviderConfig(provider);
        if (providerConfig == null) throw new InvalidOperationException($"Provider '{provider}' is not configured.");

        var validationError = AiProviderConfigurationRules.GetValidationError(providerConfig);
        if (!string.IsNullOrWhiteSpace(validationError)) throw new InvalidOperationException(validationError);
    }

    /// <returns>Whether a test project was added.</returns>
    private async Task<bool> EnsureBootstrapInfrastructureAsync()
    {
        if (!_config.TestingConfig.GenerationConfig.Bootstrap.Enabled) return false;

        var plan = await _testBootstrapService.EnsureBootstrapAsync();
        if (plan.Detection.ShouldBootstrap)
            _context.Project.Logger?.Information(
                "Bootstrapped test infrastructure for project with no existing tests: {TestProjectPath}",
                plan.ProjectBootstrap?.TestProjectPath);
        return plan.Detection.ShouldBootstrap;
    }
}
